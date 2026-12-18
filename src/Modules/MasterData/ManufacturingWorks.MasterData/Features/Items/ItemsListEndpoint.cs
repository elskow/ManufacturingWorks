using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class ItemsListEndpoint
{
    internal static async Task<IResult> Handle(
        Guid? legalEntityId,
        bool? sellable,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = httpContext.Request.Limit();
        var sellableOnly = sellable == true;

        if (sellableOnly && legalEntityId is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "Sellable items require a legal entity.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required when sellable is set." });
        }

        var query = database.Items
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entityId)
        {
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                entityId,
                MasterDataPermissions.ItemRead,
                cancellationToken);
            query = query.Where(item => database.ItemCompanySettings.Any(settings =>
                settings.TenantId == tenantId
                && settings.ItemId == item.Id
                && settings.LegalEntityId == entityId
                && (!sellableOnly || settings.Sellable)));
        }

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows.Select(MasterDataSupport.View).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new ItemPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}
