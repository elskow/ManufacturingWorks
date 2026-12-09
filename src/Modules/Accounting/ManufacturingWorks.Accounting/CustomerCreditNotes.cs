using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record CustomerCreditNoteLineRequest(
    Guid? ItemId,
    decimal? Quantity,
    string? Uom,
    MoneyPayload? UnitPrice,
    string? TaxCode,
    string? Description);

internal sealed record CustomerCreditNoteCreateRequest(
    Guid CustomerId,
    Guid LegalEntityId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string? Currency,
    string? Reason,
    List<CustomerCreditNoteLineRequest>? Lines);

internal sealed record CustomerCreditNoteLineView(
    Guid Id,
    Guid? ItemId,
    string Description,
    decimal? Quantity,
    string? Uom,
    MoneyView? UnitPrice,
    string? TaxCode,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount);

internal sealed record CustomerCreditNoteView(
    Guid Id,
    string DocumentNumber,
    Guid LegalEntityId,
    Guid CustomerId,
    Guid CorrectsInvoiceId,
    DateOnly CreditDate,
    string Currency,
    string Reason,
    string Status,
    MoneyView NetAmount,
    MoneyView TaxAmount,
    MoneyView GrossAmount,
    Guid? JournalEntryId,
    DateTimeOffset? PostedAt,
    int Version,
    IReadOnlyList<CustomerCreditNoteLineView> Lines);

internal sealed record PreparedCustomerCreditNoteLine(
    Guid? ItemId,
    string Description,
    decimal Quantity,
    string? Uom,
    decimal UnitPrice,
    string TaxCode,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal sealed record PreparedCustomerCreditNote(
    IReadOnlyList<PreparedCustomerCreditNoteLine> Lines,
    decimal NetAmount,
    decimal TaxAmount,
    decimal GrossAmount);

internal static class CustomerCreditNotesEndpoints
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
        CustomerCreditNoteCreateRequest body,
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
            SubledgerOperations.CustomerCreditNoteCreate,
            cancellationToken);

        var replayed = await ReplayAsync(database, tenantId, idempotent, body, cancellationToken);

        if (replayed is not null)
        {
            return replayed;
        }

        AccountingFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        AccountingFormat.EnsureIdentifier(body.CustomerId, "customerId");
        AccountingFormat.EnsureIdentifier(body.CorrectsInvoiceId, "correctsInvoiceId");
        Subledger.EnsureDate(body.CreditDate, "creditDate");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection("ACCOUNTING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");
        AccountingFormat.EnsureBaseCurrency(currency, entity.BaseCurrency);

        var reason = Subledger.RequiredText(body.Reason, "reason", 512);

        var partner = await partners.Get(body.CustomerId, cancellationToken);

        if (!partner.IsCustomer)
        {
            throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The business partner is not a customer.");
        }

        var prepared = await CustomerCreditNotePosting.PrepareAsync(
            database,
            tenantId,
            body.LegalEntityId,
            currency,
            body.Lines,
            cancellationToken);

        var creditNoteId = Guid.NewGuid();

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var invoice = await Subledger.LockCustomerInvoiceAsync(
            database,
            tenantId,
            body.CorrectsInvoiceId,
            cancellationToken);

        var raced = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            cancellationToken);

        var racedReplay = await ReplayAsync(database, tenantId, raced, body, cancellationToken);

        if (racedReplay is not null)
        {
            return racedReplay;
        }

        if (invoice is null
            || invoice.Status is not (SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid)
            || invoice.CustomerId != body.CustomerId
            || invoice.LegalEntityId != body.LegalEntityId
            || !string.Equals(invoice.Currency, currency, StringComparison.Ordinal))
        {
            return Conflict(
                httpContext,
                "ACCOUNTING_CREDIT_NOTE_INVOICE_INVALID",
                "The corrected invoice must be posted or partially paid and match the credit note customer, legal entity, and currency.",
                new Dictionary<string, string> { ["correctsInvoiceId"] = body.CorrectsInvoiceId.ToString() });
        }

        var remaining = AccountingFormat.RoundMoney(invoice.GrossAmount - invoice.CreditedAmount);

        if (prepared.GrossAmount > remaining)
        {
            return Conflict(
                httpContext,
                "ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE",
                "The credit note gross amount exceeds the invoice gross amount less the amount already credited.",
                new Dictionary<string, string>
                {
                    ["remainingCreditableAmount"] = remaining.ToString("0.0000", CultureInfo.InvariantCulture),
                });
        }

        var number = await Subledger.NumberAsync(
            numbering,
            SubledgerDocuments.CustomerCreditNote,
            body.LegalEntityId,
            cancellationToken);

        var journal = await CustomerCreditNotePosting.PostJournalAsync(
            database,
            numbering,
            tenantId,
            body.LegalEntityId,
            creditNoteId,
            number,
            invoice.Number,
            body.CreditDate,
            currency,
            prepared,
            session.UserId,
            httpContext.TraceIdentifier,
            now,
            cancellationToken);

        var creditNote = new CustomerCreditNote
        {
            Id = creditNoteId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            CustomerId = body.CustomerId,
            Number = number,
            CorrectsInvoiceId = invoice.Id,
            CreditDate = body.CreditDate,
            Currency = currency,
            Reason = reason,
            Status = SubledgerStatuses.Posted,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = CustomerCreditNotePosting.Lines(creditNoteId, tenantId, prepared);

        database.CustomerCreditNotes.Add(creditNote);
        database.CustomerCreditNoteLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.CustomerCreditNoteCreate,
            creditNoteId,
            now);

        var creditedInvoice = invoice with
        {
            CreditedAmount = AccountingFormat.RoundMoney(invoice.CreditedAmount + prepared.GrossAmount),
            Version = invoice.Version + 1,
        };

        database.Entry(invoice).CurrentValues.SetValues(creditedInvoice);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CustomerCreditNotePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = creditNote.LegalEntityId,
                    customerCreditNoteId = creditNote.Id,
                    customerId = creditNote.CustomerId,
                    correctsInvoiceId = creditNote.CorrectsInvoiceId,
                    documentNumber = creditNote.Number,
                    netAmount = creditNote.NetAmount,
                    taxAmount = creditNote.TaxAmount,
                    grossAmount = creditNote.GrossAmount,
                    currencyCode = creditNote.Currency,
                    occurredAt = now,
                },
                now,
                httpContext.TraceIdentifier));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new Rejection(
                "PLATFORM_CONCURRENCY_CONFLICT",
                "The corrected customer invoice changed while the credit note was processed.");
        }
        catch (DbUpdateException exception) when (AccountingErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var claimed = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.CustomerCreditNoteCreate,
                cancellationToken);

            if (claimed is not null)
            {
                var existing = await database.CustomerCreditNotes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == claimed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    return Results.Ok(await ViewAsync(database, existing, cancellationToken));
                }
            }

            throw new Rejection(
                "ACCOUNTING_POSTING_CONFLICT",
                "The customer credit note was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(services, journal.Entry, cancellationToken);

        await AccountingAudit.AppendAsync(
            services,
            new AuditEntry(
                "accounting.customer_credit_note.post",
                "CustomerCreditNote",
                creditNote.Id,
                creditNote.LegalEntityId,
                null,
                new
                {
                    creditNote.Number,
                    creditNote.CustomerId,
                    creditNote.CorrectsInvoiceId,
                    creditNote.Currency,
                    creditNote.NetAmount,
                    creditNote.TaxAmount,
                    creditNote.GrossAmount,
                    creditNote.Status,
                    journalEntryId = journal.Entry.Id,
                }),
            cancellationToken);

        httpContext.Response.Headers.ETag = $"\"{creditNote.Version}\"";
        return Results.Created(
            $"/api/v1/customer-credit-notes/{creditNote.Id}",
            View(creditNote, lines));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? customerId,
        Guid? correctsInvoiceId,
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

        var query = database.CustomerCreditNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (customerId is { } customer && customer != Guid.Empty)
        {
            query = query.Where(x => x.CustomerId == customer);
        }

        if (correctsInvoiceId is { } invoice && invoice != Guid.Empty)
        {
            query = query.Where(x => x.CorrectsInvoiceId == invoice);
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

        var lines = await CustomerCreditNotePosting.LinesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(note => View(note, lines.GetValueOrDefault(note.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<CustomerCreditNoteView>(views, page));
    }

    internal static async Task<IResult> Get(
        Guid customerCreditNoteId,
        AccountingDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(AccountingPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var note = await database.CustomerCreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == customerCreditNoteId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer credit note matches the identifier.");

        return Results.Ok(await ViewAsync(database, note, cancellationToken));
    }

    private static async Task<IResult?> ReplayAsync(
        AccountingDbContext database,
        Guid tenantId,
        IdempotencyKey? idempotent,
        CustomerCreditNoteCreateRequest body,
        CancellationToken cancellationToken)
    {
        if (idempotent is null)
        {
            return null;
        }

        var stored = await database.CustomerCreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No customer credit note matches the idempotency key.");

        var storedLines = await CustomerCreditNotePosting.LinesAsync(
            database,
            tenantId,
            [stored.Id],
            cancellationToken);

        var rows = storedLines.GetValueOrDefault(stored.Id) ?? [];

        if (!Matches(stored, rows, body))
        {
            throw new Rejection(
                "ACCOUNTING_IDEMPOTENCY_KEY_REUSED",
                "The Idempotency-Key was already used by a different customer credit note.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used with different content." });
        }

        return Results.Ok(View(stored, rows));
    }

    private static async Task<CustomerCreditNoteView> ViewAsync(
        AccountingDbContext database,
        CustomerCreditNote note,
        CancellationToken cancellationToken)
    {
        var lines = await CustomerCreditNotePosting.LinesAsync(
            database,
            note.TenantId,
            [note.Id],
            cancellationToken);

        return View(note, lines.GetValueOrDefault(note.Id) ?? []);
    }

    private static CustomerCreditNoteView View(
        CustomerCreditNote note,
        IReadOnlyList<CustomerCreditNoteLine> lines) => new(
        note.Id,
        note.Number,
        note.LegalEntityId,
        note.CustomerId,
        note.CorrectsInvoiceId,
        note.CreditDate,
        note.Currency,
        note.Reason,
        note.Status,
        AccountingFormat.Money(note.NetAmount, note.Currency),
        AccountingFormat.Money(note.TaxAmount, note.Currency),
        AccountingFormat.Money(note.GrossAmount, note.Currency),
        note.JournalEntryId,
        note.PostedAt,
        note.Version,
        lines.Select(line => new CustomerCreditNoteLineView(
            line.Id,
            line.ItemId,
            line.Description,
            line.Quantity,
            line.Uom,
            line.UnitPrice is { } unitPrice ? AccountingFormat.Money(unitPrice, note.Currency) : null,
            line.TaxCode,
            AccountingFormat.Money(line.NetAmount, note.Currency),
            AccountingFormat.Money(line.TaxAmount, note.Currency),
            AccountingFormat.Money(line.GrossAmount, note.Currency))).ToList());

    private static bool Matches(
        CustomerCreditNote note,
        IReadOnlyList<CustomerCreditNoteLine> lines,
        CustomerCreditNoteCreateRequest body)
    {
        var currency = (body.Currency ?? "").Trim().ToUpperInvariant();
        var reason = (body.Reason ?? "").Trim();

        if (note.CustomerId != body.CustomerId
            || note.LegalEntityId != body.LegalEntityId
            || note.CorrectsInvoiceId != body.CorrectsInvoiceId
            || note.CreditDate != body.CreditDate
            || !string.Equals(note.Currency, currency, StringComparison.Ordinal)
            || !string.Equals(note.Reason, reason, StringComparison.Ordinal))
        {
            return false;
        }

        var requested = body.Lines;

        if (requested is null || requested.Count != lines.Count)
        {
            return false;
        }

        for (var index = 0; index < requested.Count; index++)
        {
            var line = requested[index];

            if (line is null)
            {
                return false;
            }

            var stored = lines[index];

            if (stored.LineNo != index + 1
                || CustomerCreditNotePosting.NormalizeItemId(line.ItemId) != stored.ItemId
                || !SameOptionalText(line.Description, stored.Description)
                || line.Quantity is not { } quantity
                || AccountingFormat.RoundQuantity(quantity) != stored.Quantity
                || !SameOptionalText(line.Uom, stored.Uom)
                || stored.UnitPrice is not { } unitPrice
                || RequestAmount(line.UnitPrice) != unitPrice
                || !SamePayloadCurrency(line.UnitPrice, note.Currency)
                || !string.Equals((line.TaxCode ?? "").Trim().ToUpperInvariant(), stored.TaxCode, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameOptionalText(string? requested, string? stored)
    {
        var normalized = string.IsNullOrWhiteSpace(requested) ? null : requested.Trim();
        return string.Equals(normalized, stored, StringComparison.Ordinal);
    }

    private static bool SamePayloadCurrency(MoneyPayload? payload, string currency)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.Currency))
        {
            return true;
        }

        return string.Equals(
            payload.Currency.Trim().ToUpperInvariant(),
            currency,
            StringComparison.Ordinal);
    }

    private static IResult Conflict(
        HttpContext context,
        string code,
        string detail,
        IReadOnlyDictionary<string, string>? fields)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };

        if (fields is { Count: > 0 })
        {
            extensions["fields"] = fields;
        }

        return Results.Problem(
            title: code,
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            instance: context.Request.Path,
            extensions: extensions);
    }

    private static decimal? RequestAmount(MoneyPayload? payload)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            return null;
        }

        return AccountingFormat.RoundMoney(amount);
    }
}

internal static class CustomerCreditNotePosting
{
    internal static async Task<PreparedCustomerCreditNote> PrepareAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string currency,
        IReadOnlyList<CustomerCreditNoteLineRequest>? requestLines,
        CancellationToken cancellationToken)
    {
        if (requestLines is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A customer credit note requires at least one line.",
                new Dictionary<string, string> { ["lines"] = "At least one line." });
        }

        var taxCodes = await Subledger.TaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            requestLines.Where(x => x is not null).Select(x => x.TaxCode),
            "output",
            cancellationToken);

        var prepared = new List<PreparedCustomerCreditNoteLine>(requestLines.Count);
        var netTotal = 0m;
        var taxTotal = 0m;

        for (var index = 0; index < requestLines.Count; index++)
        {
            var line = requestLines[index] ?? throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A customer credit note line may not be null.",
                new Dictionary<string, string> { [$"lines[{index}]"] = "Required." });

            if (line.Quantity is not { } quantity || quantity <= 0m)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A credit note line requires a quantity greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            quantity = AccountingFormat.RoundQuantity(quantity);

            if (quantity <= 0m)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A credit note line requires a quantity greater than zero.",
                    new Dictionary<string, string> { [$"lines[{index}].quantity"] = "Greater than zero." });
            }

            if (line.UnitPrice is null)
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "A credit note line requires a unit price.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Required." });
            }

            Subledger.EnsureAmountCurrency(line.UnitPrice, currency, $"lines[{index}].unitPrice");

            var unitPrice = AccountingFormat.ParseAmount(line.UnitPrice, $"lines[{index}].unitPrice");
            var code = (line.TaxCode ?? "").Trim().ToUpperInvariant();

            if (code.Length == 0)
            {
                throw new Rejection(
                    "ACCOUNTING_TAX_CODE_NOT_FOUND",
                    "A tax code is required on every credit note line.",
                    new Dictionary<string, string> { [$"lines[{index}].taxCode"] = "Required." });
            }

            var taxCode = taxCodes[code];
            var net = AccountingFormat.RoundMoney(quantity * unitPrice);
            var tax = AccountingFormat.RoundMoney(net * taxCode.Rate);

            if (net <= 0m)
            {
                throw new Rejection(
                    "ACCOUNTING_AMOUNT_SIGN_INVALID",
                    "A credit note line requires a positive net amount.",
                    new Dictionary<string, string> { [$"lines[{index}].unitPrice"] = "Positive net amount." });
            }

            netTotal += net;
            taxTotal += tax;

            prepared.Add(new PreparedCustomerCreditNoteLine(
                NormalizeItemId(line.ItemId),
                Subledger.RequiredText(line.Description, $"lines[{index}].description", 256),
                quantity,
                OptionalText(line.Uom, $"lines[{index}].uom", 16),
                unitPrice,
                taxCode.Code,
                net,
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
                "A customer credit note requires a positive total.");
        }

        return new PreparedCustomerCreditNote(prepared, netTotal, taxTotal, gross);
    }

    internal static List<CustomerCreditNoteLine> Lines(
        Guid creditNoteId,
        Guid tenantId,
        PreparedCustomerCreditNote prepared) =>
        prepared.Lines.Select((line, index) => new CustomerCreditNoteLine
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CreditNoteId = creditNoteId,
            LineNo = index + 1,
            ItemId = line.ItemId,
            Description = line.Description,
            Quantity = line.Quantity,
            Uom = line.Uom,
            UnitPrice = line.UnitPrice,
            TaxCode = line.TaxCode,
            NetAmount = line.NetAmount,
            TaxAmount = line.TaxAmount,
            GrossAmount = line.GrossAmount,
        }).ToList();

    internal static async Task<JournalPosting> PostJournalAsync(
        AccountingDbContext database,
        IDocumentNumbering numbering,
        Guid tenantId,
        Guid legalEntityId,
        Guid creditNoteId,
        string number,
        string invoiceNumber,
        DateOnly creditDate,
        string currency,
        PreparedCustomerCreditNote prepared,
        Guid userId,
        string correlationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var roles = new List<string> { ControlRoles.Ar, ControlRoles.Revenue };

        if (prepared.TaxAmount > 0m)
        {
            roles.Add(ControlRoles.TaxOutput);
        }

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            legalEntityId,
            roles,
            cancellationToken);

        var journalLines = new List<JournalLineInput>(3)
        {
            Subledger.Debit(
                accounts[ControlRoles.Revenue],
                prepared.NetAmount,
                $"{number} revenue reversal {invoiceNumber}"),
        };

        if (prepared.TaxAmount > 0m)
        {
            journalLines.Add(Subledger.Debit(
                accounts[ControlRoles.TaxOutput],
                prepared.TaxAmount,
                $"{number} output tax reversal {invoiceNumber}"));
        }

        journalLines.Add(Subledger.Credit(
            accounts[ControlRoles.Ar],
            prepared.GrossAmount,
            $"{number} {invoiceNumber}"));

        return await JournalWriter.CreateAsync(
            database,
            numbering,
            tenantId,
            legalEntityId,
            creditDate,
            currency,
            $"Customer credit note {number}",
            new JournalSource(
                "Accounting",
                SubledgerDocuments.CustomerCreditNote,
                creditNoteId,
                SubledgerEvents.CustomerCreditNotePosted),
            journalLines,
            $"accounting:customer_credit_note:{creditNoteId}",
            userId,
            correlationId,
            now,
            cancellationToken);
    }

    internal static async Task<Dictionary<Guid, List<CustomerCreditNoteLine>>> LinesAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> creditNoteIds,
        CancellationToken cancellationToken)
    {
        if (creditNoteIds.Count == 0)
        {
            return [];
        }

        var identifiers = creditNoteIds.ToList();
        var lines = await database.CustomerCreditNoteLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && identifiers.Contains(x.CreditNoteId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        return lines
            .GroupBy(x => x.CreditNoteId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }

    internal static Guid? NormalizeItemId(Guid? itemId) =>
        itemId is { } value && value != Guid.Empty ? value : null;

    private static string? OptionalText(string? value, string field, int maxLength)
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
