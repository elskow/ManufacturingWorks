using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class UomConversionsListEndpoint
{
    internal static async Task<IResult> Handle(
        string uomCode,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = httpContext.Request.Limit();
        var baseUom = MasterDataSupport.Code(uomCode, "uomCode");

        await UomConversionWrite.RequireBaseUom(database, tenantId, baseUom, cancellationToken);

        var query =
            from conversion in database.ItemUomConversions.AsNoTracking()
            join item in database.Items.AsNoTracking() on conversion.ItemId equals item.Id
            where conversion.TenantId == tenantId
                  && item.TenantId == tenantId
                  && item.BaseUomCode == baseUom
            select conversion;

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows
            .Select(x => MasterDataSupport.ConversionView(x, baseUom))
            .ToList();

        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new UomConversionPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}
