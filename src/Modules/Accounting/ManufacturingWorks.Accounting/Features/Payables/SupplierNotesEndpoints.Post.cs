using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierNotesEndpoints
{
    internal static async Task<IResult> Post(
        Guid supplierNoteId,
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
            && (existingJournal.SourceType is not (SubledgerDocuments.SupplierCreditNote or SubledgerDocuments.SupplierDebitNote)
                || existingJournal.SourceId != supplierNoteId))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key already posted another source document.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }

        if (existingJournal is not null)
        {
            var alreadyPosted = await database.SupplierNotes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierNoteId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier note matches the identifier.");

            if (alreadyPosted.Status != SubledgerStatuses.Draft)
            {
                await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, alreadyPosted.LegalEntityId, cancellationToken);

                return Results.Ok(await SupplierNotes.ViewAsync(database, alreadyPosted, cancellationToken));
            }
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var note = await Subledger.LockSupplierNoteAsync(database, tenantId, supplierNoteId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier note matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.LedgerPost, note.LegalEntityId, cancellationToken);

        if (note.Status != SubledgerStatuses.Draft)
        {
            var replayedJournal = existingJournal ?? await database.JournalEntries
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.IdempotencyKey == idempotencyKey,
                    cancellationToken);

            if (replayedJournal is not null && note.JournalEntryId == replayedJournal.Id)
            {
                await transaction.CommitAsync(cancellationToken);
                return Results.Ok(await SupplierNotes.ViewAsync(database, note, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_ENTRY_IMMUTABLE,
                "The supplier note is already posted.",
                new Dictionary<string, string> { ["status"] = note.Status });
        }

        request.RequireVersion(note.Version);

        var entity = await legalEntities.Get(note.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var fx = await Subledger.ResolveFxAsync(fxRates, tenantId, note.Currency, entity.BaseCurrency, note.NoteDate, cancellationToken);

        var lines = await database.SupplierNoteLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SupplierNoteId == note.Id)
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        if (lines.Count == 0)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_UNBALANCED, "The supplier note carries no lines.");
        }

        var invoice = await Subledger.LockSupplierInvoiceAsync(
            database,
            tenantId,
            note.CorrectsInvoiceId,
            cancellationToken);
        var isCredit = note.Kind == SupplierNoteKinds.Credit;
        var validInvoiceStatus = invoice?.Status is SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid
            || (!isCredit && invoice?.Status == SubledgerStatuses.Paid);

        if (invoice is null
            || invoice.SupplierId != note.SupplierId
            || invoice.LegalEntityId != note.LegalEntityId
            || !string.Equals(invoice.Currency, note.Currency, StringComparison.Ordinal)
            || !validInvoiceStatus)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NOTE_INVOICE_INVALID,
                "The corrected invoice must be posted, partially paid, or for a debit note paid, and match the supplier, legal entity, and currency.",
                new Dictionary<string, string> { ["correctsInvoiceId"] = note.CorrectsInvoiceId.ToString() });
        }

        if (isCredit && note.GrossAmount > invoice.OpenAmount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE,
                "A supplier credit note may not exceed the corrected invoice outstanding amount.",
                new Dictionary<string, string>
                {
                    ["correctsInvoiceId"] = invoice.Id.ToString(),
                    ["outstandingAmount"] = invoice.OpenAmount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                    ["grossAmount"] = note.GrossAmount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                });
        }
        var taxRoutes = await TaxTransactions.ResolveRoutesAsync(
            database,
            tenantId,
            note.LegalEntityId,
            "input",
            lines.Select(line => line.TaxCode),
            cancellationToken);
        var accountRoles = lines
            .Select(line => line.AccountRole.Length > 0 ? line.AccountRole : ControlRoles.Expense)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var roles = new List<string> { ControlRoles.Ap };
        roles.AddRange(accountRoles);

        var accounts = await Subledger.ControlAccountsAsync(
            database,
            tenantId,
            note.LegalEntityId,
            roles,
            cancellationToken);
        var journalLines = new List<JournalLineInput>();
        var partnerDimensions = new Dictionary<string, string>
        {
            [JournalDimensions.PartnerId] = note.SupplierId.ToString(),
        };

        if (isCredit)
        {
            journalLines.Add(new JournalLineInput(
                accounts[ControlRoles.Ap].Id,
                note.GrossAmount,
                0m,
                $"{note.Number} AP reduction {invoice.Number}",
                partnerDimensions));
        }

        foreach (var line in lines)
        {
            var role = line.AccountRole.Length > 0 ? line.AccountRole : ControlRoles.Expense;
            var description = $"{note.Number} {line.Description}";

            if (line.NetAmount > 0m)
            {
                journalLines.Add(isCredit
                    ? Subledger.Credit(accounts[role], line.NetAmount, description)
                    : Subledger.Debit(accounts[role], line.NetAmount, description));
            }

            if (line.TaxAmount > 0m)
            {
                var route = taxRoutes[TaxTransactions.NormalizeCode(line.TaxCode)];
                journalLines.Add(isCredit
                    ? new JournalLineInput(route.AccountId, 0m, line.TaxAmount, $"{note.Number} tax {line.TaxCode}")
                    : new JournalLineInput(route.AccountId, line.TaxAmount, 0m, $"{note.Number} tax {line.TaxCode}"));
            }
        }

        if (!isCredit)
        {
            journalLines.Add(new JournalLineInput(
                accounts[ControlRoles.Ap].Id,
                0m,
                note.GrossAmount,
                $"{note.Number} AP increase {invoice.Number}",
                partnerDimensions));
        }

        var documentType = SupplierNotes.DocumentType(note.Kind);
        var journal = await Subledger.PostAsync(
            database,
            numbering,
            new SubledgerPosting(
                tenantId,
                note.LegalEntityId,
                note.NoteDate,
                note.Currency,
                $"Supplier {note.Kind} note {note.Number}",
                new JournalSource(
                    "Accounting",
                    documentType,
                    note.Id,
                    SupplierNotes.EventType(note.Kind)),
                journalLines,
                idempotencyKey,
                session.UserId,
                correlationId,
                now,
                Fx: fx),
            cancellationToken);

        var sign = isCredit ? -1m : 1m;
        TaxTransactions.AddRange(
            database,
            tenantId,
            note.LegalEntityId,
            journal.Entry.Id,
            note.NoteDate,
            lines.Select(line =>
            {
                var code = TaxTransactions.NormalizeCode(line.TaxCode);
                var route = taxRoutes[code];

                return new TaxTransactionDraft(
                    line.TaxCode ?? "",
                    line.TaxRate,
                    route.TaxCode?.Recoverable ?? false,
                    "input",
                    sign * line.NetAmount,
                    sign * line.TaxAmount,
                    line.Id,
                    line.LineNo,
                    documentType,
                    note.Id,
                    note.Number,
                    route.AccountId,
                    route.TaxCode?.Jurisdiction ?? "",
                    route.TaxCode?.ReportCode ?? "");
            }).ToList(),
            now);

        var nextOpen = isCredit
            ? Math.Max(0m, Amounts.RoundMoney(invoice.OpenAmount - note.GrossAmount))
            : Amounts.RoundMoney(invoice.OpenAmount + note.GrossAmount);
        var nextStatus = isCredit
            ? Subledger.InvoiceStatus(invoice.GrossAmount, nextOpen)
            : nextOpen <= 0m
                ? SubledgerStatuses.Paid
                : nextOpen < invoice.GrossAmount || invoice.Status != SubledgerStatuses.Posted
                    ? SubledgerStatuses.PartiallyPaid
                    : SubledgerStatuses.Posted;
        var updatedInvoice = invoice with
        {
            OpenAmount = nextOpen,
            Status = nextStatus,
            Version = invoice.Version + 1,
        };
        database.Entry(invoice).CurrentValues.SetValues(updatedInvoice);

        var posted = note with
        {
            Status = SubledgerStatuses.Posted,
            JournalEntryId = journal.Entry.Id,
            PostedAt = now,
            PostedByUserId = session.UserId,
            Version = note.Version + 1,
        };
        database.Entry(note).CurrentValues.SetValues(posted);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "SupplierNotePosted",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = note.LegalEntityId,
                    supplierNoteId = note.Id,
                    supplierId = note.SupplierId,
                    correctsInvoiceId = note.CorrectsInvoiceId,
                    kind = note.Kind,
                    documentNumber = note.Number,
                    netAmount = note.NetAmount,
                    taxAmount = note.TaxAmount,
                    grossAmount = note.GrossAmount,
                    currencyCode = note.Currency,
                    journalEntryId = journal.Entry.Id,
                    invoiceOpenAmount = nextOpen,
                    invoiceStatus = nextStatus,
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
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "The supplier note or corrected invoice changed while the request was processed.");
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var current = await database.SupplierNotes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == supplierNoteId,
                    cancellationToken);

            if (current is not null && current.Status != SubledgerStatuses.Draft)
            {
                return Results.Ok(await SupplierNotes.ViewAsync(database, current, cancellationToken));
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The supplier note was posted concurrently under another identity.");
        }

        await Subledger.AuditJournalAsync(auditTrail, journal.Entry, cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "accounting.supplier_note.post",
                "SupplierNote",
                note.Id,
                note.LegalEntityId,
                new { status = SubledgerStatuses.Draft },
                new
                {
                    note.Number,
                    note.Kind,
                    note.SupplierId,
                    note.CorrectsInvoiceId,
                    status = posted.Status,
                    journalEntryId = journal.Entry.Id,
                    invoiceOpenAmount = nextOpen,
                    invoiceStatus = nextStatus,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(posted.Version);
        return Results.Ok(await SupplierNotes.ViewAsync(database, posted, cancellationToken));
    }
}
