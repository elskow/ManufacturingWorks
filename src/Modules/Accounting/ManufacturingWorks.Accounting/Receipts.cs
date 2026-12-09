using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerReceiptAllocationRequest(Guid CustomerInvoiceId, MoneyPayload? Amount);

internal sealed record CustomerReceiptCreateRequest(
    Guid CustomerId,
    Guid LegalEntityId,
    string? BankAccountCode,
    DateOnly ValueDate,
    string? Currency,
    MoneyPayload? Amount,
    List<CustomerReceiptAllocationRequest>? Allocations);

internal sealed record CustomerReceiptAllocationView(Guid CustomerInvoiceId, MoneyView Amount);

internal sealed record CustomerReceiptView(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    Guid LegalEntityId,
    string BankAccountCode,
    DateOnly ValueDate,
    string Currency,
    string Status,
    MoneyView ReceivedAmount,
    MoneyView UnappliedAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerReceiptAllocationView> Allocations);

internal static class CustomerReceiptsEndpoints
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
        CustomerReceiptCreateRequest body,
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
            SubledgerOperations.CustomerReceiptCreate,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.CustomerReceipts
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer receipt matches the idempotency key.");

            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        AccountingFormat.EnsureIdentifier(body.CustomerId, "customerId");
        Subledger.EnsureDate(body.ValueDate, "valueDate");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var partner = await partners.Get(body.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The business partner is not a customer.");
        }

        var bankAccountCode = Subledger.RequiredText(body.BankAccountCode, "bankAccountCode", 32);
        var amount = AccountingFormat.ParseAmount(body.Amount, "amount");
        Subledger.EnsureAmountCurrency(body.Amount, currency, "amount");

        if (amount <= 0m)
        {
            throw new Rejection(
                "ACCOUNTING_AMOUNT_SIGN_INVALID",
                "A customer receipt requires a positive amount.");
        }

        var allocations = ParseAllocations(body.Allocations, amount, currency);
        await ValidateInvoicesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            body.CustomerId,
            currency,
            allocations,
            cancellationToken);

        var allocated = AccountingFormat.RoundMoney(allocations.Sum(x => x.Amount));
        var unapplied = AccountingFormat.RoundMoney(amount - allocated);

        var receiptId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(numbering, "receipt", body.LegalEntityId, cancellationToken);

        var receipt = new CustomerReceipt
        {
            Id = receiptId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Number = number,
            BankAccountCode = bankAccountCode,
            ValueDate = body.ValueDate,
            Currency = currency,
            Amount = amount,
            UnappliedAmount = unapplied,
            Status = SubledgerStatuses.Draft,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var rows = allocations.Select(allocation => new CustomerReceiptAllocation
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CustomerReceiptId = receiptId,
            CustomerInvoiceId = allocation.InvoiceId,
            Amount = allocation.Amount,
        }).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.CustomerReceipts.Add(receipt);
        database.CustomerReceiptAllocations.AddRange(rows);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerReceiptCreate,
            receiptId,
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
                SubledgerOperations.CustomerReceiptCreate,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.CustomerReceipts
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
                "The customer receipt was created concurrently under another identity.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.customer_receipt.create",
                "CustomerReceipt",
                receipt.Id,
                receipt.LegalEntityId,
                null,
                new
                {
                    receipt.Number,
                    receipt.CustomerId,
                    receipt.BankAccountCode,
                    receipt.ValueDate,
                    receipt.Currency,
                    receipt.Amount,
                    receipt.UnappliedAmount,
                    allocationCount = rows.Count,
                    receipt.Status,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{receipt.Version}\"";
        return Results.Created(
            $"/api/v1/customer-receipts/{receipt.Id}",
            await ViewAsync(database, receipt, cancellationToken));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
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

        var query = database.CustomerReceipts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (customerId is { } customer && customer != Guid.Empty)
        {
            query = query.Where(x => x.CustomerId == customer);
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
            .Select(receipt => View(receipt, allocations.GetValueOrDefault(receipt.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<CustomerReceiptView>(views, page));
    }

    internal static async Task<IResult> Post(
        Guid customerReceiptId,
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
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.CustomerReceipt, StringComparison.Ordinal)
                || existingJournal.SourceId != customerReceiptId))
        {
            throw new Rejection(
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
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
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer receipt matches the identifier.");

            if (postedReceipt.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, postedReceipt, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var receipt = await Subledger.LockCustomerReceiptAsync(database, tenantId, customerReceiptId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer receipt matches the identifier.");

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
                "ACCOUNTING_ENTRY_IMMUTABLE",
                "The customer receipt is already posted.",
                new Dictionary<string, string> { ["status"] = receipt.Status });
        }

        AccountingRequest.RequireVersion(request, receipt.Version);

        var entity = await legalEntities.Get(receipt.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        AccountingFormat.EnsureBaseCurrency(receipt.Currency, entity.BaseCurrency);

        var allocations = await database.CustomerReceiptAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerReceiptId == receipt.Id)
            .ToListAsync(cancellationToken);

        var allocated = AccountingFormat.RoundMoney(allocations.Sum(x => x.Amount));

        if (allocated > receipt.Amount)
        {
            throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
                "The allocations exceed the receipt amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = receipt.Amount.ToString("0.0000"),
                    ["allocated"] = allocated.ToString("0.0000"),
                });
        }

        var unapplied = AccountingFormat.RoundMoney(receipt.Amount - allocated);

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
                throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != receipt.LegalEntityId
                || invoice.CustomerId != receipt.CustomerId
                || invoice.Currency != receipt.Currency)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references an invoice of another customer, legal entity, or currency.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references a draft customer invoice.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            var open = AccountingFormat.RoundMoney(invoice.OpenAmount - allocation.Amount);

            if (open < 0m)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_EXCEEDS_OPEN",
                    "An allocation exceeds the customer invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["customerInvoiceId"] = invoice.Id.ToString(),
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
            receipt.LegalEntityId,
            [ControlRoles.Bank, ControlRoles.Ar],
            cancellationToken);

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
                [
                    Subledger.Debit(
                        accounts[ControlRoles.Bank],
                        receipt.Amount,
                        $"{receipt.Number} customer receipt"),
                    Subledger.Credit(
                        accounts[ControlRoles.Ar],
                        receipt.Amount,
                        $"{receipt.Number} customer receipt"),
                ],
                idempotencyKey,
                session.UserId,
                correlationId,
                now),
            cancellationToken);

        var posted = receipt with
        {
            Status = SubledgerStatuses.Posted,
            UnappliedAmount = unapplied,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = receipt.Version + 1,
        };

        database.Entry(receipt).CurrentValues.SetValues(posted);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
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
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The customer receipt changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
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
                "ACCOUNTING_POSTING_CONFLICT",
                "The customer receipt was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(services, journal.Entry, cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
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
                    allocationCount = allocations.Count,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{posted.Version}\"";
        return Results.Ok(await ViewAsync(database, posted, cancellationToken));
    }

    private static List<(Guid InvoiceId, decimal Amount)> ParseAllocations(
        List<CustomerReceiptAllocationRequest>? bodyAllocations,
        decimal receiptAmount,
        string currency)
    {
        if (bodyAllocations is null || bodyAllocations.Count == 0)
        {
            return [];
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

            if (allocation.CustomerInvoiceId == Guid.Empty || !seen.Add(allocation.CustomerInvoiceId))
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "Allocations reference distinct customer invoices.",
                    new Dictionary<string, string> { [$"allocations[{index}].customerInvoiceId"] = "Distinct and required." });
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
            allocations.Add((allocation.CustomerInvoiceId, amount));
        }

        total = AccountingFormat.RoundMoney(total);

        if (total > receiptAmount)
        {
            throw new Rejection(
                "ACCOUNTING_ALLOCATION_INVALID",
                "The allocations exceed the receipt amount.",
                new Dictionary<string, string>
                {
                    ["amount"] = receiptAmount.ToString("0.0000"),
                    ["allocated"] = total.ToString("0.0000"),
                });
        }

        return allocations;
    }

    private static async Task ValidateInvoicesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid customerId,
        string currency,
        IReadOnlyList<(Guid InvoiceId, decimal Amount)> allocations,
        CancellationToken cancellationToken)
    {
        if (allocations.Count == 0)
        {
            return;
        }

        var ids = allocations.Select(x => x.InvoiceId).Distinct().ToList();

        var invoices = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToListAsync(cancellationToken);

        var byId = invoices.ToDictionary(x => x.Id);

        foreach (var allocation in allocations)
        {
            if (!byId.TryGetValue(allocation.InvoiceId, out var invoice))
            {
                throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer invoice matches an allocation.");
            }

            if (invoice.LegalEntityId != legalEntityId
                || invoice.CustomerId != customerId
                || invoice.Currency != currency)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references an invoice of another customer, legal entity, or currency.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            if (invoice.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_INVALID",
                    "An allocation references a draft customer invoice.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = invoice.Id.ToString() });
            }

            if (allocation.Amount > invoice.OpenAmount)
            {
                throw new Rejection(
                    "ACCOUNTING_ALLOCATION_EXCEEDS_OPEN",
                    "An allocation exceeds the customer invoice open amount.",
                    new Dictionary<string, string>
                    {
                        ["customerInvoiceId"] = invoice.Id.ToString(),
                        ["openAmount"] = invoice.OpenAmount.ToString("0.0000"),
                    });
            }
        }
    }

    private static async Task<CustomerReceiptView> ViewAsync(
        AccountingDbContext database,
        CustomerReceipt receipt,
        CancellationToken cancellationToken)
    {
        var allocations = await AllocationsAsync(database, receipt.TenantId, [receipt.Id], cancellationToken);
        return View(receipt, allocations.GetValueOrDefault(receipt.Id) ?? []);
    }

    private static async Task<Dictionary<Guid, List<CustomerReceiptAllocation>>> AllocationsAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> receiptIds,
        CancellationToken cancellationToken)
    {
        if (receiptIds.Count == 0)
        {
            return [];
        }

        var identifiers = receiptIds.ToList();
        var rows = await database.CustomerReceiptAllocations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.CustomerReceiptId))
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.CustomerReceiptId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static CustomerReceiptView View(
        CustomerReceipt receipt,
        IReadOnlyList<CustomerReceiptAllocation> allocations) => new(
        receipt.Id,
        receipt.Number,
        receipt.CustomerId,
        receipt.LegalEntityId,
        receipt.BankAccountCode,
        receipt.ValueDate,
        receipt.Currency,
        receipt.Status,
        AccountingFormat.Money(receipt.Amount, receipt.Currency),
        AccountingFormat.Money(receipt.UnappliedAmount, receipt.Currency),
        receipt.JournalEntryId,
        receipt.PostedAt,
        receipt.Version,
        allocations.Select(allocation => new CustomerReceiptAllocationView(
            allocation.CustomerInvoiceId,
            AccountingFormat.Money(allocation.Amount, receipt.Currency))).ToList());
}
