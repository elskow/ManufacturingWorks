using System.Security.Claims;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Identity;

public static class Sessions
{
    internal static class List
    {
        public static async Task<IResult> Handle(
            PlatformDbContext database,
            ClaimsPrincipal principal,
            HttpRequest request,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            var limit = request.Limit();
            var cursor = request.Cursor();
            var query = database.Sessions
                .AsNoTracking()
                .Where(x => x.UserId == session.UserId);

            if (cursor is { } after)
            {
                query = query.Where(x => x.Id > after);
            }

            var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);
            var views = items.Select(ViewOf).ToList();
            var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

            return Results.Ok(new PageView<SessionView>(views, page));
        }
    }

    internal static class Revoke
    {
        public static async Task<IResult> Handle(
            Guid sessionId,
            PlatformDbContext database,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            var target = await database.Sessions
                .FirstOrDefaultAsync(x => x.Id == sessionId && x.UserId == session.UserId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No session matches the identifier.");

            if (target.RevokedAt is null)
            {
                var now = DateTimeOffset.UtcNow;
                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                database.Entry(target).CurrentValues.SetValues(target with { RevokedAt = now });
                database.AuditRecords.Add(SessionAudit.Revoked(http, target.TenantId, session.UserId, target, now));
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return Results.NoContent();
        }
    }

    internal static SessionView ViewOf(UserSession session) =>
        new(
            session.Id,
            session.UserId,
            session.TenantId,
            session.Scope,
            session.IssuedAt,
            session.LastActivityAt,
            session.AccessExpiresAt,
            session.RefreshExpiresAt,
            session.RevokedAt);
}
