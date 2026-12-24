using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Control;

public sealed class AuditTrail(PlatformDbContext database, IHttpContextAccessor httpContextAccessor) : IAuditTrail
{
    public Task Append(AuditEntry entry, CancellationToken cancellationToken) =>
        AppendMany([entry], cancellationToken);

    public async Task AppendMany(IReadOnlyList<AuditEntry> entries, CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        var context = httpContextAccessor.HttpContext;
        SessionIdentity? session = context is null || context.User.FindFirst(SessionClaims.UserId) is null
            ? null
            : context.User.Session();
        var now = DateTimeOffset.UtcNow;
        var correlationId = context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");

        foreach (var entry in entries)
        {
            var tenantId = entry.TenantId ?? session?.TenantId
                ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The audit trail requires a tenant context.");
            var actorUserId = entry.ActorUserId ?? session?.UserId;
            var actor = entry.Actor ?? (context?.User.FindFirst(SessionClaims.Actor)?.Value is { Length: > 0 } claimedActor
                ? claimedActor
                : null);

            database.AuditRecords.Add(new AuditRecord
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = entry.LegalEntityId == Guid.Empty ? null : entry.LegalEntityId,
                ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
                Actor = actor,
                ScopeType = session?.IsPlatformOperator == true ? "platform" : "tenant",
                ScopeId = session?.IsPlatformOperator == true ? null : tenantId,
                Action = entry.Action,
                EntityType = entry.EntityType,
                EntityId = entry.EntityId,
                BeforeJson = AuditJson.Serialize(entry.Before),
                AfterJson = AuditJson.Serialize(entry.After),
                CorrelationId = correlationId,
                OccurredAt = now,
            });
        }

        await database.SaveChangesAsync(cancellationToken);
    }
}
