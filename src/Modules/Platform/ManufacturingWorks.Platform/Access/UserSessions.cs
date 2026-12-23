using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Access;

internal static class UserSessions
{
    internal static class List
    {
        public static async Task<IResult> Handle(
            Guid userId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            HttpRequest request,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(AccessSupport.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, AccessSupport.UserManage, tenantId, cancellationToken);
            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var limit = request.Limit();
            var cursor = request.Cursor();
            var query = database.Sessions
                .AsNoTracking()
                .Where(x => x.UserId == userId);

            if (cursor is { } after)
            {
                query = query.Where(x => x.Id > after);
            }

            var (items, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id), limit, cancellationToken);

            await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
            {
                database.AuditRecords.Add(SessionAudit.Listed(http, tenantId, session.UserId, userId, items.Count, cursor));
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            var views = items.Select(Sessions.ViewOf).ToList();
            var page = new PageMetaView(hasMore ? CursorCodec.Encode(items[^1].Id) : null, hasMore);

            return Results.Ok(new PageView<SessionView>(views, page));
        }
    }

    internal static class Revoke
    {
        public static async Task<IResult> Handle(
            Guid userId,
            Guid sessionId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(AccessSupport.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, AccessSupport.UserManage, tenantId, cancellationToken);
            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var target = await database.Sessions
                .FirstOrDefaultAsync(x => x.Id == sessionId && x.UserId == userId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No session matches the identifier.");

            if (target.RevokedAt is null)
            {
                var now = DateTimeOffset.UtcNow;
                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

                database.Entry(target).CurrentValues.SetValues(target with { RevokedAt = now });
                database.AuditRecords.Add(SessionAudit.Revoked(http, tenantId, session.UserId, target, now));
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }

            return Results.NoContent();
        }
    }

    internal static class RevokeAll
    {
        public static async Task<IResult> Handle(
            Guid userId,
            PlatformDbContext database,
            IScopeAuthorizer authorizer,
            ClaimsPrincipal principal,
            HttpContext http,
            CancellationToken cancellationToken)
        {
            var session = principal.Session();
            session.Demand(AccessSupport.UserManage);
            var tenantId = session.RequiredTenantId;
            await AccessSupport.DemandTenantScopeAsync(authorizer, AccessSupport.UserManage, tenantId, cancellationToken);
            await AccessSupport.RequireMembership(database, tenantId, userId, cancellationToken);

            var now = DateTimeOffset.UtcNow;

            await using (var transaction = await database.Database.BeginTransactionAsync(cancellationToken))
            {
                var revokedSessionIds = await AccessSupport.RevokeUserSessions(database, userId, now, cancellationToken);

                if (revokedSessionIds.Count > 0)
                {
                    database.AuditRecords.Add(SessionAudit.RevokedAll(http, tenantId, session.UserId, userId, revokedSessionIds, now));
                    await database.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
            }

            return Results.NoContent();
        }
    }
}
