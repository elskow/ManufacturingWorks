using System.Globalization;
using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record FxRevaluationRunRequest(Guid LegalEntityId, DateOnly AsOfDate);

internal sealed record FxRevaluationLineView(
    string DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    string Currency,
    string OpenAmount,
    string BookedRate,
    string ClosingRate,
    string CarryingBefore,
    string RevaluedAmount,
    string Difference);

internal sealed record FxRevaluationRunView(
    Guid LegalEntityId,
    string AsOfDate,
    string BaseCurrency,
    Guid? JournalEntryId,
    string? JournalNumber,
    IReadOnlyList<FxRevaluationLineView> Lines);

internal static class FxRevaluationsEndpoints
{
    internal const string DocumentType = "fx_revaluation";
    internal const string EventType = "fx_revalued";

    internal static async Task<IResult> Run(
        FxRevaluationRunRequest request,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var legalEntityId = request.LegalEntityId;

        await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, legalEntityId, cancellationToken);

        var entity = await legalEntities.Get(legalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var asOf = request.AsOfDate;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var supplierInvoices = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.OpenAmount > 0
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid)
                && x.Currency != entity.BaseCurrency)
            .ToListAsync(cancellationToken);
        var customerInvoices = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.OpenAmount > 0
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid)
                && x.Currency != entity.BaseCurrency)
            .ToListAsync(cancellationToken);

        var journalIds = supplierInvoices.Where(x => x.JournalEntryId is not null).Select(x => x.JournalEntryId!.Value)
            .Concat(customerInvoices.Where(x => x.JournalEntryId is not null).Select(x => x.JournalEntryId!.Value))
            .Distinct()
            .ToList();
        var bookedRates = journalIds.Count == 0
            ? new Dictionary<Guid, decimal>()
            : await database.JournalEntries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && journalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.ExchangeRate, cancellationToken);

        decimal BookedRate(Guid? journalEntryId, string currency)
        {
            if (journalEntryId is { } id && bookedRates.TryGetValue(id, out var rate) && rate > 0)
            {
                return rate;
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"The carrying exchange rate of a {currency} document is unavailable.",
                new Dictionary<string, string> { ["currency"] = currency });
        }

        var closingRates = new Dictionary<string, decimal>();

        async Task<decimal> ClosingRateAsync(string currency)
        {
            if (closingRates.TryGetValue(currency, out var cached))
            {
                return cached;
            }

            var rate = await fxRates.GetRateAsync(tenantId, currency, entity.BaseCurrency, asOf, cancellationToken);

            if (rate is null)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    $"No {currency}->{entity.BaseCurrency} exchange rate is effective on or before {asOf:yyyy-MM-dd} for revaluation.",
                    new Dictionary<string, string> { ["asOfDate"] = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
            }

            closingRates[currency] = rate.Value;
            return rate.Value;
        }

        var documentIds = supplierInvoices.Select(x => x.Id)
            .Concat(customerInvoices.Select(x => x.Id))
            .ToList();
        var snapshots = documentIds.Count == 0
            ? new Dictionary<(string, Guid), FxRevaluationCarrying>()
            : await database.Set<FxRevaluationCarrying>()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && documentIds.Contains(x.DocumentId))
                .ToDictionaryAsync(x => (x.DocumentType, x.DocumentId), cancellationToken);

        var supplierPaidSince = await LoadSupplierPaidSinceAsync(
            supplierInvoices
                .Select(x => snapshots.TryGetValue((SubledgerDocuments.SupplierInvoice, x.Id), out var snapshot)
                    ? (InvoiceId: x.Id, Since: snapshot.AsOfDate)
                    : default)
                .Where(x => x.InvoiceId != Guid.Empty)
                .ToList());
        var customerReceivedSince = await LoadCustomerReceivedSinceAsync(
            customerInvoices
                .Select(x => snapshots.TryGetValue((SubledgerDocuments.CustomerInvoice, x.Id), out var snapshot)
                    ? (InvoiceId: x.Id, Since: snapshot.AsOfDate)
                    : default)
                .Where(x => x.InvoiceId != Guid.Empty)
                .ToList());

        var rows = new List<FxRevaluationLineView>();
        var journalLines = new List<JournalLineInput>();
        var computed = new List<(FxRevaluationCarrying? Existing, FxRevaluationCarrying Next)>();
        Account? fxAccount = null;
        Account? apAccount = null;
        Account? arAccount = null;

        async Task<Account> FxAccountAsync()
        {
            fxAccount ??= await Subledger.FxGainLossAccountAsync(database, tenantId, legalEntityId, cancellationToken);
            return fxAccount;
        }

        foreach (var invoice in supplierInvoices)
        {
            var booked = BookedRate(invoice.JournalEntryId, invoice.Currency);
            var closing = await ClosingRateAsync(invoice.Currency);
            snapshots.TryGetValue((SubledgerDocuments.SupplierInvoice, invoice.Id), out var snapshot);
            var carryingBefore = snapshot is null
                ? Amounts.ConvertCurrency(invoice.OpenAmount, booked)
                : Amounts.RoundMoney(snapshot.CarryingBase - Amounts.ConvertCurrency(supplierPaidSince.GetValueOrDefault(invoice.Id), booked));
            var target = Amounts.ConvertCurrency(invoice.OpenAmount, closing);
            var difference = Amounts.RoundMoney(target - carryingBefore);
            rows.Add(Line(SubledgerDocuments.SupplierInvoice, invoice.Id, invoice.Number, invoice.Currency, invoice.OpenAmount, booked, closing, carryingBefore, target, difference));

            if (difference != 0)
            {
                var account = await FxAccountAsync();
                var ap = await ApAccountAsync();

                if (difference > 0)
                {
                    journalLines.Add(Subledger.Debit(account, difference, $"FX revaluation loss {invoice.Number}"));
                    journalLines.Add(Subledger.Credit(ap, difference, $"FX revaluation {invoice.Number}"));
                }
                else
                {
                    journalLines.Add(Subledger.Debit(ap, -difference, $"FX revaluation {invoice.Number}"));
                    journalLines.Add(Subledger.Credit(account, -difference, $"FX revaluation gain {invoice.Number}"));
                }
            }

            computed.Add((snapshot, new FxRevaluationCarrying
            {
                Id = snapshot?.Id ?? Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = legalEntityId,
                DocumentType = SubledgerDocuments.SupplierInvoice,
                DocumentId = invoice.Id,
                Currency = invoice.Currency,
                OpenAmount = invoice.OpenAmount,
                CarryingBase = target,
                AsOfDate = asOf,
                JournalEntryId = snapshot?.JournalEntryId
            }));
        }

        foreach (var invoice in customerInvoices)
        {
            var booked = BookedRate(invoice.JournalEntryId, invoice.Currency);
            var closing = await ClosingRateAsync(invoice.Currency);
            snapshots.TryGetValue((SubledgerDocuments.CustomerInvoice, invoice.Id), out var snapshot);
            var carryingBefore = snapshot is null
                ? Amounts.ConvertCurrency(invoice.OpenAmount, booked)
                : Amounts.RoundMoney(snapshot.CarryingBase - Amounts.ConvertCurrency(customerReceivedSince.GetValueOrDefault(invoice.Id), booked));
            var target = Amounts.ConvertCurrency(invoice.OpenAmount, closing);
            var difference = Amounts.RoundMoney(target - carryingBefore);
            rows.Add(Line(SubledgerDocuments.CustomerInvoice, invoice.Id, invoice.Number, invoice.Currency, invoice.OpenAmount, booked, closing, carryingBefore, target, difference));

            if (difference != 0)
            {
                var account = await FxAccountAsync();
                var ar = await ArAccountAsync();

                if (difference > 0)
                {
                    journalLines.Add(Subledger.Debit(ar, difference, $"FX revaluation {invoice.Number}"));
                    journalLines.Add(Subledger.Credit(account, difference, $"FX revaluation gain {invoice.Number}"));
                }
                else
                {
                    journalLines.Add(Subledger.Debit(account, -difference, $"FX revaluation loss {invoice.Number}"));
                    journalLines.Add(Subledger.Credit(ar, -difference, $"FX revaluation {invoice.Number}"));
                }
            }

            computed.Add((snapshot, new FxRevaluationCarrying
            {
                Id = snapshot?.Id ?? Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = legalEntityId,
                DocumentType = SubledgerDocuments.CustomerInvoice,
                DocumentId = invoice.Id,
                Currency = invoice.Currency,
                OpenAmount = invoice.OpenAmount,
                CarryingBase = target,
                AsOfDate = asOf,
                JournalEntryId = snapshot?.JournalEntryId
            }));
        }

        Guid? journalEntryId = null;
        string? journalNumber = null;

        if (journalLines.Count > 0)
        {
            var sourceId = DeterministicId(legalEntityId, asOf);
            var journal = await Subledger.PostAsync(
                database,
                numbering,
                new SubledgerPosting(
                    tenantId,
                    legalEntityId,
                    asOf,
                    entity.BaseCurrency,
                    $"FX revaluation {asOf:yyyy-MM-dd}",
                    new JournalSource("Accounting", DocumentType, sourceId, EventType),
                    journalLines,
                    $"fx-revaluation:{legalEntityId:N}:{asOf:yyyy-MM-dd}",
                    session.UserId,
                    AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext),
                    DateTimeOffset.UtcNow),
                cancellationToken);
            journalEntryId = journal.Entry.Id;
            journalNumber = journal.Entry.Number;
        }

        foreach (var (existing, next) in computed)
        {
            var finalRow = journalEntryId is { } id ? next with { JournalEntryId = id } : next;

            if (existing is null)
            {
                database.Set<FxRevaluationCarrying>().Add(finalRow);
            }
            else
            {
                database.Entry(existing).CurrentValues.SetValues(finalRow);
            }
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "fx_revaluation.run",
                "fx_revaluation",
                legalEntityId,
                legalEntityId,
                null,
                new { asOfDate = asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), journalEntryId, lineCount = rows.Count }),
            cancellationToken);

        return Results.Ok(new FxRevaluationRunView(
            legalEntityId,
            asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            entity.BaseCurrency,
            journalEntryId,
            journalNumber,
            rows));

        async Task<Account> ApAccountAsync()
        {
            if (apAccount is null)
            {
                var accounts = await Subledger.ControlAccountsAsync(database, tenantId, legalEntityId, [ControlRoles.Ap], cancellationToken);
                apAccount = accounts[ControlRoles.Ap];
            }

            return apAccount;
        }

        async Task<Account> ArAccountAsync()
        {
            if (arAccount is null)
            {
                var accounts = await Subledger.ControlAccountsAsync(database, tenantId, legalEntityId, [ControlRoles.Ar], cancellationToken);
                arAccount = accounts[ControlRoles.Ar];
            }

            return arAccount;
        }

        async Task<Dictionary<Guid, decimal>> LoadSupplierPaidSinceAsync(List<(Guid InvoiceId, DateOnly Since)> targets)
        {
            var totals = new Dictionary<Guid, decimal>();

            foreach (var group in targets.GroupBy(x => x.Since))
            {
                var invoiceIds = group.Select(x => x.InvoiceId).ToList();
                var threshold = new DateTimeOffset(group.Key.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
                var groupedRows = await (
                    from allocation in database.SupplierPaymentAllocations.AsNoTracking()
                    join payment in database.SupplierPayments.AsNoTracking() on allocation.SupplierPaymentId equals payment.Id
                    where allocation.TenantId == tenantId
                        && invoiceIds.Contains(allocation.SupplierInvoiceId)
                        && payment.Status == SubledgerStatuses.Posted
                        && payment.PostedAt != null
                        && payment.PostedAt > threshold
                    group allocation by allocation.SupplierInvoiceId into grouped
                    select new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.Amount) })
                    .ToListAsync(cancellationToken);

                foreach (var row in groupedRows)
                {
                    totals[row.InvoiceId] = Amounts.RoundMoney(row.Amount);
                }
            }

            return totals;
        }

        async Task<Dictionary<Guid, decimal>> LoadCustomerReceivedSinceAsync(List<(Guid InvoiceId, DateOnly Since)> targets)
        {
            var totals = new Dictionary<Guid, decimal>();

            foreach (var group in targets.GroupBy(x => x.Since))
            {
                var invoiceIds = group.Select(x => x.InvoiceId).ToList();
                var threshold = new DateTimeOffset(group.Key.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
                var groupedRows = await (
                    from allocation in database.CustomerReceiptAllocations.AsNoTracking()
                    join receipt in database.CustomerReceipts.AsNoTracking() on allocation.CustomerReceiptId equals receipt.Id
                    where allocation.TenantId == tenantId
                        && invoiceIds.Contains(allocation.CustomerInvoiceId)
                        && receipt.Status == SubledgerStatuses.Posted
                        && receipt.PostedAt != null
                        && receipt.PostedAt > threshold
                    group allocation by allocation.CustomerInvoiceId into grouped
                    select new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.Amount) })
                    .ToListAsync(cancellationToken);

                foreach (var row in groupedRows)
                {
                    totals[row.InvoiceId] = Amounts.RoundMoney(row.Amount);
                }
            }

            return totals;
        }
    }

    private static FxRevaluationLineView Line(
        string documentType,
        Guid documentId,
        string number,
        string currency,
        decimal openAmount,
        decimal bookedRate,
        decimal closingRate,
        decimal carryingBefore,
        decimal target,
        decimal difference) => new(
        documentType,
        documentId,
        number,
        currency,
        openAmount.ToString("0.0000", CultureInfo.InvariantCulture),
        bookedRate.ToString("0.00000000", CultureInfo.InvariantCulture),
        closingRate.ToString("0.00000000", CultureInfo.InvariantCulture),
        carryingBefore.ToString("0.0000", CultureInfo.InvariantCulture),
        target.ToString("0.0000", CultureInfo.InvariantCulture),
        difference.ToString("0.0000", CultureInfo.InvariantCulture));

    private static Guid DeterministicId(Guid legalEntityId, DateOnly asOf)
    {
        var hash = System.Security.Cryptography.MD5.HashData(
            Encoding.UTF8.GetBytes($"fx-revaluation:{legalEntityId:N}:{asOf:yyyy-MM-dd}"));
        return new Guid(hash);
    }
}
