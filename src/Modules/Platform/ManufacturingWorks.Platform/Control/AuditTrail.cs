using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Control;

public sealed class AuditTrail(PlatformDbContext database, IHttpContextAccessor httpContextAccessor) : IAuditTrail
{
    public async Task Append(AuditEntry entry, CancellationToken cancellationToken)
    {
        var context = httpContextAccessor.HttpContext;
        SessionIdentity? session = context is null ? null : context.User.Session();
        var tenantId = entry.TenantId ?? session?.TenantId
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The audit trail requires a tenant context.");
        var actorUserId = entry.ActorUserId ?? session?.UserId;

        var record = new AuditRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = entry.LegalEntityId == Guid.Empty ? null : entry.LegalEntityId,
            ActorUserId = actorUserId == Guid.Empty ? (Guid?)null : actorUserId,
            Actor = entry.Actor,
            ScopeType = session?.IsPlatformOperator == true ? "platform" : "tenant",
            ScopeId = session?.IsPlatformOperator == true ? null : tenantId,
            Action = entry.Action,
            EntityType = entry.EntityType,
            EntityId = entry.EntityId,
            BeforeJson = AuditJson.Serialize(entry.Before),
            AfterJson = AuditJson.Serialize(entry.After),
            CorrelationId = context?.TraceIdentifier ?? Guid.NewGuid().ToString("N"),
            OccurredAt = DateTimeOffset.UtcNow,
        };

        database.AuditRecords.Add(record);
        await database.SaveChangesAsync(cancellationToken);
    }
}
