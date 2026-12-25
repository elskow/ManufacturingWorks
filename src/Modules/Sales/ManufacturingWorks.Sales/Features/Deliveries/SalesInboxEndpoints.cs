using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Sales;

public sealed record SalesInboxFailureView(
    Guid Id,
    string Module,
    Guid EventId,
    string Type,
    DateTimeOffset OccurredAt,
    DateTimeOffset ProcessedAt,
    string FailureCode);

internal static class SalesInboxEndpoints
{
    internal static async Task<IResult> ListFailures(
        SalesDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.DeliveryManage);

        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var query = database.SalesInboxMessages
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.FailureCode != null);

        if (cursor is { } after) query = query.Where(x => x.Id > after);

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var views = rows
            .Select(x => new SalesInboxFailureView(
                x.Id,
                x.Module,
                x.EventId,
                x.Type,
                x.OccurredAt,
                x.ProcessedAt,
                x.FailureCode!))
            .ToList();

        return Results.Ok(new PageView<SalesInboxFailureView>(
            views,
            Paging.Meta(rows, hasMore, x => x.Id)));
    }

    internal static async Task<IResult> RetryFailure(
        Guid eventId,
        SalesDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(SalesPermissions.DeliveryManage);

        var tenantId = session.RequiredTenantId;
        var message = await database.SalesInboxMessages
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.EventId == eventId && x.FailureCode != null,
                cancellationToken);

        if (message is null)
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No failed inbox message matches the event identifier.");

        database.SalesInboxMessages.Remove(message);
        await database.SaveChangesAsync(cancellationToken);

        return Results.NoContent();
    }
}
