using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

internal static class AuditRecords
{
    internal static IQueryable<AuditRecord> Scoped(
        PlatformDbContext database,
        AuditRecordQuery query,
        SessionIdentity session)
    {
        var records = database.AuditRecords.AsNoTracking();

        if (session.IsPlatformOperator)
        {
            var tenantId = query.TenantId
                ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A platform audit query names its tenant.");
            records = records.Where(x => x.TenantId == tenantId);
        }
        else
        {
            var tenantId = session.RequiredTenantId;
            records = records.Where(x => x.TenantId == tenantId);
        }

        if (query.ActorUserId is { } actorUserId)
        {
            records = records.Where(x => x.ActorUserId == actorUserId);
        }

        if (!string.IsNullOrWhiteSpace(query.EntityType))
        {
            var entityType = query.EntityType.Trim();
            records = records.Where(x => x.EntityType == entityType);
        }

        if (query.EntityId is { } entityId)
        {
            records = records.Where(x => x.EntityId == entityId);
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            var correlationId = query.CorrelationId.Trim();
            records = records.Where(x => x.CorrelationId == correlationId);
        }

        if (query.From is { } rangeStart)
        {
            records = records.Where(x => x.OccurredAt >= rangeStart);
        }

        if (query.To is { } rangeEnd)
        {
            records = records.Where(x => x.OccurredAt <= rangeEnd);
        }

        return records;
    }
}
