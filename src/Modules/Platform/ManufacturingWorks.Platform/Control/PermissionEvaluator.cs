using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed class PermissionEvaluator(PlatformDbContext database, IHttpContextAccessor httpContextAccessor)
    : IPermissionEvaluator, IScopeAuthorizer
{
    public async Task<PermissionDecision> Evaluate(PermissionRequest request, CancellationToken cancellationToken)
    {
        EnsureCatalog(request.Permission);

        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A permission check requires an active request.");

        var session = context.User.Session();
        var target = await ResolveScope(request.ScopeType, request.ScopeId, cancellationToken);

        if (target is null)
        {
            return new PermissionDecision(false, ReasonCode: "PLATFORM_RESOURCE_NOT_FOUND");
        }

        if (session.IsServiceAccount && session.TenantId != target.TenantId)
        {
            return new PermissionDecision(false, ReasonCode: "PLATFORM_RESOURCE_NOT_FOUND");
        }

        if (session.TenantId is { } sessionTenant && sessionTenant != target.TenantId)
        {
            return new PermissionDecision(false, ReasonCode: "PLATFORM_RESOURCE_NOT_FOUND");
        }

        if (session.IsServiceAccount)
        {
            return DecideServiceAccount(request, target, session);
        }

        var assignments = await LoadAssignments(session, cancellationToken);
        var decided = Decide(request.Permission, assignments, target, session.TenantId);

        return decided;
    }

    public async Task<PermissionDecision> EvaluateForUser(
        PermissionRequest request,
        Guid userId,
        Guid membershipId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        EnsureCatalog(request.Permission);

        var target = await ResolveScope(request.ScopeType, request.ScopeId, cancellationToken);

        if (target is null || target.TenantId != tenantId)
        {
            return new PermissionDecision(false, ReasonCode: "PLATFORM_RESOURCE_NOT_FOUND");
        }

        var now = DateTimeOffset.UtcNow;
        var assignments = await database.RoleAssignments
            .AsNoTracking()
            .Where(x => x.MembershipId == membershipId && x.UserId == userId && x.EffectiveFrom <= now)
            .ToListAsync(cancellationToken);
        var decided = Decide(request.Permission, assignments, target, tenantId);

        return decided;
    }

    public async Task<PermissionDecision> EvaluateCovering(
        string permission,
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken)
    {
        EnsureCatalog(permission);
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A permission check requires an active request.");
        var session = context.User.Session();
        var ids = legalEntityIds.Distinct().ToArray();

        if (ids.Length == 0)
        {
            return new PermissionDecision(false, ReasonCode: "PLATFORM_SETTING_VALUE_INVALID");
        }

        var chains = new List<ScopeResolution>(ids.Length);

        foreach (var id in ids)
        {
            var resolved = await ResolveScope(ScopeType.LegalEntity, id, cancellationToken);

            if (resolved is null
                || (session.TenantId is { } tenantId && tenantId != resolved.TenantId)
                || (session.IsServiceAccount && session.TenantId is null))
            {
                return new PermissionDecision(false, ReasonCode: "PLATFORM_RESOURCE_NOT_FOUND");
            }

            chains.Add(resolved);
        }

        if (session.IsServiceAccount)
        {
            if (!session.Permissions.Contains(permission, StringComparer.Ordinal))
            {
                return new PermissionDecision(false, ScopeType.Tenant, session.TenantId, "PLATFORM_ACCESS_DENIED");
            }

            if (session.AllowedLegalEntityIds is { } restricted && !ids.All(id => restricted.Contains(id)))
            {
                return new PermissionDecision(false, ScopeType.Tenant, session.TenantId, "PLATFORM_ACCESS_DENIED");
            }

            return new PermissionDecision(true, ScopeType.Tenant, session.TenantId);
        }

        var assignments = await LoadAssignments(session, cancellationToken);

        foreach (var assignment in assignments)
        {
            var scopeType = ToScopeType(assignment.ScopeType);

            if (scopeType is null || !RoleCatalog.Grants(assignment.RoleCode, permission))
            {
                continue;
            }

            var scopeId = scopeType == ScopeType.Tenant && assignment.ScopeId is null
                ? session.TenantId
                : assignment.ScopeId;

            if (scopeId is null || !chains.All(chain => chain.LevelOf(scopeType.Value, scopeId) >= 0))
            {
                continue;
            }

            return new PermissionDecision(true, scopeType, scopeId);
        }

        return new PermissionDecision(false, ReasonCode: "PLATFORM_ACCESS_DENIED");
    }

    public async Task Demand(string permission, Guid legalEntityId, CancellationToken cancellationToken) =>
        await DemandScope(permission, ScopeType.LegalEntity, legalEntityId, cancellationToken);

    public async Task DemandFacility(string permission, Guid facilityId, CancellationToken cancellationToken) =>
        await DemandScope(permission, ScopeType.Facility, facilityId, cancellationToken);

    public async Task DemandWarehouse(string permission, Guid warehouseId, CancellationToken cancellationToken) =>
        await DemandScope(permission, ScopeType.Warehouse, warehouseId, cancellationToken);

    public async Task<bool> Allows(string permission, Guid legalEntityId, CancellationToken cancellationToken)
    {
        EnsureCatalog(permission);
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A permission check requires an active request.");
        var session = context.User.Session();

        if (session.IsServiceAccount)
        {
            var serviceDecision = await Evaluate(
                new PermissionRequest(permission, ScopeType.LegalEntity, legalEntityId),
                cancellationToken);

            return serviceDecision.Permitted;
        }

        var assignments = await LoadAssignments(session, cancellationToken);

        if (!assignments.Any(assignment => RoleCatalog.Grants(assignment.RoleCode, permission)))
        {
            return false;
        }

        var decision = await Evaluate(
            new PermissionRequest(permission, ScopeType.LegalEntity, legalEntityId),
            cancellationToken);

        return decision.Permitted;
    }

    public async Task<IReadOnlyList<Guid>> AllowedLegalEntityIds(
        string permission,
        IReadOnlyCollection<Guid> candidateIds,
        CancellationToken cancellationToken)
    {
        EnsureCatalog(permission);
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A permission check requires an active request.");
        var session = context.User.Session();
        var ids = candidateIds.Distinct().ToArray();

        if (ids.Length == 0)
        {
            return [];
        }

        if (session.IsServiceAccount)
        {
            if (!session.Permissions.Contains(permission, StringComparer.Ordinal) || session.TenantId is not { } tenantId)
            {
                return [];
            }

            var serviceEntities = await database.LegalEntities
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);

            return session.AllowedLegalEntityIds is { } restricted
                ? serviceEntities.Where(restricted.Contains).ToList()
                : serviceEntities;
        }

        var assignments = await LoadAssignments(session, cancellationToken);
        var granted = assignments
            .Where(assignment => RoleCatalog.Grants(assignment.RoleCode, permission))
            .ToList();

        if (granted.Count == 0)
        {
            return [];
        }

        var entities = await database.LegalEntities
            .AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.TenantId, x.OrganizationId })
            .ToListAsync(cancellationToken);
        var allowed = new List<Guid>();

        foreach (var entity in entities)
        {
            if (session.TenantId is { } sessionTenant && sessionTenant != entity.TenantId)
            {
                continue;
            }

            if (granted.Any(assignment => AssignmentCoversEntity(
                assignment.ScopeType,
                assignment.ScopeId,
                entity.TenantId,
                entity.OrganizationId,
                entity.Id,
                session.TenantId)))
            {
                allowed.Add(entity.Id);
            }
        }

        return allowed;
    }

    private static bool AssignmentCoversEntity(
        string scopeType,
        Guid? scopeId,
        Guid entityTenantId,
        Guid organizationId,
        Guid legalEntityId,
        Guid? sessionTenantId) =>
        ToScopeType(scopeType) switch
        {
            ScopeType.Tenant => (scopeId ?? sessionTenantId) == entityTenantId,
            ScopeType.Organization => scopeId == organizationId,
            ScopeType.LegalEntity => scopeId == legalEntityId,
            _ => false,
        };

    public async Task DemandScope(
        string permission,
        ScopeType scopeType,
        Guid scopeId,
        CancellationToken cancellationToken)
    {
        EnsureCatalog(permission);
        var context = httpContextAccessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A permission check requires an active request.");
        var session = context.User.Session();

        if (session.IsServiceAccount)
        {
            if (!session.Permissions.Contains(permission, StringComparer.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_PERMISSION_DENIED,
                    $"The session does not hold {permission}.");
            }

            var serviceDecision = await Evaluate(new PermissionRequest(permission, scopeType, scopeId), cancellationToken);

            if (serviceDecision.Permitted)
            {
                return;
            }

            if (serviceDecision.ReasonCode == "PLATFORM_RESOURCE_NOT_FOUND")
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No scoped target matches the identifier.");
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                $"The service account does not cover {scopeType.ToString().ToLowerInvariant()} {scopeId}.");
        }

        var assignments = await LoadAssignments(session, cancellationToken);

        if (!assignments.Any(assignment => RoleCatalog.Grants(assignment.RoleCode, permission)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PERMISSION_DENIED,
                $"The session does not hold {permission}.");
        }

        var decision = await Evaluate(new PermissionRequest(permission, scopeType, scopeId), cancellationToken);

        if (decision.Permitted)
        {
            return;
        }

        if (decision.ReasonCode == "PLATFORM_RESOURCE_NOT_FOUND")
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No scoped target matches the identifier.");
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
            $"The assignment does not cover {scopeType.ToString().ToLowerInvariant()} {scopeId}.");
    }

    private static PermissionDecision DecideServiceAccount(
        PermissionRequest request,
        ScopeResolution target,
        SessionIdentity session)
    {
        if (!session.Permissions.Contains(request.Permission, StringComparer.Ordinal))
        {
            return new PermissionDecision(false, ScopeType.Tenant, session.TenantId, "PLATFORM_ACCESS_DENIED");
        }

        if (session.AllowedLegalEntityIds is null)
        {
            return new PermissionDecision(true, ScopeType.Tenant, session.TenantId);
        }

        if (request.ScopeType == ScopeType.Tenant)
        {
            return new PermissionDecision(true, ScopeType.Tenant, session.TenantId);
        }

        var legalEntityId = target.LegalEntityId;

        if (legalEntityId is null || !session.AllowedLegalEntityIds.Contains(legalEntityId.Value))
        {
            return new PermissionDecision(false, ScopeType.Tenant, session.TenantId, "PLATFORM_ACCESS_DENIED");
        }

        return new PermissionDecision(true, ScopeType.Tenant, session.TenantId);
    }

    private static void EnsureCatalog(string permission)
    {
        if (!RoleCatalog.AllPermissions.Contains(permission))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PERMISSION_UNKNOWN,
                $"The permission {permission} is not in the release catalog.");
        }
    }

    private async Task<List<RoleAssignment>> LoadAssignments(SessionIdentity session, CancellationToken cancellationToken)
    {
        var query = database.RoleAssignments.AsNoTracking();

        query = query.Where(x => x.EffectiveFrom <= DateTimeOffset.UtcNow);

        query = session.IsPlatformOperator
            ? query.Where(x => x.MembershipId == null && x.ScopeType == "platform" && x.UserId == session.UserId)
            : query.Where(x => x.MembershipId == session.RequiredMembershipId);

        return await query.ToListAsync(cancellationToken);
    }

    private static PermissionDecision Decide(
        string permission,
        List<RoleAssignment> assignments,
        ScopeResolution target,
        Guid? sessionTenantId)
    {
        RoleAssignment? granted = null;
        var grantedLevel = -1;
        RoleAssignment? nearest = null;
        var nearestLevel = -1;

        foreach (var assignment in assignments)
        {
            var scopeType = ToScopeType(assignment.ScopeType);

            if (scopeType is null)
            {
                continue;
            }

            var scopeId = scopeType == ScopeType.Tenant && assignment.ScopeId is null
                ? sessionTenantId
                : assignment.ScopeId;

            var level = target.LevelOf(scopeType.Value, scopeId);

            if (level < 0)
            {
                continue;
            }

            if (RoleCatalog.PermissionsFor(assignment.RoleCode).Contains(permission, StringComparer.Ordinal))
            {
                if (level > grantedLevel)
                {
                    granted = assignment;
                    grantedLevel = level;
                }

                continue;
            }

            if (level > nearestLevel)
            {
                nearest = assignment;
                nearestLevel = level;
            }
        }

        if (granted is not null)
        {
            var grantedType = ToScopeType(granted.ScopeType);
            var grantedId = grantedType == ScopeType.Tenant && granted.ScopeId is null
                ? sessionTenantId
                : granted.ScopeId;

            return new PermissionDecision(true, grantedType, grantedId);
        }

        if (nearest is null)
        {
            return new PermissionDecision(false, ReasonCode: "PLATFORM_ACCESS_DENIED");
        }

        var decidingType = ToScopeType(nearest.ScopeType);
        var decidingId = decidingType == ScopeType.Tenant && nearest.ScopeId is null
            ? sessionTenantId
            : nearest.ScopeId;

        return new PermissionDecision(false, decidingType, decidingId, "PLATFORM_ACCESS_DENIED");
    }

    private async Task<ScopeResolution?> ResolveScope(ScopeType scopeType, Guid scopeId, CancellationToken cancellationToken)
    {
        switch (scopeType)
        {
            case ScopeType.Tenant:
            {
                var exists = await database.Tenants
                    .AsNoTracking()
                    .AnyAsync(x => x.Id == scopeId, cancellationToken);

                return exists
                    ? new ScopeResolution(scopeId, [new ScopeNode(ScopeType.Tenant, scopeId)])
                    : null;
            }

            case ScopeType.Organization:
            {
                var organization = await database.Organizations
                    .AsNoTracking()
                    .Where(x => x.Id == scopeId)
                    .Select(x => new { x.Id, x.TenantId })
                    .SingleOrDefaultAsync(cancellationToken);

                return organization is null
                    ? null
                    : new ScopeResolution(organization.TenantId,
                    [
                        new ScopeNode(ScopeType.Tenant, organization.TenantId),
                        new ScopeNode(ScopeType.Organization, organization.Id),
                    ]);
            }

            case ScopeType.LegalEntity:
            {
                var entity = await database.LegalEntities
                    .AsNoTracking()
                    .Where(x => x.Id == scopeId)
                    .Select(x => new { x.Id, x.TenantId, x.OrganizationId })
                    .SingleOrDefaultAsync(cancellationToken);

                return entity is null
                    ? null
                    : new ScopeResolution(entity.TenantId,
                    [
                        new ScopeNode(ScopeType.Tenant, entity.TenantId),
                        new ScopeNode(ScopeType.Organization, entity.OrganizationId),
                        new ScopeNode(ScopeType.LegalEntity, entity.Id),
                    ]);
            }

            case ScopeType.Facility:
            {
                var facility = await database.Facilities
                    .AsNoTracking()
                    .Where(x => x.Id == scopeId)
                    .Join(
                        database.LegalEntities.AsNoTracking(),
                        facility => facility.LegalEntityId,
                        entity => entity.Id,
                        (facility, entity) => new { facility.Id, facility.TenantId, facility.LegalEntityId, entity.OrganizationId })
                    .SingleOrDefaultAsync(cancellationToken);

                return facility is null
                    ? null
                    : new ScopeResolution(facility.TenantId,
                    [
                        new ScopeNode(ScopeType.Tenant, facility.TenantId),
                        new ScopeNode(ScopeType.Organization, facility.OrganizationId),
                        new ScopeNode(ScopeType.LegalEntity, facility.LegalEntityId),
                        new ScopeNode(ScopeType.Facility, facility.Id),
                    ]);
            }

            case ScopeType.Warehouse:
            {
                var warehouse = await database.Warehouses
                    .AsNoTracking()
                    .Where(x => x.Id == scopeId)
                    .Join(
                        database.LegalEntities.AsNoTracking(),
                        warehouse => warehouse.LegalEntityId,
                        entity => entity.Id,
                        (warehouse, entity) => new { warehouse.Id, warehouse.TenantId, warehouse.LegalEntityId, warehouse.FacilityId, entity.OrganizationId })
                    .SingleOrDefaultAsync(cancellationToken);

                if (warehouse is null)
                {
                    return null;
                }

                var chain = new List<ScopeNode>
                {
                    new(ScopeType.Tenant, warehouse.TenantId),
                    new(ScopeType.Organization, warehouse.OrganizationId),
                    new(ScopeType.LegalEntity, warehouse.LegalEntityId),
                };

                if (warehouse.FacilityId is { } facilityId)
                {
                    chain.Add(new ScopeNode(ScopeType.Facility, facilityId));
                }

                chain.Add(new ScopeNode(ScopeType.Warehouse, warehouse.Id));

                return new ScopeResolution(warehouse.TenantId, chain);
            }

            case ScopeType.StorageLocation:
            {
                var location = await (
                    from storageLocation in database.StorageLocations.AsNoTracking()
                    join warehouse in database.Warehouses.AsNoTracking() on storageLocation.WarehouseId equals warehouse.Id
                    join entity in database.LegalEntities.AsNoTracking() on warehouse.LegalEntityId equals entity.Id
                    where storageLocation.Id == scopeId
                    select new
                    {
                        storageLocation.Id,
                        storageLocation.WarehouseId,
                        warehouse.TenantId,
                        warehouse.LegalEntityId,
                        warehouse.FacilityId,
                        entity.OrganizationId,
                    })
                    .SingleOrDefaultAsync(cancellationToken);

                if (location is null)
                {
                    return null;
                }

                var chain = new List<ScopeNode>
                {
                    new(ScopeType.Tenant, location.TenantId),
                    new(ScopeType.Organization, location.OrganizationId),
                    new(ScopeType.LegalEntity, location.LegalEntityId),
                };

                if (location.FacilityId is { } facilityId)
                {
                    chain.Add(new ScopeNode(ScopeType.Facility, facilityId));
                }

                chain.Add(new ScopeNode(ScopeType.Warehouse, location.WarehouseId));
                chain.Add(new ScopeNode(ScopeType.StorageLocation, location.Id));

                return new ScopeResolution(location.TenantId, chain);
            }

            default:
                return null;
        }
    }

    private static ScopeType? ToScopeType(string value) => value.Trim().ToLowerInvariant() switch
    {
        "tenant" => ScopeType.Tenant,
        "organization" => ScopeType.Organization,
        "legal_entity" or "legalentity" => ScopeType.LegalEntity,
        "facility" => ScopeType.Facility,
        "warehouse" => ScopeType.Warehouse,
        "storage_location" or "storagelocation" => ScopeType.StorageLocation,
        _ => null,
    };

    private sealed record ScopeNode(ScopeType Type, Guid Id);

    private sealed record ScopeResolution(Guid TenantId, IReadOnlyList<ScopeNode> Chain)
    {
        public Guid? LegalEntityId => Chain
            .Where(node => node.Type == ScopeType.LegalEntity)
            .Select(node => (Guid?)node.Id)
            .FirstOrDefault();

        public int LevelOf(ScopeType scopeType, Guid? scopeId)
        {
            if (scopeId is null)
            {
                return -1;
            }

            for (var index = 0; index < Chain.Count; index++)
            {
                if (Chain[index].Type == scopeType && Chain[index].Id == scopeId)
                {
                    return index;
                }
            }

            return -1;
        }
    }
}
