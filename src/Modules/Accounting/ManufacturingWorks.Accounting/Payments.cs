using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record SupplierPaymentAllocationRequest(Guid SupplierInvoiceId, MoneyPayload? Amount);

internal sealed record SupplierPaymentCreateRequest(
    Guid SupplierId,
    Guid LegalEntityId,
    string? BankAccountCode,
    DateOnly PaymentDate,
    string? Currency,
    MoneyPayload? Amount,
    List<SupplierPaymentAllocationRequest>? Allocations);

internal sealed record SupplierPaymentAllocationView(Guid SupplierInvoiceId, MoneyView Amount);

internal sealed record SupplierPaymentView(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    Guid LegalEntityId,
    string BankAccountCode,
    DateOnly PaymentDate,
    string Currency,
    string Status,
    MoneyView PaidAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierPaymentAllocationView> Allocations);

internal static class SupplierPaymentsEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        SupplierPaymentCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.SubledgerManage);
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = AccountingRequest.IdempotencyKey(request);
        var now = DateTimeOffset.UtcNow;

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierPaymentCreate,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.SupplierPayments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier payment matches the idempotency key.");

            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        AccountingFormat.EnsureIdentifier(body.SupplierId, "supplierId");
        Subledger.EnsureDate(body.PaymentDate, "paymentDate");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var partner = await partners.Get(body.SupplierId, cancellationToken);

        if (!partner.IsSupplier)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The business partner is not a supplier.");
        }

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var amount = AccountingFormat.ParseAmount(body.Amount, "amount");
        Subledger.EnsureAmountCurrency(body.Amount, currency, "amount");

        if (amount <= 0m)
        {
            throw new Rejection(
                "ACCOUNTING_AMOUNT_SIGN_INVALID",
                "A supplier payment requires a positive amount.");
        }

        var allocations = ParseAllocations(body.Allocations, amount, currency);
        await ValidateInvoicesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.SupplierId,
            currency,
            allocations,
            cancellationToken);

        var paymentId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(numbering, "payment", body.LegalEntityId, cancellationToken);

        var payment = new SupplierPayment
        {
            Id = paymentId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Number = number,
            BankAccountCode = bankAccountCode,
            PaymentDate = body.PaymentDate,
            Currency = currency,
            Amount = amount,
            Status = SubledgerStatuses.Draft,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var rows = allocations.Select(allocation => new SupplierPaymentAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SupplierPaymentId = paymentId,
            SupplierInvoiceId = allocation.InvoiceId,
            Amount = allocation.Amount,
        }).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.SupplierPayments.Add(payment);
        database.SupplierPaymentAllocations.AddRange(rows);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierPaymentCreate,
            paymentId,
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replayed = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.SupplierPaymentCreate,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.SupplierPayments
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
            }

            throw new Rejection(
                "ACCOUNTING_POSTING_CONFLICT",
                "The supplier payment was created concurrently under another identity.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.supplier_payment.create",
                "SupplierPayment",
                payment.Id,
                payment.LegalEntityId,
                null,
                new
                {
                    payment.Number,
                    payment.SupplierId,
                    payment.BankAccountCode,
                    payment.PaymentDate,
                    payment.Currency,
                    payment.Amount,
                    allocationCount = rows.Count,
                    payment.Status,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{payment.Version}\"";
        return Results.Created(
            $"/api/v1/supplier-payments/{payment.Id}",
            await ViewAsync(database, payment, cancellationToken));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = AccountingRequest.Limit(request);
        var cursor = AccountingRequest.JournalCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var query = database.SupplierPayments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (supplierId is { } supplier && supplier != Guid.Empty)
        {
            query = query.Where(x => x.SupplierId == supplier);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.CreatedAt > after.CreatedAt
                || (x.CreatedAt == after.CreatedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await AccountingPaging.PageAsync(
            query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        var allocations = await AllocationsAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(payment => View(payment, allocations.GetValueOrDefault(payment.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<SupplierPaymentView>(views, page));
    }

    internal static async Task<IResult> Post(
        Guid supplierPaymentId,
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        IHttpContextAccessor httpContextAccessor,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.LedgerPost);
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = AccountingRequest.IdempotencyKey(request);
        var correlationId = AccountingRequestContext.CorrelationId(httpContextAccessor);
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
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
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
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier payment matches the identifier.");

            if (postedPayment.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, postedPayment, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var payment = await Subledger.LockSupplierPaymentAsync(database, tenantId, supplierPaymentId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier payment matches the identifier.");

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
                "ACCOUNTING_ENTRY_IMMUTABLE",
                "The supplier payment is already posted.",
                new Dictionary<string, string> { ["status"] = payment.Status });
        }

        AccountingRequest.RequireVersion(request, payment.Version);

        var entity = await legalEntities.Get(payment.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        AccountingFormat.EnsureBaseCurrency(payment.Currency, entity.BaseCurrency);

        var allocations = await database.SupplierPaymentAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierPaymentId == payment.Id)
            .ToListAsync(cancellationToken);

        if (allocations.Count == 0)
        {
            throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
                "A supplier payment requires at least one allocation.");
        }

        var totalAllocated = AccountingFormat.RoundMoney(allocations.Sum(x => x.Amount));

        if (totalAllocated > payment.Amount)
        {
            throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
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
                throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != payment.LegalEntityId
                || invoice.SupplierId != payment.SupplierId
                || invoice.Currency != payment.Currency)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references an invoice of another supplier, legal entity, or currency.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references a draft supplier invoice.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            var open = AccountingFormat.RoundMoney(invoice.OpenAmount - allocation.Amount);

            if (open < 0m)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_EXCEEDS_OPEN",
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
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The supplier payment changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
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
                "ACCOUNTING_POSTING_CONFLICT",
                "The supplier payment was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(services, journal.Entry, cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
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

        httpContext.Response.Headers.ETag = $"\"{posted.Version}\"";
        return Results.Ok(await ViewAsync(database, posted, cancellationToken));
    }

    private static List<(Guid InvoiceId, decimal Amount)> ParseAllocations(
        List<SupplierPaymentAllocationRequest>? bodyAllocations,
        decimal paymentAmount,
        string currency)
    {
        if (bodyAllocations is not { Count: > 0 })
        {
            throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
                "A supplier payment requires at least one allocation.",
                new Dictionary<string, string> { ["allocations"] = "At least one allocation." });
        }

        var allocations = new List<(Guid InvoiceId, decimal Amount)>(bodyAllocations.Count);
        var seen = new HashSet<Guid>();
        var total = 0m;

        for (var index = 0; index < bodyAllocations.Count; index++)
        {
            var allocation = bodyAllocations[index] ?? throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
                "An allocation may not be null.",
                new Dictionary<string, string> { [$"allocations[{index}]"] = "Required." });

            if (allocation.SupplierInvoiceId == Guid.Empty || !seen.Add(allocation.SupplierInvoiceId))
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "Allocations reference distinct supplier invoices.",
                    new Dictionary<string, string> { [$"allocations[{index}].supplierInvoiceId"] = "Distinct and required." });
            }

            var amount = AccountingFormat.ParseAmount(allocation.Amount, $"allocations[{index}].amount");
            Subledger.EnsureAmountCurrency(allocation.Amount, currency, $"allocations[{index}].amount");

            if (amount <= 0m)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation requires a positive amount.",
                    new Dictionary<string, string> { [$"allocations[{index}].amount"] = "Greater than zero." });
            }

            total += amount;
            allocations.Add((allocation.SupplierInvoiceId, amount));
        }

        total = AccountingFormat.RoundMoney(total);

        if (total > paymentAmount)
        {
            throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
                "The allocations exceed the payment amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = paymentAmount.ToString("0.0000"),
                    ["allocated"] = total.ToString("0.0000"),
                });
        }

        return allocations;
    }

    private static async Task ValidateInvoicesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid supplierId,
        string currency,
        IReadOnlyList<(Guid InvoiceId, decimal Amount)> allocations,
        CancellationToken cancellationToken)
    {
        var ids = allocations.Select(x => x.InvoiceId).Distinct().ToList();

        var invoices = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToListAsync(cancellationToken);

        var byId = invoices.ToDictionary(x => x.Id);

        foreach (var allocation in allocations)
        {
            if (!byId.TryGetValue(allocation.InvoiceId, out var invoice))
            {
                throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != legalEntityId
                || invoice.SupplierId != supplierId
                || invoice.Currency != currency)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references an invoice of another supplier, legal entity, or currency.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references a draft supplier invoice.",
                    new Dictionary<string, string> { ["supplierInvoiceId"] = invoice.Id.ToString() });
            }

            if (allocation.Amount > invoice.OpenAmount)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_EXCEEDS_OPEN",
                    "An allocation exceeds the supplier invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["supplierInvoiceId"] = invoice.Id.ToString(),
                        ["openAmount"] = invoice.OpenAmount.ToString("0.0000"),
                    });
            }
        }
    }

    private static async Task<SupplierPaymentView> ViewAsync(
        AccountingDbContext database,
        SupplierPayment payment,
        CancellationToken cancellationToken)
    {
        var allocations = await AllocationsAsync(database, payment.TenantId, [payment.Id], cancellationToken);
        return View(payment, allocations.GetValueOrDefault(payment.Id) ?? []);
    }

    private static async Task<Dictionary<Guid, List<SupplierPaymentAllocation>>> AllocationsAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> paymentIds,
        CancellationToken cancellationToken)
    {
        if (paymentIds.Count == 0)
        {
            return [];
        }

        var identifiers = paymentIds.ToList();
        var rows = await database.SupplierPaymentAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.SupplierPaymentId))
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.SupplierPaymentId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static SupplierPaymentView View(
        SupplierPayment payment,
        IReadOnlyList<SupplierPaymentAllocation> allocations) => new(
        payment.Id,
        payment.Number,
        payment.SupplierId,
        payment.LegalEntityId,
        payment.BankAccountCode,
        payment.PaymentDate,
        payment.Currency,
        payment.Status,
        AccountingFormat.Money(payment.Amount, payment.Currency),
        payment.JournalEntryId,
        payment.PostedAt,
        payment.Version,
        allocations.Select(allocation => new SupplierPaymentAllocationView(
            allocation.SupplierInvoiceId,
            AccountingFormat.Money(allocation.Amount, payment.Currency))).ToList());
}
