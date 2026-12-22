using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal sealed record LotView(
    Guid Id,
    Guid ItemId,
    string Code,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

internal sealed record SerialNumberView(
    Guid Id,
    Guid ItemId,
    string Code,
    Guid? LotId,
    DateTimeOffset CreatedAt);

internal static class LotsEndpoint
{
    internal static async Task<IResult> List(
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? itemId,
        string? code,
        bool? expired,
        DateTimeOffset? expiresBefore,
        DateTimeOffset? expiresAfter,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var now = DateTimeOffset.UtcNow;

        var query = database.Lots
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            var prefix = code.Trim();
            query = query.Where(x => x.Code.StartsWith(prefix));
        }

        if (expired is { } expiredFilter)
        {
            query = expiredFilter
                ? query.Where(x => x.ExpiresAt != null && x.ExpiresAt < now)
                : query.Where(x => x.ExpiresAt == null || x.ExpiresAt >= now);
        }

        if (expiresBefore is { } before)
        {
            var cutoff = before.ToUniversalTime();
            query = query.Where(x => x.ExpiresAt != null && x.ExpiresAt < cutoff);
        }

        if (expiresAfter is { } afterExpiry)
        {
            var threshold = afterExpiry.ToUniversalTime();
            query = query.Where(x => x.ExpiresAt != null && x.ExpiresAt > threshold);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<LotView>(
            rows.Select(row => new LotView(row.Id, row.ItemId, row.Code, row.ExpiresAt, row.CreatedAt)).ToList(),
            page));
    }

    internal static async Task<IResult> ListSerials(
        InventoryDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? itemId,
        string? code,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.SerialNumbers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (!string.IsNullOrWhiteSpace(code))
        {
            var prefix = code.Trim();
            query = query.Where(x => x.Code.StartsWith(prefix));
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<SerialNumberView>(
            rows.Select(row => new SerialNumberView(row.Id, row.ItemId, row.Code, row.LotId, row.CreatedAt)).ToList(),
            page));
    }
}
