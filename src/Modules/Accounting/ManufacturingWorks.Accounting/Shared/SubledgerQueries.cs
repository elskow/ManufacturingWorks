using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Accounting;

internal interface ITimestampedDocument
{
    Guid Id { get; }
    DateTimeOffset CreatedAt { get; }
}

internal static class SubledgerQueries
{
    internal static async Task<(List<T> Rows, PageMetaView Page)> PageByCreatedAtAsync<T>(
        IQueryable<T> query,
        HttpRequest request,
        CancellationToken cancellationToken)
        where T : class, ITimestampedDocument
    {
        var limit = request.Limit();
        var cursor = AccountingRequest.JournalCursorValue(request);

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

        var page = AccountingRequest.JournalPageMeta(
            rows,
            hasMore,
            x => x.CreatedAt,
            x => x.Id);

        return (rows, page);
    }
}
