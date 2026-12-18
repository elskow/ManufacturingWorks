using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static partial class SupplierNotesEndpoints
{
    internal static async Task<IResult> Get(
        Guid supplierNoteId,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var note = await database.SupplierNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == supplierNoteId,
                cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No supplier note matches the identifier.");

        await scopeAuthorizer.Demand(AccountingPermissions.Read, note.LegalEntityId, cancellationToken);

        return Results.Ok(await SupplierNotes.ViewAsync(database, note, cancellationToken));
    }

    internal static async Task<IResult> List(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? supplierId,
        string? kind,
        Guid? correctsInvoiceId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = AccountingRequest.JournalCursorValue(request);

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var query = database.SupplierNotes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entity);

        if (supplierId is { } supplier && supplier != Guid.Empty)
        {
            query = query.Where(x => x.SupplierId == supplier);
        }

        if (!string.IsNullOrWhiteSpace(kind))
        {
            var normalized = kind.Trim().ToLowerInvariant();

            if (normalized is not SupplierNoteKinds.Credit and not SupplierNoteKinds.Debit)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "kind must be credit or debit.",
                    new Dictionary<string, string> { ["kind"] = "credit or debit." });
            }

            query = query.Where(x => x.Kind == normalized);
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

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? AccountingRequest.EncodeJournalCursor(rows[^1].CreatedAt, rows[^1].Id)
                : null,
            hasMore);

        var lines = await SupplierNotes.LinesAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var views = rows
            .Select(note => SupplierNotes.View(note, lines.GetValueOrDefault(note.Id) ?? []))
            .ToList();

        return Results.Ok(new PageView<SupplierNoteView>(views, page));
    }
}
