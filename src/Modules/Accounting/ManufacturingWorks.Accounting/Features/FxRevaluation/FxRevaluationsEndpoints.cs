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
    string DocumentType, Guid DocumentId, string DocumentNumber, string Currency, string OpenAmount,
    string BookedRate, string ClosingRate, string CarryingBefore, string RevaluedAmount, string Difference);

internal sealed record FxRevaluationRunView(
    Guid LegalEntityId, string AsOfDate, string BaseCurrency, Guid? JournalEntryId, string? JournalNumber,
    IReadOnlyList<FxRevaluationLineView> Lines);

internal static class FxRevaluationsEndpoints
{
    internal const string DocumentType = "fx_revaluation";
    internal const string EventType = "fx_revalued";

    internal static async Task<IResult> Run(
        FxRevaluationRunRequest request, AccountingDbContext database, IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities, IExchangeRateReader fxRates, IDocumentNumbering numbering,
        IAuditTrail auditTrail, IHttpContextAccessor httpContextAccessor, ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var legalEntityId = request.LegalEntityId;

        await scopeAuthorizer.Demand(AccountingPermissions.JournalPost, legalEntityId, cancellationToken);

        var entity = await Subledger.RequireActiveEntityAsync(legalEntities, legalEntityId, cancellationToken);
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

        var journalIds = supplierInvoices
            .Where(x => x.JournalEntryId is not null)
            .Select(x => x.JournalEntryId!.Value)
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
                "currency",
                currency);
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
                    "asOfDate",
                    asOf.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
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

        var supplierPaidSince = await LoadSettledSinceAsync(
            supplierInvoices
                .Select(x => snapshots.TryGetValue((SubledgerDocuments.SupplierInvoice, x.Id), out var snapshot)
                    ? (InvoiceId: x.Id, Since: snapshot.AsOfDate)
                    : default)
                .Where(x => x.InvoiceId != Guid.Empty),
            supplier: true);
        var customerReceivedSince = await LoadSettledSinceAsync(
            customerInvoices
                .Select(x => snapshots.TryGetValue((SubledgerDocuments.CustomerInvoice, x.Id), out var snapshot)
                    ? (InvoiceId: x.Id, Since: snapshot.AsOfDate)
                    : default)
                .Where(x => x.InvoiceId != Guid.Empty),
            supplier: false);

        var rows = new List<FxRevaluationLineView>();
        var journalLines = new List<JournalLineInput>();
        var computed = new List<(FxRevaluationCarrying? Existing, FxRevaluationCarrying Next)>();
        Account? fxAccount = null;
        var controlAccounts = new Dictionary<string, Account>();

        async Task<Account> FxAccountAsync()
        {
            fxAccount ??= await Subledger.FxGainLossAccountAsync(database, tenantId, legalEntityId, cancellationToken);
            return fxAccount;
        }

        async Task<Account> ControlAccountAsync(string role)
        {
            if (!controlAccounts.TryGetValue(role, out var account))
            {
                var accounts = await Subledger.ControlAccountsAsync(database, tenantId, legalEntityId, [role], cancellationToken);
                account = accounts[role];
                controlAccounts[role] = account;
            }

            return account;
        }

        async Task ProcessInvoicesAsync(
            IEnumerable<(string DocumentType, Guid Id, string Number, string Currency, decimal OpenAmount, Guid? JournalEntryId)> invoices,
            IReadOnlyDictionary<Guid, decimal> settledSince,
            string controlRole,
            bool controlDebitedOnGain)
        {
            foreach (var invoice in invoices)
            {
                var booked = BookedRate(invoice.JournalEntryId, invoice.Currency);
                var closing = await ClosingRateAsync(invoice.Currency);
                snapshots.TryGetValue((invoice.DocumentType, invoice.Id), out var snapshot);
                var carryingBefore = snapshot is null
                    ? Amounts.ConvertCurrency(invoice.OpenAmount, booked)
                    : Amounts.RoundMoney(snapshot.CarryingBase - Amounts.ConvertCurrency(settledSince.GetValueOrDefault(invoice.Id), booked));
                var target = Amounts.ConvertCurrency(invoice.OpenAmount, closing);
                var difference = Amounts.RoundMoney(target - carryingBefore);
                rows.Add(Line(
                    invoice.DocumentType,
                    invoice.Id,
                    invoice.Number,
                    invoice.Currency,
                    invoice.OpenAmount,
                    booked,
                    closing,
                    carryingBefore,
                    target,
                    difference));

                if (difference != 0)
                {
                    var account = await FxAccountAsync();
                    var control = await ControlAccountAsync(controlRole);
                    var amount = Math.Abs(difference);
                    var positive = difference > 0;

                    if (positive == controlDebitedOnGain)
                    {
                        journalLines.Add(Subledger.Debit(control, amount, $"FX revaluation {invoice.Number}"));
                        journalLines.Add(Subledger.Credit(account, amount, $"FX revaluation gain {invoice.Number}"));
                    }
                    else
                    {
                        journalLines.Add(Subledger.Debit(account, amount, $"FX revaluation loss {invoice.Number}"));
                        journalLines.Add(Subledger.Credit(control, amount, $"FX revaluation {invoice.Number}"));
                    }
                }

                computed.Add((snapshot, new FxRevaluationCarrying
                {
                    Id = snapshot?.Id ?? Guid.NewGuid(),
                    TenantId = tenantId,
                    LegalEntityId = legalEntityId,
                    DocumentType = invoice.DocumentType,
                    DocumentId = invoice.Id,
                    Currency = invoice.Currency,
                    OpenAmount = invoice.OpenAmount,
                    CarryingBase = target,
                    AsOfDate = asOf,
                    JournalEntryId = snapshot?.JournalEntryId
                }));
            }
        }

        await ProcessInvoicesAsync(
            supplierInvoices.Select(x => (
                DocumentType: SubledgerDocuments.SupplierInvoice,
                Id: x.Id,
                Number: x.Number,
                Currency: x.Currency,
                OpenAmount: x.OpenAmount,
                JournalEntryId: x.JournalEntryId)),
            supplierPaidSince,
            ControlRoles.Ap,
            false);
        await ProcessInvoicesAsync(
            customerInvoices.Select(x => (
                DocumentType: SubledgerDocuments.CustomerInvoice,
                Id: x.Id,
                Number: x.Number,
                Currency: x.Currency,
                OpenAmount: x.OpenAmount,
                JournalEntryId: x.JournalEntryId)),
            customerReceivedSince,
            ControlRoles.Ar,
            true);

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

        await Subledger.SaveAndCommitAsync(database, transaction, cancellationToken);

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

        async Task<Dictionary<Guid, decimal>> LoadSettledSinceAsync(
            IEnumerable<(Guid InvoiceId, DateOnly Since)> targets,
            bool supplier)
        {
            var totals = new Dictionary<Guid, decimal>();

            foreach (var group in targets.GroupBy(x => x.Since))
            {
                var invoiceIds = group.Select(x => x.InvoiceId).ToList();
                var threshold = new DateTimeOffset(group.Key.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
                var groupedRows = supplier
                    ? await (
                            from allocation in database.SupplierPaymentAllocations.AsNoTracking()
                            join payment in database.SupplierPayments.AsNoTracking()
                                on allocation.SupplierPaymentId equals payment.Id
                            where allocation.TenantId == tenantId
                                && invoiceIds.Contains(allocation.SupplierInvoiceId)
                                && payment.Status == SubledgerStatuses.Posted
                                && payment.PostedAt != null
                                && payment.PostedAt > threshold
                            group allocation by allocation.SupplierInvoiceId into grouped
                            select new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.Amount) })
                        .ToDictionaryAsync(x => x.InvoiceId, x => Amounts.RoundMoney(x.Amount), cancellationToken)
                    : await (
                            from allocation in database.CustomerReceiptAllocations.AsNoTracking()
                            join receipt in database.CustomerReceipts.AsNoTracking()
                                on allocation.CustomerReceiptId equals receipt.Id
                            where allocation.TenantId == tenantId
                                && invoiceIds.Contains(allocation.CustomerInvoiceId)
                                && receipt.Status == SubledgerStatuses.Posted
                                && receipt.PostedAt != null
                                && receipt.PostedAt > threshold
                            group allocation by allocation.CustomerInvoiceId into grouped
                            select new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.Amount) })
                        .ToDictionaryAsync(x => x.InvoiceId, x => Amounts.RoundMoney(x.Amount), cancellationToken);

                foreach (var row in groupedRows)
                {
                    totals[row.Key] = row.Value;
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
        decimal difference) =>
        new(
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
