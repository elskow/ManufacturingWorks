using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

internal static class AuditRecords
{
    internal static async Task<IQueryable<AuditRecord>> ScopedAsync(
        PlatformDbContext database,
        AuditRecordQuery query,
        SessionIdentity session,
        CancellationToken cancellationToken)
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

            var assignments = await database.RoleAssignments
                .AsNoTracking()
                .Where(x => x.MembershipId == session.RequiredMembershipId && x.EffectiveFrom <= DateTimeOffset.UtcNow)
                .Select(x => new { x.ScopeType, x.ScopeId })
                .ToListAsync(cancellationToken);

            var tenantScoped = assignments.Any(x =>
                x.ScopeType == "tenant" && (x.ScopeId == null || x.ScopeId == tenantId));
            var organizationIds = assignments
                .Where(x => x.ScopeType == "organization" && x.ScopeId != null)
                .Select(x => x.ScopeId!.Value)
                .Distinct()
                .ToArray();
            var entityIds = assignments
                .Where(x => x.ScopeType == "legal_entity" && x.ScopeId != null)
                .Select(x => x.ScopeId!.Value)
                .Distinct()
                .ToHashSet();

            if (organizationIds.Length > 0)
            {
                var covered = await database.LegalEntities
                    .AsNoTracking()
                    .Where(x => organizationIds.Contains(x.OrganizationId))
                    .Select(x => x.Id)
                    .ToListAsync(cancellationToken);

                foreach (var id in covered)
                {
                    entityIds.Add(id);
                }
            }

            var facilityIds = assignments
                .Where(x => x.ScopeType == "facility" && x.ScopeId != null)
                .Select(x => x.ScopeId!.Value)
                .Distinct()
                .ToHashSet();

            if (entityIds.Count > 0)
            {
                var coveredFacilities = await database.Facilities
                    .AsNoTracking()
                    .Where(x => entityIds.Contains(x.LegalEntityId))
                    .Select(x => x.Id)
                    .ToListAsync(cancellationToken);

                foreach (var id in coveredFacilities)
                {
                    facilityIds.Add(id);
                }
            }

            var warehouseIds = assignments
                .Where(x => x.ScopeType == "warehouse" && x.ScopeId != null)
                .Select(x => x.ScopeId!.Value)
                .Distinct()
                .ToHashSet();

            if (facilityIds.Count > 0 || entityIds.Count > 0)
            {
                var coveredWarehouses = await database.Warehouses
                    .AsNoTracking()
                    .Where(x => (x.FacilityId != null && facilityIds.Contains(x.FacilityId.Value)) || entityIds.Contains(x.LegalEntityId))
                    .Select(x => x.Id)
                    .ToListAsync(cancellationToken);

                foreach (var id in coveredWarehouses)
                {
                    warehouseIds.Add(id);
                }
            }

            var orgList = organizationIds;
            var entityList = entityIds.ToArray();
            var facilityList = facilityIds.ToArray();
            var warehouseList = warehouseIds.ToArray();

            records = records.Where(x =>
                tenantScoped
                || (x.ScopeType == "organization" && x.ScopeId != null && orgList.Contains(x.ScopeId.Value))
                || (x.ScopeType == "legal_entity" && x.ScopeId != null && entityList.Contains(x.ScopeId.Value))
                || (x.LegalEntityId != null && entityList.Contains(x.LegalEntityId.Value))
                || (x.ScopeType == "facility" && x.ScopeId != null && facilityList.Contains(x.ScopeId.Value))
                || (x.ScopeType == "warehouse" && x.ScopeId != null && warehouseList.Contains(x.ScopeId.Value)));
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
