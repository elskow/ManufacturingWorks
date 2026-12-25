using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class CustomerReceiptsEndpoints
{
    internal static async Task<IResult> Post(
        Guid customerReceiptId,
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
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.CustomerReceipt, StringComparison.Ordinal)
                || existingJournal.SourceId != customerReceiptId))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var postedReceipt = await database.CustomerReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == customerReceiptId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer receipt matches the identifier.");

            if (postedReceipt.Status != SubledgerStatuses.Draft)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, postedReceipt.LegalEntityId, cancellationToken);

                return Results.Ok(await ViewAsync(database, postedReceipt, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var receipt = await Subledger.LockCustomerReceiptAsync(database, tenantId, customerReceiptId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer receipt matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, receipt.LegalEntityId, cancellationToken);

        if (receipt.Status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (replayedJournal is not null && receipt.JournalEntryId == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await ViewAsync(database, receipt, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "The customer receipt is already posted.",
                new Dictionary<string, string> { ["status"] = receipt.Status });
        }

        request.RequireVersion(receipt.Version);

        var entity = await legalEntities.Get(receipt.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, receipt.Currency, entity.BaseCurrency, receipt.ValueDate, cancellationToken);

        var allocations = await database.CustomerReceiptAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerReceiptId == receipt.Id)
            .ToListAsync(cancellationToken);

        var allocated = Amounts.RoundMoney(allocations.Sum(x => x.Amount));

        if (allocated > receipt.Amount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                "The allocations exceed the receipt amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = receipt.Amount.ToString("0.0000", CultureInfo.InvariantCulture),
                    ["allocated"] = allocated.ToString("0.0000", CultureInfo.InvariantCulture)
                });
        }

        var unapplied = Amounts.RoundMoney(receipt.Amount - allocated);

        var invoices = await Subledger.LockCustomerInvoicesAsync(
            database,
            tenantId,
            allocations.Select(x => x.CustomerInvoiceId).Distinct().ToList(),
            cancellationToken);

        var byId = invoices.ToDictionary(x => x.Id);

        foreach (var allocation in allocations)
        {
            if (!byId.TryGetValue(allocation.CustomerInvoiceId, out var invoice))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No customer invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != receipt.LegalEntityId
                || invoice.CustomerId != receipt.CustomerId
                || invoice.Currency != receipt.Currency)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references an invoice of another customer, legal entity, or currency.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_INVALID,
                    "An allocation references a draft customer invoice.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            var open = Amounts.RoundMoney(invoice.OpenAmount - allocation.Amount);

            if (open < 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_ALLOCATION_EXCEEDS_OPEN,
                    "An allocation exceeds the customer invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["customerInvoiceId"] = invoice.Id.ToString(),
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

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            receipt.LegalEntityId,
            [ControlRoles.Bank, ControlRoles.Ar],
            cancellationToken);

        var journalLines = new List<JournalLineInput>();

        if (fx is null)
        {
            journalLines.Add(Subledger.Debit(
                accounts[ControlRoles.Bank],
                receipt.Amount,
                $"{receipt.Number} customer receipt"));
            journalLines.Add(Subledger.Credit(
                accounts[ControlRoles.Ar],
                receipt.Amount,
                $"{receipt.Number} customer receipt"));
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
            decimal InvoiceRate(CustomerInvoice invoice) =>
                invoice.JournalEntryId is { } journalId && invoiceRates.TryGetValue(journalId, out var rate) && rate > 0
                    ? rate
                    : 1m;
            var carryingTotal = Amounts.RoundMoney(allocations.Sum(x => Amounts.ConvertCurrency(x.Amount, InvoiceRate(byId[x.CustomerInvoiceId]))));
            var allocatedBase = Amounts.ConvertCurrency(allocated, fx.Rate);
            var receiptBase = Amounts.ConvertCurrency(receipt.Amount, fx.Rate);
            var difference = Amounts.RoundMoney(allocatedBase - carryingTotal);
            journalLines.Add(Subledger.Debit(
                accounts[ControlRoles.Bank],
                receiptBase,
                $"{receipt.Number} customer receipt"));
            journalLines.Add(Subledger.Credit(
                accounts[ControlRoles.Ar],
                Amounts.RoundMoney(carryingTotal + (receiptBase - allocatedBase)),
                $"{receipt.Number} customer receipt"));

            if (difference != 0)
            {
                var fxAccount = await Subledger.FxGainLossAccountAsync(database, tenantId, receipt.LegalEntityId, cancellationToken);

                journalLines.Add(difference > 0
                    ? Subledger.Credit(fxAccount, difference, $"{receipt.Number} FX gain on settlement")
                    : Subledger.Debit(fxAccount, -difference, $"{receipt.Number} FX loss on settlement"));
            }
        }

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                receipt.LegalEntityId,
                receipt.ValueDate,
                receipt.Currency,
                $"Customer receipt {receipt.Number}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.CustomerReceipt,
                    receipt.Id,
                    SubledgerEvents.CustomerReceiptPosted),
                journalLines,
                idempotencyKey,
                session.UserId,
                correlationId,
                now,
                Fx: fx is null ? null : fx with { ConvertLines = false }),
            cancellationToken);

        var posted = receipt with
        {
            Status = SubledgerStatuses.Posted,
            UnappliedAmount = unapplied,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = receipt.Version + 1
        };

        database.Entry(receipt).CurrentValues.SetValues(posted);

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "CustomerReceiptPosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = receipt.LegalEntityId,
                    receiptId = receipt.Id,
                    customerId = receipt.CustomerId,
                    documentNumber = receipt.Number,
                    receivedAmount = receipt.Amount,
                    unappliedAmount = unapplied,
                    currencyCode = receipt.Currency,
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
            throw new Rejection(RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT, "The customer receipt changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.CustomerReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == customerReceiptId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, current, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The customer receipt was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.customer_receipt.post",
                "CustomerReceipt",
                receipt.Id,
                receipt.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    receipt.Number,
                    status = posted.Status,
                    posted.UnappliedAmount,
                    posted.JournalEntryId,
                    allocationCount = allocations.Count
                }),
            cancellationToken);

        httpContext.SetVersionHeader(posted.Version);
        return Results.Ok(await ViewAsync(database, posted, cancellationToken));
    }

}
