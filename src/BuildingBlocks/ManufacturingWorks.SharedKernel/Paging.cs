using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.SharedKernel;

public static class Paging
{
    public static async Task<(List<T> Items, bool HasMore)> PageAsync<T>(
        IQueryable<T> query,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = await query.Take(limit + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(limit);
        }

        return (rows, hasMore);
    }

    public static PageMetaView Meta<T>(IReadOnlyList<T> rows, bool hasMore, Func<T, Guid> idSelector) =>
        new(hasMore && rows.Count > 0 ? CursorCodec.Encode(idSelector(rows[^1])) : null, hasMore);
}
