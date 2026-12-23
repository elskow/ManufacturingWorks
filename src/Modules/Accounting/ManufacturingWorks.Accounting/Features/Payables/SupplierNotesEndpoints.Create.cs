using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierNotesEndpoints
{
    internal static async Task<IResult> Create(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory partners,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext httpContext,
        SupplierNoteCreateRequest body,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var idempotencyKey = request.IdempotencyKey();
        var requestFingerprint = Subledger.RequestFingerprint(body);
        var now = DateTimeOffset.UtcNow;

        var idempotent = await Subledger.FindIdempotencyAsync(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierNoteCreate,
            requestFingerprint,
            cancellationToken);

        if (idempotent is not null)
        {
            var existing = await database.SupplierNotes
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x => x.TenantId == tenantId && x.Id == idempotent.DocumentId,
                    cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier note matches the idempotency key.");

            await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

            return Results.Ok(await SupplierNotes.ViewAsync(database, existing, cancellationToken));
        }

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");
        await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, body.LegalEntityId, cancellationToken);
        Format.EnsureIdentifier(body.SupplierId, "supplierId");

        if (body.CorrectsInvoiceId is not { } invoiceId || invoiceId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NOTE_SOURCE_REQUIRED,
                "A supplier note requires the corrected invoice.",
                new Dictionary<string, string> { ["correctsInvoiceId"] = "Required." });
        }

        Subledger.EnsureDate(body.NoteDate, "noteDate");
        var kind = SupplierNotes.NormalizeKind(body.Kind);

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var currency = AccountingFormat.Currency(body.Currency, "currency");

        var partner = await partners.Get(tenantId, body.SupplierId, cancellationToken);

        if (!partner.IsSupplier)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner is not a supplier.");
        }

        var correctedInvoice = await database.SupplierInvoices
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == invoiceId,
                cancellationToken);

        var validInvoiceStatus = correctedInvoice?.Status is SubledgerStatuses.Posted or SubledgerStatuses.PartiallyPaid
            || (kind == SupplierNoteKinds.Debit && correctedInvoice?.Status == SubledgerStatuses.Paid);

        if (correctedInvoice is null
            || correctedInvoice.SupplierId != body.SupplierId
            || correctedInvoice.LegalEntityId != body.LegalEntityId
            || !string.Equals(correctedInvoice.Currency, currency, StringComparison.Ordinal)
            || !validInvoiceStatus)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_NOTE_INVOICE_INVALID,
                "The corrected invoice must be posted, partially paid, or for a debit note paid, and match the supplier, legal entity, and currency.",
                new Dictionary<string, string> { ["correctsInvoiceId"] = invoiceId.ToString() });
        }

        var reason = Subledger.RequiredText(body.Reason, "reason", 512);
        var prepared = await SupplierNotes.PrepareLinesAsync(
            database,
            tenantId,
            body.LegalEntityId,
            currency,
            body.Lines,
            cancellationToken);

        if (kind == SupplierNoteKinds.Credit && prepared.GrossAmount > correctedInvoice.OpenAmount)
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CREDIT_NOTE_EXCEEDS_INVOICE,
                "A supplier credit note may not exceed the corrected invoice outstanding amount.",
                new Dictionary<string, string>
                {
                    ["correctsInvoiceId"] = invoiceId.ToString(),
                    ["outstandingAmount"] = correctedInvoice.OpenAmount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                    ["grossAmount"] = prepared.GrossAmount.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture),
                });
        }

        var noteId = Guid.NewGuid();
        var number = await Subledger.NumberAsync(
            database,
            numbering,
            SupplierNotes.DocumentType(kind),
            body.LegalEntityId,
            cancellationToken);

        var note = new SupplierNote
        {
            Id = noteId,
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            SupplierId = body.SupplierId,
            Number = number,
            Kind = kind,
            CorrectsInvoiceId = invoiceId,
            NoteDate = body.NoteDate,
            Currency = currency,
            Reason = reason,
            Status = SubledgerStatuses.Draft,
            NetAmount = prepared.NetAmount,
            TaxAmount = prepared.TaxAmount,
            GrossAmount = prepared.GrossAmount,
            CreatedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        var lines = SupplierNotes.Lines(noteId, tenantId, prepared);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        database.SupplierNotes.Add(note);
        database.SupplierNoteLines.AddRange(lines);
        Subledger.AddIdempotencyKey(
            database,
            tenantId,
            idempotencyKey,
            SubledgerOperations.SupplierNoteCreate,
            requestFingerprint,
            noteId,
            now);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);

            var replayed = await Subledger.FindIdempotencyAsync(
                database,
                tenantId,
                idempotencyKey,
                SubledgerOperations.SupplierNoteCreate,
                requestFingerprint,
                cancellationToken);

            if (replayed is not null)
            {
                var existing = await database.SupplierNotes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        x => x.TenantId == tenantId && x.Id == replayed.DocumentId,
                        cancellationToken);

                if (existing is not null)
                {
                    await scopeAuthorizer.Demand(AccountingPermissions.SubledgerManage, existing.LegalEntityId, cancellationToken);

                    return Results.Ok(await SupplierNotes.ViewAsync(database, existing, cancellationToken));
                }
            }

            throw new Rejection(
                RejectionCodes.ACCOUNTING_POSTING_CONFLICT,
                "The supplier note was created concurrently under another identity.");
        }

        await auditTrail.Append(
            new AuditEntry(
                "accounting.supplier_note.create",
                "SupplierNote",
                note.Id,
                note.LegalEntityId,
                null,
                new
                {
                    note.Number,
                    note.SupplierId,
                    note.CorrectsInvoiceId,
                    note.Kind,
                    note.Currency,
                    note.NetAmount,
                    note.TaxAmount,
                    note.GrossAmount,
                    note.Status,
                }),
            cancellationToken);

        httpContext.SetVersionHeader(note.Version);
        return Results.Created(
            $"/api/v1/supplier-notes/{note.Id}",
            SupplierNotes.View(note, lines));
    }
}
