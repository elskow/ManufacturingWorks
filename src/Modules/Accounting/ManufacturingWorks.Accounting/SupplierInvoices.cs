using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record SupplierInvoiceLineRequest(
    Guid ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? AccountRole,
    string? Description);

internal sealed record SupplierInvoiceCreateRequest(
    Guid SupplierId,
    string? SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    Guid? MatchReferenceId,
    DateOnly InvoiceDate,
    DateOnly DueDate,
    string? PaymentTerms,
    string? Currency,
    string? OverrideReason,
    Guid? CorrectsInvoiceId,
    List<SupplierInvoiceLineRequest>? Lines);

internal sealed record SupplierInvoiceLineView(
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
    MoneyView GrossAmount,
    string AccountRole);

internal sealed record SupplierInvoiceView(
    Guid Id,
    string DocumentNumber,
    Guid SupplierId,
    string SupplierInvoiceNumber,
    Guid LegalEntityId,
    Guid? PurchaseOrderId,
    Guid? GoodsReceiptId,
    Guid? MatchReferenceId,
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
    bool Duplicate,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<SupplierInvoiceLineView> Lines);

internal static class SupplierInvoicesEndpoints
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
        SupplierInvoiceCreateRequest body,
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
            SubledgerOperations.SupplierInvoiceCreate,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier invoice matches the idempotency key.");

            return Results.Ok(await ViewAsync(database, existing, true, cancellationToken));
        }

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        AccountingFormat.EnsureIdentifier(body.SupplierId, "supplierId");
        Subledger.EnsureDate(body.InvoiceDate, "invoiceDate");
        Subledger.EnsureDate(body.DueDate, "dueDate");

        if (body.DueDate < body.InvoiceDate)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "dueDate may not precede invoiceDate.",
                new Dictionary<string, string> { ["dueDate"] = "On or after invoiceDate." });
        }

        var supplierInvoiceNumber = Subledger.RequiredText(body.SupplierInvoiceNumber, "supplierInvoiceNumber", 64);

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

        var prepared = await PrepareLinesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            currency,
            body.Lines,
            cancellationToken);

        var duplicate = await database.SupplierInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.SupplierId == body.SupplierId
                    && x.SupplierInvoiceNumber == supplierInvoiceNumber,
                cancellationToken);

        if (duplicate is not null)
        {
            if (duplicate.GrossAmount != prepared.GrossAmount
                || !string.Equals(duplicate.Currency, currency, StringComparison.Ordinal))
            {
                throw new Rejection(
                    "ACCOUNTING_DUPLICATE_INVOICE",
                    "A supplier invoice with the same supplier and invoice number already exists with a different amount.",
                    new Dictionary<string, string>
                    {
                        ["supplierInvoiceId"] = duplicate.Id.ToString(),
                        ["documentNumber"] = duplicate.Number,
                    });
            }

            return Results.Ok(await ViewAsync(database, duplicate, true, cancellationToken));
        }

        var invoiceId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            numbering,
            SubledgerDocuments.SupplierInvoice,
            body.LegalEntityId,
            cancellationToken);

        var invoice = new SupplierInvoice
        {
            Id = invoiceId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Number = number,
            SupplierInvoiceNumber = supplierInvoiceNumber,
            PurchaseOrderId = body.PurchaseOrderId,
            GoodsReceiptId = body.GoodsReceiptId,
            MatchReferenceId = body.MatchReferenceId ?? body.GoodsReceiptId,
            InvoiceDate = body.InvoiceDate,
            DueDate = body.DueDate,
            PaymentTermsCode = NormalizeOptional(body.PaymentTerms, "paymentTerms", 32),
            Currency = currency,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            OpenAmount = 0m,
            CorrectsInvoiceId = body.CorrectsInvoiceId,
            OverrideReason = NormalizeOptional(body.OverrideReason, "overrideReason", 512),
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = prepared.Lines.Select((line, index) => new SupplierInvoiceLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SupplierInvoiceId = invoiceId,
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
            AccountRole = line.AccountRole,
        }).ToList();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.SupplierInvoices.Add(invoice);
        database.SupplierInvoiceLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierInvoiceCreate,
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
                SubledgerOperations.SupplierInvoiceCreate,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.SupplierInvoices
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    return Results.Ok(await ViewAsync(database, existing, true, cancellationToken));
                }
            }

            var identity = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId
                        && x.SupplierId == body.SupplierId
                        && x.SupplierInvoiceNumber == supplierInvoiceNumber,
                    cancellationToken);

            if (identity is not null && identity.GrossAmount == prepared.GrossAmount)
            {
                return Results.Ok(await ViewAsync(database, identity, true, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_DUPLICATE_INVOICE",
                "Another supplier invoice claimed the same supplier invoice number concurrently.");
        }

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.supplier_invoice.create",
                "SupplierInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                null,
                new
                {
                    invoice.Number,
                    invoice.SupplierInvoiceNumber,
                    invoice.SupplierId,
                    invoice.Currency,
                    invoice.NetAmount,
                    invoice.TaxAmount,
                    invoice.GrossAmount,
                    invoice.Status,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{invoice.Version}\"";
        return Results.Created(
            $"/api/v1/supplier-invoices/{invoice.Id}",
            await ViewAsync(database, invoice, false, cancellationToken));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? supplierId,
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

        var query = database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (supplierId is { } supplier && supplier != Guid.Empty)
        {
            query = query.Where(x => x.SupplierId == supplier);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim();

            if (!SubledgerStatuses.Invoice.Contains(normalized))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status is not a supplier invoice status.",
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

        var lines = await LinesAsync(database, tenantId, rows.Select(x => x.Id).ToList(), cancellationToken);
        var views = rows
            .Select(invoice => View(invoice, lines.GetValueOrDefault(invoice.Id) ?? [], false))
            .ToList();

        return Results.Ok(new PageView<SupplierInvoiceView>(views, page));
    }

    internal static async Task<IResult> Post(
        Guid supplierInvoiceId,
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
            && (!string.Equals(existingJournal.SourceType, SubledgerDocuments.SupplierInvoice, StringComparison.Ordinal)
                || existingJournal.SourceId != supplierInvoiceId))
        {
            throw new Rejection(
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var alreadyPosted = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierInvoiceId,
                    cancellationToken)
                ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier invoice matches the identifier.");

            if (alreadyPosted.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, alreadyPosted, false, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockSupplierInvoiceAsync(database, tenantId, supplierInvoiceId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No supplier invoice matches the identifier.");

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
                return Results.Ok(await ViewAsync(database, invoice, false, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_ENTRY_IMMUTABLE",
                "The supplier invoice is already posted.",
                new Dictionary<string, string> { ["status"] = invoice.Status });
        }

        AccountingRequest.RequireVersion(request, invoice.Version);

        var entity = await legalEntities.Get(invoice.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        AccountingFormat.EnsureBaseCurrency(invoice.Currency, entity.BaseCurrency);

        var lines = await database.SupplierInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierInvoiceId == invoice.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection("ACCOUNTING_UNBALANCED", "The supplier invoice carries no lines.");
        }

        var matched = invoice.MatchReferenceId is not null
            || invoice.PurchaseOrderId is not null
            || invoice.GoodsReceiptId is not null;

        if (!matched
            && (string.IsNullOrWhiteSpace(invoice.OverrideReason)
                || !session.Holds(AccountingPermissions.MatchOverride)))
        {
            throw new Rejection(
                "ACCOUNTING_MATCH_REFERENCE_REQUIRED",
                "A supplier invoice needs a three-way match reference, or the match override permission with a reason.",
                new Dictionary<string, string>
                {
                    ["matchReferenceId"] = "Required without an override.",
                    ["overrideReason"] = "Required when posting without a match reference.",
                });
        }

        var roles = new List<string> { ControlRoles.Ap };

        if (lines.Any(x => x.TaxAmount > 0m))
        {
            roles.Add(ControlRoles.TaxInput);
        }

        roles.AddRange(lines
            .Select(x => x.AccountRole.Length > 0 ? x.AccountRole : ControlRoles.Expense)
            .Distinct(StringComparer.Ordinal));

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            invoice.LegalEntityId,
            roles,
            cancellationToken);

        var journalLines = new List<JournalLineInput>(lines.Count * 2 + 1);

        foreach (var line in lines)
        {
            var role = line.AccountRole.Length > 0 ? line.AccountRole : ControlRoles.Expense;
            var debitAccount = accounts[role];

            if (line.NetAmount > 0m)
            {
                journalLines.Add(Subledger.Debit(
                    debitAccount,
                    line.NetAmount,
                    $"{invoice.Number} {line.Description ?? line.ItemId.ToString()}"));
            }

            if (line.TaxAmount > 0m)
            {
                journalLines.Add(Subledger.Debit(
                    accounts[ControlRoles.TaxInput],
                    line.TaxAmount,
                    $"{invoice.Number} tax {line.TaxCode}"));
            }
        }

        journalLines.Add(Subledger.Credit(
            accounts[ControlRoles.Ap],
            invoice.GrossAmount,
            $"{invoice.Number} {invoice.SupplierInvoiceNumber}"));

        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                invoice.LegalEntityId,
                invoice.InvoiceDate,
                invoice.Currency,
                $"Supplier invoice {invoice.Number}",
                new JournalSource(
                    "Accounting",
                    SubledgerDocuments.SupplierInvoice,
                    invoice.Id,
                    SubledgerEvents.SupplierInvoicePosted),
                journalLines,
                idempotencyKey,
                session.UserId,
                correlationId,
                now),
            cancellationToken);

        var postedInvoice = invoice with
        {
            Status = SubledgerStatuses.Posted,
            OpenAmount = invoice.GrossAmount,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(postedInvoice);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SupplierInvoicePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = invoice.LegalEntityId,
                    supplierInvoiceId = invoice.Id,
                    supplierId = invoice.SupplierId,
                    supplierInvoiceNumber = invoice.SupplierInvoiceNumber,
                    documentNumber = invoice.Number,
                    outstandingAmount = invoice.GrossAmount,
                    currencyCode = invoice.Currency,
                    dueDate = invoice.DueDate,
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
            throw new Rejection("PLATFORM_CONCURRENCY_CONFLICT", "The supplier invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.SupplierInvoices
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierInvoiceId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await ViewAsync(database, current, false, cancellationToken));
            }

            throw new Rejection(
                "ACCOUNTING_POSTING_CONFLICT",
                "The supplier invoice was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(services, journal.Entry, cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.supplier_invoice.post",
                "SupplierInvoice",
                invoice.Id,
                invoice.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    invoice.Number,
                    status = postedInvoice.Status,
                    postedInvoice.OpenAmount,
                    journalEntryId = journal.Entry.Id,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{postedInvoice.Version}\"";
        return Results.Ok(await ViewAsync(database, postedInvoice, false, cancellationToken));
    }

    private static async Task<PreparedSupplierInvoice> PrepareLinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string currency,
        List<SupplierInvoiceLineRequest>? bodyLines,
        CancellationToken cancellationToken)
    {
        if (bodyLines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A supplier invoice requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            bodyLines.Where(x => x is not null).Select(x => x.TaxCode),
            "input",
            cancellationToken);

        var lines = new List<PreparedSupplierLine>(bodyLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < bodyLines.Count; index++)
        {
            var line = bodyLines[index] ?? throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A supplier invoice line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            AccountingFormat.EnsureIdentifier(line.ItemId, $"lines[{index}].itemId");

            if (line.Quantity is not { } requestedQuantity || requestedQuantity <= 0m)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var quantity = AccountingFormat.RoundQuantity(requestedQuantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A line quantity must be greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            var uom = Subledger.RequiredText(line.Uom, $"lines[{index}].uom", 16);
            var unitPrice = AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice");
            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");
            var taxCode = taxCodes[NormalizeTaxCode(line.TaxCode)];

            var net = AccountingFormat.RoundMoney(quantity * unitPrice);
            var tax = AccountingFormat.RoundMoney(net * taxCode.Rate);
            var role = NormalizeAccountRole(line.AccountRole, index);

            netTotal += net;
            taxTotal += tax;

            lines.Add(new PreparedSupplierLine(
                line.ItemId,
                NormalizeOptional(line.Description, $"lines[{index}].description", 256),
                quantity,
                uom,
                unitPrice,
                net,
                taxCode.Code,
                taxCode.Rate,
                tax,
                net + tax,
                role));
        }

        netTotal = AccountingFormat.RoundMoney(netTotal);
        taxTotal = AccountingFormat.RoundMoney(taxTotal);
        var gross = AccountingFormat.RoundMoney(netTotal + taxTotal);

        if (gross <= 0m)
        {
            throw new Rejection(
                "ACCOUNTING_AMOUNT_SIGN_INVALID",
                "A supplier invoice requires a positive total.");
        }

        return new PreparedSupplierInvoice(lines, netTotal, taxTotal, gross);
    }

    private static string NormalizeTaxCode(string? value)
    {
        var code = (value ?? "").Trim().ToUpperInvariant();

        if (code.Length == 0)
        {
            throw new Rejection(
                "ACCOUNTING_TAX_CODE_NOT_FOUND",
                "A tax code is required on every invoice line.",
                new Dictionary<string, string> { ["taxCode"] = "Required." });
        }

        return code;
    }

    private static string NormalizeAccountRole(string? value, int index)
    {
        var role = string.IsNullOrWhiteSpace(value)
            ? ControlRoles.Expense
            : value.Trim().ToLowerInvariant();

        if (role is not ControlRoles.Expense and not ControlRoles.GrIr)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A supplier invoice line account role must be expense or gr_ir.",
                new Dictionary<string, string> { [$"lines[{index}].accountRole"] = "expense or gr_ir." });
        }

        return role;
    }

    private static string? NormalizeOptional(string? value, string field, int maxLength)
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

    private static async Task<SupplierInvoiceView> ViewAsync(
        AccountingDbContext database,
        SupplierInvoice invoice,
        bool duplicate,
        CancellationToken cancellationToken)
    {
        var lines = await LinesAsync(database, invoice.TenantId, [invoice.Id], cancellationToken);
        return View(invoice, lines.GetValueOrDefault(invoice.Id) ?? [], duplicate);
    }

    private static async Task<Dictionary<Guid, List<SupplierInvoiceLine>>> LinesAsync(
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
        var lines = await database.SupplierInvoiceLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.SupplierInvoiceId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.SupplierInvoiceId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    private static SupplierInvoiceView View(
        SupplierInvoice invoice,
        IReadOnlyList<SupplierInvoiceLine> lines,
        bool duplicate) => new(
        invoice.Id,
        invoice.Number,
        invoice.SupplierId,
        invoice.SupplierInvoiceNumber,
        invoice.LegalEntityId,
        invoice.PurchaseOrderId,
        invoice.GoodsReceiptId,
        invoice.MatchReferenceId,
        invoice.InvoiceDate,
        invoice.DueDate,
        invoice.PaymentTermsCode,
        invoice.Currency,
        invoice.Status,
        AccountingFormat.Money(invoice.NetAmount, invoice.Currency),
        AccountingFormat.Money(invoice.TaxAmount, invoice.Currency),
        AccountingFormat.Money(invoice.GrossAmount, invoice.Currency),
        AccountingFormat.Money(invoice.OpenAmount, invoice.Currency),
        invoice.CorrectsInvoiceId,
        duplicate,
        invoice.JournalEntryId,
        invoice.PostedAt,
        invoice.Version,
        lines.Select(line => new SupplierInvoiceLineView(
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
            AccountingFormat.Money(line.GrossAmount, invoice.Currency),
            line.AccountRole)).ToList());

    private sealed record PreparedSupplierInvoice(
        IReadOnlyList<PreparedSupplierLine> Lines,
        decimal NetAmount,
        decimal TaxAmount,
        decimal GrossAmount);

    private sealed record PreparedSupplierLine(
        Guid ItemId,
        string? Description,
        decimal Quantity,
        string Uom,
        decimal UnitPrice,
        decimal NetAmount,
        string TaxCode,
        decimal TaxRate,
        decimal TaxAmount,
        decimal GrossAmount,
        string AccountRole);
}
