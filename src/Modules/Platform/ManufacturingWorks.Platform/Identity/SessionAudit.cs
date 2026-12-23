using ManufacturingWorks.Platform.Control;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Identity;

internal static class SessionAudit
{
    internal static AuditRecord Revoked(
        HttpContext http,
        Guid? tenantId,
        Guid actorUserId,
        UserSession session,
        DateTimeOffset revokedAt) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ActorUserId = actorUserId,
            ScopeType = tenantId is null ? "platform" : "tenant",
            ScopeId = tenantId,
            Action = "session.revoked",
            EntityType = "UserSession",
            EntityId = session.Id,
            BeforeJson = AuditJson.Serialize(new { session.UserId, session.TenantId, session.RevokedAt }),
            AfterJson = AuditJson.Serialize(new { session.UserId, session.TenantId, revokedAt }),
            CorrelationId = http.TraceIdentifier,
            OccurredAt = revokedAt,
        };

    internal static AuditRecord Listed(
        HttpContext http,
        Guid tenantId,
        Guid actorUserId,
        Guid targetUserId,
        int returnedCount,
        Guid? after) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ActorUserId = actorUserId,
            ScopeType = "tenant",
            ScopeId = tenantId,
            Action = "user.sessions_viewed",
            EntityType = "AppUser",
            EntityId = targetUserId,
            AfterJson = AuditJson.Serialize(new { userId = targetUserId, returnedCount, after }),
            CorrelationId = http.TraceIdentifier,
            OccurredAt = DateTimeOffset.UtcNow,
        };

    internal static AuditRecord RevokedAll(
        HttpContext http,
        Guid tenantId,
        Guid actorUserId,
        Guid targetUserId,
        IReadOnlyCollection<Guid> sessionIds,
        DateTimeOffset revokedAt) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ActorUserId = actorUserId,
            ScopeType = "tenant",
            ScopeId = tenantId,
            Action = "user.sessions_revoked",
            EntityType = "AppUser",
            EntityId = targetUserId,
            AfterJson = AuditJson.Serialize(new { userId = targetUserId, sessionIds, revokedAt }),
            CorrelationId = http.TraceIdentifier,
            OccurredAt = revokedAt,
        };
}
