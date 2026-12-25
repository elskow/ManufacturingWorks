using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierPaymentsEndpoints
{
    internal static async Task<IResult> Post(
        Guid supplierPaymentId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IExchangeRateReader fxRates,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor.HttpContext);
        var now = DateTimeOffset.UtcNow;

        var existingJournal = await database.JournalEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

        if (existingJournal is not null
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.SupplierPayment, StringComparison.Ordinal)
                || existingJournal.SourceId != supplierPaymentId))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var postedPayment = await database.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierPaymentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier payment matches the identifier.");

            if (postedPayment.Status != SubledgerStatuses.Draft)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, postedPayment.LegalEntityId, cancellationToken);

                return Results.Ok(await ViewAsync(database, postedPayment, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var payment = await Subledger.LockSupplierPaymentAsync(database, tenantId, supplierPaymentId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier payment matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, payment.LegalEntityId, cancellationToken);

        if (payment.Status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (replayedJournal is not null && payment.JournalEntryId == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await ViewAsync(database, payment, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "The supplier payment is already posted.",
                new Dictionary<string, string> { ["status"] = payment.Status });
        }

        request.RequireVersion(payment.Version);

        var entity = await legalEntities.Get(payment.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, payment.Currency, entity.BaseCurrency, payment.PaymentDate, cancellationToken);

        var allocations = await database.SupplierPaymentAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierPaymentId == payment.Id)
            .ToListAsync(cancellationToken);

        if (allocations.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "A supplier payment requires at least one allocation.");
        }

        var totalAllocated = Amounts.RoundMoney(allocations.Sum(x => x.Amount));

        if (totalAllocated > payment.Amount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "The allocations exceed the payment amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = payment.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["allocated"] = totalAllocated.ToString("0.0000", CultureInfo.InvariantCulture)
                });
        }

        var invoices = await Subledger.LockSupplierInvoicesAsync(
            database,
            tenantId,
            allocations.Select(x => x.SupplierInvoiceId).Distinct().ToList(),
            cancellationToken);

        var byId = invoices.ToDictionary(x => x.Id);

        foreach (var allocation in allocations)
        {
            if (!byId.TryGetValue(allocation.SupplierInvoiceId, out var invoice))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != payment.LegalEntityId
                || invoice.SupplierId != payment.SupplierId
                || invoice.Currency != payment.Currency)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references an invoice of another supplier, legal entity, or currency.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references a draft supplier invoice.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            var open = Amounts.RoundMoney(invoice.OpenAmount - allocation.Amount);

            if (open < 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_EXCEEDS_OPEN,
                    "An allocation exceeds the supplier invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["supplierInvoiceId"] = invoice.Id.ToString(),
                        ["openAmount"] = invoice.OpenAmount.ToString("0.0000", CultureInfo.InvariantCulture)
                    });
            }

            var updated = invoice with
            {
                OpenAmount = open,
                Status = Subledger.InvoiceStatus(invoice.GrossAmount, open),
                Version = invoice.Version + 1
            };

            database.Entry(invoice).CurrentValues.SetValues(updated);
        }

        var withholdingAmount = payment.WithholdingTaxAmount;
        var withholdingAccountId = payment.WithholdingAccountId;
        TaxCode? withholdingCode = null;

        if (withholdingAmount is { } taxAmount)
        {
            if (taxAmount <= 0m
                || taxAmount >= payment.Amount
                || payment.WithholdingTaxBase is not { } taxBase
                || taxBase <= 0m
                || withholdingAccountId is null
                || string.IsNullOrWhiteSpace(payment.WithholdingTaxCode))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                    "The supplier payment carries invalid withholding tax details.",
                    new Dictionary<string, string> { ["supplierPaymentId"] = payment.Id.ToString() });
            }

            var code = TaxTransactions.NormalizeCode(payment.WithholdingTaxCode);
            var taxCodes = await TaxTransactions.LoadTaxCodesAsync(
                database,
                tenantId,
                payment.LegalEntityId,
                [code],
                cancellationToken);

            if (!taxCodes.TryGetValue(code, out var loaded)
                || !string.Equals(loaded.Kind, "withholding", StringComparison.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_WITHHOLDING_INVALID,
                    "The supplier payment's withholding tax code is not an available withholding tax code.",
                    new Dictionary<string, string> { ["withholdingTaxCode"] = code });
            }

            withholdingCode = loaded;
        }

        var hasWithholding = withholdingAmount is not null;
        var withheldAmount = withholdingAmount ?? 0m;

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            payment.LegalEntityId,
            [ControlRoles.Ap, ControlRoles.Bank],
            cancellationToken);

        var journalLines = new List<JournalLineInput>();

        if (fx is null)
        {
            journalLines.Add(Subledger.Debit(
                accounts[ControlRoles.Ap],
                payment.Amount,
                $"{payment.Number} supplier payment"));
            journalLines.Add(Subledger.Credit(
                accounts[ControlRoles.Bank],
                payment.NetCashAmount,
                $"{payment.Number} supplier payment"));

            if (hasWithholding)
            {
                journalLines.Add(new JournalLineInput(
                    withholdingAccountId!.Value,
                    0m,
                    withheldAmount,
                    $"{payment.Number} withholding tax {payment.WithholdingTaxCode}"));
            }
        }
        else
        {
            var journalIds = invoices
                .Where(x => x.JournalEntryId is not null)
                .Select(x => x.JournalEntryId!.Value)
                .Distinct()
                .ToList();
            var invoiceRates = journalIds.Count == 0
                ? new Dictionary<Guid, decimal>()
                : await database.JournalEntries
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && journalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.ExchangeRate, cancellationToken);
            decimal InvoiceRate(SupplierInvoice invoice) =>
                invoice.JournalEntryId is { } journalId && invoiceRates.TryGetValue(journalId, out var rate) && rate > 0
                    ? rate
                    : 1m;
            var carryingTotal = Amounts.RoundMoney(allocations.Sum(x => Amounts.ConvertCurrency(x.Amount, InvoiceRate(byId[x.SupplierInvoiceId]))));
            var allocatedBase = Amounts.ConvertCurrency(totalAllocated, fx.Rate);
            var paymentBase = Amounts.ConvertCurrency(payment.Amount, fx.Rate);
            var difference = Amounts.RoundMoney(carryingTotal - allocatedBase);
            journalLines.Add(Subledger.Debit(
                accounts[ControlRoles.Ap],
                Amounts.RoundMoney(carryingTotal + (paymentBase - allocatedBase)),
                $"{payment.Number} supplier payment"));

            if (hasWithholding)
            {
                var withholdingBase = Amounts.ConvertCurrency(withheldAmount, fx.Rate);
                var bankBase = Amounts.RoundMoney(paymentBase - withholdingBase);
                journalLines.Add(Subledger.Credit(
                    accounts[ControlRoles.Bank],
                    bankBase,
                    $"{payment.Number} supplier payment"));
                journalLines.Add(new JournalLineInput(
                    withholdingAccountId!.Value,
                    0m,
                    withholdingBase,
                    $"{payment.Number} withholding tax {payment.WithholdingTaxCode}"));
            }
            else
            {
                journalLines.Add(Subledger.Credit(
                    accounts[ControlRoles.Bank],
                    paymentBase,
                    $"{payment.Number} supplier payment"));
            }

            if (difference != 0)
            {
                var fxAccount = await Subledger.FxGainLossAccountAsync(database, tenantId, payment.LegalEntityId, cancellationToken);

                journalLines.Add(difference > 0
                    ? Subledger.Credit(fxAccount, difference, $"{payment.Number} FX gain on settlement")
                    : Subledger.Debit(fxAccount, -difference, $"{payment.Number} FX loss on settlement"));
            }
        }

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                payment.LegalEntityId,
                payment.PaymentDate,
                payment.Currency,
                $"Supplier payment {payment.Number}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.SupplierPayment,
                    payment.Id,
                    SubledgerEvents.SupplierPaymentPosted),
                journalLines,
                idempotencyKey,
                session.UserId,
                correlationId,
                now,
                Fx: fx is null ? null : fx with { ConvertLines = false }),
            cancellationToken);

        var posted = payment with
        {
            Status = SubledgerStatuses.Posted,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = payment.Version + 1
        };

        database.Entry(payment).CurrentValues.SetValues(posted);

        if (hasWithholding && withholdingCode is { } taxCode)
        {
            TaxTransactions.AddRange(
                database,
                tenantId,
                payment.LegalEntityId,
                journal.Entry.Id,
                payment.PaymentDate,
                [
                    new TaxTransactionDraft(
                        taxCode.Code,
                        taxCode.Rate,
                        false,
                        "withholding",
                        payment.WithholdingTaxBase!.Value,
                        withheldAmount,
                        payment.Id,
                        1,
                        SubledgerDocuments.SupplierPayment,
                        payment.Id,
                        payment.Number,
                        withholdingAccountId,
                        taxCode.Jurisdiction,
                        taxCode.ReportCode)
                ],
                now);
        }

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "SupplierPaymentPosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = payment.LegalEntityId,
                    paymentId = payment.Id,
                    supplierId = payment.SupplierId,
                    documentNumber = payment.Number,
                    paidAmount = payment.Amount,
                    netCashAmount = payment.NetCashAmount,
                    withholdingTaxCode = payment.WithholdingTaxCode,
                    withholdingTaxAmount = payment.WithholdingTaxAmount,
                    currencyCode = payment.Currency,
                    allocationCount = allocations.Count,
                    occurredAt = now
                },
                now,
                correlationId));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The supplier payment changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierPaymentId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, current, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The supplier payment was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.supplier_payment.post",
                "SupplierPayment",
                payment.Id,
                payment.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    payment.Number,
                    status = posted.Status,
                    posted.JournalEntryId,
                    netCashAmount = payment.NetCashAmount,
                    withholdingTaxCode = payment.WithholdingTaxCode,
                    withholdingTaxAmount = payment.WithholdingTaxAmount,
                    allocationCount = allocations.Count
                }),
            cancellationToken);

        httpContext.SetVersionHeader(posted.Version);
        return Results.Ok(await ViewAsync(database, posted, cancellationToken));
    }

}
