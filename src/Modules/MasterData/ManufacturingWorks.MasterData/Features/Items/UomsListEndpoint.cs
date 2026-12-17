using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class UomsListEndpoint
{
    internal static async Task<IResult> Handle(
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);
        var limit = httpContext.Request.Limit();

        var query = database.Uoms
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (httpContext.Request.Cursor() is { } cursor)
        {
            query = query.Where(x => x.Id.CompareTo(cursor) > 0);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var items = rows.Select(MasterDataSupport.UomView).ToList();
        var nextCursor = hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null;

        return Results.Ok(new UomPageResponse(items, new PageMetaView(nextCursor, hasMore)));
    }
}
