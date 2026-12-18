using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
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

        AccountingFormat.EnsureBaseCurrency(payment.Currency, entity.BaseCurrency);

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
                    ["amount"] = payment.Amount.ToString("0.0000"),
                    ["allocated"] = totalAllocated.ToString("0.0000"),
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
                        ["openAmount"] = invoice.OpenAmount.ToString("0.0000"),
                    });
            }

            var updated = invoice with
            {
                OpenAmount = open,
                Status = Subledger.InvoiceStatus(invoice.GrossAmount, open),
                Version = invoice.Version + 1,
            };

            database.Entry(invoice).CurrentValues.SetValues(updated);
        }

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            payment.LegalEntityId,
            [ControlRoles.Ap, ControlRoles.Bank],
            cancellationToken);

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
                [
                    Subledger.Debit(
                        accounts[ControlRoles.Ap],
                        payment.Amount,
                        $"{payment.Number} supplier payment"),
                    Subledger.Credit(
                        accounts[ControlRoles.Bank],
                        payment.Amount,
                        $"{payment.Number} supplier payment"),
                ],
                idempotencyKey,
                session.UserId,
                correlationId,
                now),
            cancellationToken);

        var posted = payment with
        {
            Status = SubledgerStatuses.Posted,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = payment.Version + 1,
        };

        database.Entry(payment).CurrentValues.SetValues(posted);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
                    currencyCode = payment.Currency,
                    allocationCount = allocations.Count,
                    occurredAt = now,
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
                    allocationCount = allocations.Count,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(posted.Version);
        return Results.Ok(await ViewAsync(database, posted, cancellationToken));
    }

}
