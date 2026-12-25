using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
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

        var entity = AccountingRequest.RequireLegalEntityId(legalEntityId);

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
            query = query.Where(x => x.Kind == SupplierNotes.NormalizeKind(kind));
        }

        if (correctsInvoiceId is { } invoice && invoice != Guid.Empty)
        {
            query = query.Where(x => x.CorrectsInvoiceId == invoice);
        }

        var (rows, page) = await SubledgerQueries.PageByCreatedAtAsync(
            query,
            request,
            cancellationToken);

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
