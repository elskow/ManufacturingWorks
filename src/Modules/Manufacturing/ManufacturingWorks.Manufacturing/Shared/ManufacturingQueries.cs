using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Manufacturing;

internal interface IManufacturingDocument
{
    Guid Id { get; }
}

internal static class ManufacturingQueries
{
    internal static async Task<(List<T> Rows, PageMetaView Page)> PageByIdAsync<T>(
        IQueryable<T> query,
        HttpRequest request,
        CancellationToken cancellationToken)
        where T : class, IManufacturingDocument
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
