using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ContractCreditExposure = ManufacturingWorks.Contracts.Accounting.CreditExposure;
using ContractCustomerInvoiceRequest = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceRequest;
using ContractCustomerInvoiceResult = ManufacturingWorks.Contracts.Accounting.CustomerInvoiceResult;
using ContractICreditExposureReader = ManufacturingWorks.Contracts.Accounting.ICreditExposureReader;
using ContractICustomerInvoicing = ManufacturingWorks.Contracts.Accounting.ICustomerInvoicing;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerInvoiceLineRequest(
    Guid ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? Description);

internal sealed record CustomerInvoiceCreateRequest(
    Guid CustomerId,
    Guid LegalEntityId,
    Guid DeliveryId,
    string? DeliveryNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string? Currency,
    Guid? CorrectsInvoiceId,
    List<CustomerInvoiceLineRequest>? Lines);

internal sealed record CustomerInvoiceLineView(
    Guid Id,
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    MoneyView UnitPrice,
    string TaxCode,
    decimal TaxRate,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount);

internal sealed record CustomerInvoiceView(
    Guid Id,
    string DocumentNumber,
    Guid CustomerId,
    Guid LegalEntityId,
    Guid DeliveryId,
    string DeliveryNumber,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string Currency,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    MoneyView OutstandingAmount,
    Guid? CorrectsInvoiceId,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerInvoiceLineView> Lines);

internal sealed record CustomerInvoiceLineInput(
    Guid ItemId,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    string TaxCode,
    string? Description);

internal sealed record PreparedCustomerInvoice(
    IReadOnlyList<PreparedCustomerInvoiceLine> Lines,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record PreparedCustomerInvoiceLine(
    Guid ItemId,
    string? Description,
    decimal Quantity,
    string Uom,
    decimal UnitPrice,
    decimal NetAmount,
    string TaxCode,
    decimal TaxRate,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record CustomerInvoicePostingResult(CustomerInvoice Invoice, JournalPosting Journal);

internal static class CustomerInvoicesEndpoints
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
        CustomerInvoiceCreateRequest body,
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
            SubledgerOperations.CustomerInvoiceCreate,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer invoice matches the idempotency key.");

            return Results.Ok(await ViewAsync(database, existing, cancellationToken));
        }

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        AccountingFormat.EnsureIdentifier(body.CustomerId, "customerId");
        AccountingFormat.EnsureIdentifier(body.DeliveryId, "deliveryId");
        Subledger.EnsureDate(body.InvoiceDate, "invoiceDate");
        Subledger.EnsureDate(body.DueDate, "dueDate");

        if (body.DueDate < body.InvoiceDate)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "dueDate may not precede invoiceDate.",
                new Dictionary<string, string> { ["dueDate"] = "On or after invoiceDate." });
        }

        var deliveryNumber = Subledger.RequiredText(body.DeliveryNumber, "deliveryNumber", 64);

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

        var inputs = new List<CustomerInvoiceLineInput>();

        var lineRequests = body.Lines ?? [];

        for (var index = 0; index < lineRequests.Count; index++)
        {
            var line = lineRequests[index] ?? throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A customer invoice line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");

            inputs.Add(new CustomerInvoiceLineInput(
                line.ItemId,
                line.Quantity ?? 0m,
                line.Uom ?? "",
                AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice"),
                line.TaxCode ?? "",
                line.Description));
        }

        var prepared = await CustomerInvoicePosting.PrepareAsync(
            database,
            tenantId,
            body.LegalEntityId,
            inputs,
            cancellationToken);

        var duplicate = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryId == body.DeliveryId,
                cancellationToken);

        if (duplicate is not null)
        {
            return Results.Ok(await ViewAsync(database, duplicate, cancellationToken));
        }

        var invoiceId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            numbering,
            SubledgerDocuments.CustomerInvoice,
            body.LegalEntityId,
            cancellationToken);

        var invoice = new CustomerInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Number = number,
            DeliveryId = body.DeliveryId,
            DeliveryNumber = deliveryNumber,
            InvoiceDate = body.InvoiceDate,
            DueDate = body.DueDate,
            PaymentTermsCode = CustomerInvoicePosting.Optional(body.PaymentTerms, "paymentTerms", 32),
            Currency = currency,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            OpenAmount = 0m,
            CorrectsInvoiceId = body.CorrectsInvoiceId,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = CustomerInvoicePosting.Lines(invoiceId, tenantId, prepared);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.CustomerInvoices.Add(invoice);
        database.CustomerInvoiceLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerInvoiceCreate,
            invoiceId,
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
                SubledgerOperations.CustomerInvoiceCreate,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.CustomerInvoices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
            }

            var identity = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryId == body.DeliveryId,
                    cancellationToken);

            if (identity is not null)
            {
                return Results.Ok(await ViewAsync(database, identity, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_DUPLICATE_INVOICE",
                "Another customer invoice claimed the same delivery concurrently.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.customer_invoice.create",
                "CustomerInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                null,
                new
                {
                    invoice.Number,
                    invoice.CustomerId,
                    invoice.DeliveryId,
                    invoice.DeliveryNumber,
                    invoice.Currency,
                    invoice.NetAmount,
                    invoice.TaxAmount,
                    invoice.GrossAmount,
                    invoice.Status,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{invoice.Version}\"";
        return Results.Created(
            $"/api/v1/customer-invoices/{invoice.Id}",
            await ViewAsync(database, invoice, cancellationToken));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        string? status,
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

        var query = database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (customerId is { } customer && customer != Guid.Empty)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (!SubledgerStatuses.Invoice.Contains(normalized))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a customer invoice status.",
                    new Dictionary<string, string> { ["status"] = "draft, posted, partially_paid, or paid." });
            }

            query = query.Where(x => x.Status == normalized);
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

        var lines = await CustomerInvoicePosting.LinesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(invoice => View(invoice, lines.GetValueOrDefault(invoice.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<CustomerInvoiceView>(views, page));
    }

    internal static async Task<IResult> Post(
        Guid customerInvoiceId,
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
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.CustomerInvoice, StringComparison.Ordinal)
                || existingJournal.SourceId != customerInvoiceId))
        {
            throw new Rejection(
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var postedInvoice = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == customerInvoiceId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer invoice matches the identifier.");

            if (postedInvoice.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, postedInvoice, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockCustomerInvoiceAsync(database, tenantId, customerInvoiceId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer invoice matches the identifier.");

        if (invoice.Status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (replayedJournal is not null && invoice.JournalEntryId == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await ViewAsync(database, invoice, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_ENTRY_IMMUTABLE",
                "The customer invoice is already posted.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        AccountingRequest.RequireVersion(request, invoice.Version);

        var entity = await legalEntities.Get(invoice.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        AccountingFormat.EnsureBaseCurrency(invoice.Currency, entity.BaseCurrency);

        var lines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CustomerInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection("ACCOUNTING_UNBALANCED", "The customer invoice carries no lines.");
        }

        var result = await CustomerInvoicePosting.PostLockedAsync(
            database,
            numbering,
            invoice,
            lines,
            tenantId,
            session.UserId,
            correlationId,
            idempotencyKey,
            now,
            cancellationToken);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The customer invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == customerInvoiceId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, current, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_POSTING_CONFLICT",
                "The customer invoice was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(services, result.Journal.Entry, cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.customer_invoice.post",
                "CustomerInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    invoice.Number,
                    status = result.Invoice.Status,
                    result.Invoice.OpenAmount,
                    journalEntryId = result.Journal.Entry.Id,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{result.Invoice.Version}\"";
        return Results.Ok(await ViewAsync(database, result.Invoice, cancellationToken));
    }

    private static async Task<CustomerInvoiceView> ViewAsync(
        AccountingDbContext database,
        CustomerInvoice invoice,
        CancellationToken cancellationToken)
    {
        var lines = await CustomerInvoicePosting.LinesAsync(
            database,
            invoice.TenantId,
            [invoice.Id],
            cancellationToken);

        return View(invoice, lines.GetValueOrDefault(invoice.Id) ?? []);
    }

    private static CustomerInvoiceView View(
        CustomerInvoice invoice,
        IReadOnlyList<CustomerInvoiceLine> lines) => new(
        invoice.Id,
        invoice.Number,
        invoice.CustomerId,
        invoice.LegalEntityId,
        invoice.DeliveryId,
        invoice.DeliveryNumber,
        invoice.InvoiceDate,
        invoice.DueDate,
        invoice.PaymentTermsCode,
        invoice.Currency,
        invoice.Status,
        AccountingFormat.Money(invoice.NetAmount, invoice.Currency),
        AccountingFormat.Money(invoice.TaxAmount, invoice.Currency),
        AccountingFormat.Money(invoice.GrossAmount, invoice.Currency),
        AccountingFormat.Money(Math.Max(0m, invoice.OpenAmount - invoice.CreditedAmount), invoice.Currency),
        invoice.CorrectsInvoiceId,
        invoice.JournalEntryId,
        invoice.PostedAt,
        invoice.Version,
        lines.Select(line => new CustomerInvoiceLineView(
            line.Id,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            AccountingFormat.Money(line.UnitPrice, invoice.Currency),
            line.TaxCode,
            line.TaxRate,
            AccountingFormat.Money(line.NetAmount, invoice.Currency),
            AccountingFormat.Money(line.TaxAmount, invoice.Currency),
            AccountingFormat.Money(line.GrossAmount, invoice.Currency))).ToList());
}

internal static class CustomerInvoicePosting
{
    internal static async Task<PreparedCustomerInvoice> PrepareAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyList<CustomerInvoiceLineInput>? bodyLines,
        CancellationToken cancellationToken)
    {
        if (bodyLines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A customer invoice requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            bodyLines.Where(x => x is not null).Select(x => x.TaxCode),
            "output",
            cancellationToken);

        var lines = new List<PreparedCustomerInvoiceLine>(bodyLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < bodyLines.Count; index++)
        {
            var line = bodyLines[index] ?? throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A customer invoice line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            AccountingFormat.EnsureIdentifier(line.ItemId, $"lines[{index}].itemId");

            if (line.Quantity <= 0m)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var quantity = AccountingFormat.RoundQuantity(line.Quantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var uom = Subledger.RequiredText(line.Uom, $"lines[{index}].uom", 16);

            if (line.UnitPrice < 0m)
            {
                throw new Rejection(
                    "ACCOUNTING_AMOUNT_SIGN_INVALID",
                    "A line unit price carries a non-negative amount.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Non-negative." });
            }

            var unitPrice = AccountingFormat.RoundMoney(line.UnitPrice);
            var code = (line.TaxCode ?? "").Trim().ToUpperInvariant();

            if (code.Length == 0)
            {
                throw new Rejection(
                    "ACCOUNTING_TAX_CODE_NOT_FOUND",
                    "A tax code is required on every invoice line.",
                    new Dictionary<string, string> { [$"lines[{index}].taxCode"] = "Required." });
            }

            var taxCode = taxCodes[code];

            var net = AccountingFormat.RoundMoney(quantity * unitPrice);
            var tax = AccountingFormat.RoundMoney(net * taxCode.Rate);

            netTotal += net;
            taxTotal += tax;

            lines.Add(new PreparedCustomerInvoiceLine(
                line.ItemId,
                Optional(line.Description, $"lines[{index}].description", 256),
                quantity,
                uom,
                unitPrice,
                net,
                taxCode.Code,
                taxCode.Rate,
                tax,
                net + tax));
        }

        netTotal = AccountingFormat.RoundMoney(netTotal);
        taxTotal = AccountingFormat.RoundMoney(taxTotal);
        var gross = AccountingFormat.RoundMoney(netTotal + taxTotal);

        if (gross <= 0m)
        {
            throw new Rejection(
                "ACCOUNTING_AMOUNT_SIGN_INVALID",
                "A customer invoice requires a positive total.");
        }

        return new PreparedCustomerInvoice(lines, netTotal, taxTotal, gross);
    }

    internal static List<CustomerInvoiceLine> Lines(
        Guid invoiceId,
        Guid tenantId,
        PreparedCustomerInvoice prepared) =>
        prepared.Lines.Select((line, index) => new CustomerInvoiceLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CustomerInvoiceId = invoiceId,
            LineNo = index + 1,
            ItemId = line.ItemId,
            Description = line.Description,
            Quantity = line.Quantity,
            Uom = line.Uom,
            UnitPrice = line.UnitPrice,
            NetAmount = line.NetAmount,
            TaxCode = line.TaxCode,
            TaxRate = line.TaxRate,
            TaxAmount = line.TaxAmount,
            GrossAmount = line.GrossAmount,
        }).ToList();

    internal static async Task<CustomerInvoicePostingResult> PostLockedAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        CustomerInvoice invoice,
        IReadOnlyList<CustomerInvoiceLine> lines,
        Guid tenantId,
        Guid userId,
        string correlationId,
        string idempotencyKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var roles = new List<string> { ControlRoles.Ar, ControlRoles.Revenue };

        if (lines.Any(x => x.TaxAmount > 0m))
        {
            roles.Add(ControlRoles.TaxOutput);
        }

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            roles,
            cancellationToken);

        var journalLines = new List<JournalLineInput>(lines.Count * 2 + 1)
        {
            Subledger.Debit(
                accounts[ControlRoles.Ar],
                invoice.GrossAmount,
                $"{invoice.Number} {invoice.DeliveryNumber}"),
        };

        foreach (var line in lines)
        {
            if (line.NetAmount > 0m)
            {
                journalLines.Add(Subledger.Credit(
                    accounts[ControlRoles.Revenue],
                    line.NetAmount,
                    $"{invoice.Number} {line.Description ?? line.ItemId.ToString()}"));
            }

            if (line.TaxAmount > 0m)
            {
                journalLines.Add(Subledger.Credit(
                    accounts[ControlRoles.TaxOutput],
                    line.TaxAmount,
                    $"{invoice.Number} tax {line.TaxCode}"));
            }
        }

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                invoice.LegalEntityId,
                invoice.InvoiceDate,
                invoice.Currency,
                $"Customer invoice {invoice.Number}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.CustomerInvoice,
                    invoice.Id,
                    SubledgerEvents.CustomerInvoicePosted),
                journalLines,
                idempotencyKey,
                userId,
                correlationId,
                now),
            cancellationToken);

        var posted = invoice with
        {
            Status = SubledgerStatuses.Posted,
            OpenAmount = invoice.GrossAmount,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = userId,
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(posted);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CustomerInvoicePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = invoice.LegalEntityId,
                    customerInvoiceId = invoice.Id,
                    customerId = invoice.CustomerId,
                    deliveryId = invoice.DeliveryId,
                    deliveryNumber = invoice.DeliveryNumber,
                    documentNumber = invoice.Number,
                    outstandingAmount = invoice.GrossAmount,
                    currencyCode = invoice.Currency,
                    occurredAt = now,
                },
                now,
                correlationId));

        return new CustomerInvoicePostingResult(posted, journal);
    }

    internal static async Task<Dictionary<Guid, List<CustomerInvoiceLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> invoiceIds,
        CancellationToken cancellationToken)
    {
        if (invoiceIds.Count == 0)
        {
            return [];
        }

        var identifiers = invoiceIds.ToList();
        var lines = await database.CustomerInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.CustomerInvoiceId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.CustomerInvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static string? Optional(string? value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();

        if (text.Length > maxLength)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return text;
    }
}

public sealed class CustomerInvoicing(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    IBusinessPartnerDirectory partners,
    IDocumentNumbering numbering,
    IHttpContextAccessor httpContextAccessor,
    IServiceProvider services) : ContractICustomerInvoicing
{
    public async Task<ContractCustomerInvoiceResult> RequestInvoice(
        ContractCustomerInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "Customer invoicing requires an active request.");

        var session = context.User.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = (request.IdempotencyKey ?? "").Trim();

        if (idempotencyKey.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "IdempotencyKey is required and may not exceed 200 characters.");
        }

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerInvoiceRequest,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer invoice matches the idempotency key.");

            return Result(existing);
        }

        AccountingFormat.EnsureIdentifier(request.LegalEntityId, "legalEntityId");
        AccountingFormat.EnsureIdentifier(request.CustomerId, "customerId");
        AccountingFormat.EnsureIdentifier(request.DeliveryId, "deliveryId");
        Subledger.EnsureDate(request.InvoiceDate, "invoiceDate");

        var deliveryNumber = Subledger.RequiredText(request.DeliveryNumber, "deliveryNumber", 64);

        var entity = await legalEntities.Get(request.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(request.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var partner = await partners.Get(request.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The business partner is not a customer.");
        }

        if (request.Lines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A customer invoice requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var inputs = new List<CustomerInvoiceLineInput>(request.Lines.Count);

        foreach (var line in request.Lines)
        {
            if (line is null)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A customer invoice line may not be null.",
                    new Dictionary<string, string> { ["lines"] = "No null line." });
            }

            inputs.Add(new CustomerInvoiceLineInput(
                line.ItemId,
                line.Quantity,
                line.Uom,
                line.UnitPrice,
                line.TaxCode ?? "",
                line.Description));
        }

        var prepared = await CustomerInvoicePosting.PrepareAsync(
            database,
            tenantId,
            request.LegalEntityId,
            inputs,
            cancellationToken);

        var duplicate = await database.CustomerInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.DeliveryId == request.DeliveryId,
                cancellationToken);

        if (duplicate is not null)
        {
            if (duplicate.Status == SubledgerStatuses.Draft)
            {
                throw new Rejection(
                    "ACCOUNTING_DUPLICATE_INVOICE",
                    "A draft customer invoice already exists for the delivery.",
                    new Dictionary<string, string> { ["customerInvoiceId"] = duplicate.Id.ToString() });
            }

            return Result(duplicate);
        }

        var invoiceId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            numbering,
            SubledgerDocuments.CustomerInvoice,
            request.LegalEntityId,
            cancellationToken);
        var now = DateTimeOffset.UtcNow;

        var invoice = new CustomerInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            LegalEntityId = request.LegalEntityId,
            CustomerId = request.CustomerId,
            Number = number,
            DeliveryId = request.DeliveryId,
            DeliveryNumber = deliveryNumber,
            InvoiceDate = request.InvoiceDate,
            DueDate = request.InvoiceDate.AddDays(30),
            PaymentTermsCode = CustomerInvoicePosting.Optional(request.PaymentTermsCode, "paymentTermsCode", 32),
            Currency = currency,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            OpenAmount = 0m,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = CustomerInvoicePosting.Lines(invoiceId, tenantId, prepared);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.CustomerInvoices.Add(invoice);
        database.CustomerInvoiceLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerInvoiceRequest,
            invoiceId,
            invoice.CreatedAt);

        var result = await CustomerInvoicePosting.PostLockedAsync(
            database,
            numbering,
            invoice,
            lines,
            tenantId,
            session.UserId,
            context.TraceIdentifier,
            idempotencyKey,
            now,
            cancellationToken);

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
                SubledgerOperations.CustomerInvoiceRequest,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.CustomerInvoices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    return Result(existing);
                }
            }

            var identity = await database.CustomerInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.DeliveryId == request.DeliveryId,
                    cancellationToken);

            if (identity is not null && identity.Status != SubledgerStatuses.Draft)
            {
                return Result(identity);
            }

            throw new Rejection(
                "ACCOUNTING_DUPLICATE_INVOICE",
                "Another customer invoice claimed the same delivery concurrently.");
        }

        await Subledger.AuditJournalAsync(services, result.Journal.Entry, cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.customer_invoice.post",
                "CustomerInvoice",
                result.Invoice.Id,
                result.Invoice.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    result.Invoice.Number,
                    result.Invoice.CustomerId,
                    result.Invoice.DeliveryId,
                    status = result.Invoice.Status,
                    result.Invoice.OpenAmount,
                    journalEntryId = result.Journal.Entry.Id,
                }),
            cancellationToken);

        return Result(result.Invoice);
    }

    private static ContractCustomerInvoiceResult Result(CustomerInvoice invoice) => new(
        invoice.Id,
        invoice.Number,
        invoice.NetAmount,
        invoice.TaxAmount,
        invoice.GrossAmount,
        invoice.Currency);
}

public sealed class CreditExposureReader(
    AccountingDbContext database,
    ILegalEntityDirectory legalEntities,
    ICustomerCreditSettings customerCreditSettings,
    IHttpContextAccessor httpContextAccessor,
    IConfiguration configuration) : ContractICreditExposureReader
{
    public async Task<ContractCreditExposure> Get(
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "Credit exposure requires an active request.");

        var session = context.User.Session();
        var tenantId = session.RequiredTenantId;
        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        var settings = await customerCreditSettings.Get(customerId, legalEntityId, cancellationToken);

        var exposure = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.CustomerId == customerId
                && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid))
            .SumAsync(x => (decimal?)x.OpenAmount, cancellationToken) ?? 0m;

        var credited = await database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.CustomerId == customerId
                && x.Status == SubledgerStatuses.Posted)
            .SumAsync(x => (decimal?)x.GrossAmount, cancellationToken) ?? 0m;

        exposure = AccountingFormat.RoundMoney(exposure - credited);

        var creditLimit = settings?.CreditLimit is { } profileLimit && profileLimit > 0m
            ? AccountingFormat.RoundMoney(profileLimit)
            : ConfiguredCreditLimit(configuration);

        return new ContractCreditExposure(
            AccountingFormat.RoundMoney(exposure),
            creditLimit,
            entity.BaseCurrency,
            settings is { IsActive: false });
    }

    private static decimal ConfiguredCreditLimit(IConfiguration configuration)
    {
        var raw = configuration["Accounting:DefaultCreditLimit"];

        if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var limit) || limit <= 0m)
        {
            return 999_999_999_999_999m;
        }

        return AccountingFormat.RoundMoney(limit);
    }
}
