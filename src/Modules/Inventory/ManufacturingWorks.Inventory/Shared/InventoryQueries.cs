using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Inventory;

internal interface IIdentifiedDocument
{
    Guid Id { get; }
}

internal static class InventoryQueries
{
    internal static async Task<(List<T> Rows, PageMetaView Page)> PageByIdAsync<T>(
        IQueryable<T> query,
        HttpRequest request,
        CancellationToken cancellationToken)
        where T : class, IIdentifiedDocument
    {
        var limit = request.Limit();
        var cursor = request.Cursor();

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        return (rows, Paging.Meta(rows, hasMore, x => x.Id));
    }
}
