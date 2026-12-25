using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed partial class ApprovalWorkflow
{
    public async Task<ApprovalInstanceSnapshot> Get(Guid instanceId, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var instance = await database.ApprovalInstances
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == instanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No approval instance matches the identifier.");

        return await SnapshotAsync(instance, cancellationToken);
    }

    public async Task<ApprovalInstanceSnapshot?> GetVisible(Guid instanceId, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var instance = await database.ApprovalInstances
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == instanceId, cancellationToken);

        if (instance is null || !await IsVisibleAsync(instance, session, tenantId, cancellationToken))
        {
            return null;
        }

        return await SnapshotAsync(instance, cancellationToken);
    }

    public async Task<ApprovalInstancePage> List(ApprovalInstanceFilter filter, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var membershipId = session.RequiredMembershipId;
        var userId = session.UserId;

        if (filter.Limit is < 1 or > 200)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PAGE_SIZE_EXCEEDED, "limit must be between 1 and 200.");
        }

        var query = database.ApprovalInstances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        var status = string.IsNullOrWhiteSpace(filter.Status) ? null : filter.Status.Trim().ToLowerInvariant();

        if (status is not null)
        {
            if (status is not (ApprovalStatuses.Pending or ApprovalStatuses.Approved or ApprovalStatuses.Rejected))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status must be pending, approved, or rejected.",
                    "status",
                    "pending, approved, or rejected.");
            }

            query = query.Where(x => x.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(filter.DocumentType))
        {
            var documentType = NormalizeDocumentType(filter.DocumentType);
            query = query.Where(x => x.DocumentType == documentType);
        }

        if (filter.LegalEntityId is { } legalEntityId && legalEntityId != Guid.Empty)
        {
            query = query.Where(x => x.LegalEntityId == legalEntityId);
        }

        if (filter.DocumentId is { } documentId && documentId != Guid.Empty)
        {
            query = query.Where(x => x.DocumentId == documentId);
        }

        if (filter.BeforeCreatedAt is { } beforeCreatedAt && filter.BeforeId is { } beforeId)
        {
            query = query.Where(x =>
                x.CreatedAt < beforeCreatedAt
                || (x.CreatedAt == beforeCreatedAt && x.Id.CompareTo(beforeId) < 0));
        }

        var now = DateTimeOffset.UtcNow;
        var legalEntityIds = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var inventoryApproverEntities = new List<Guid>();
        var requisitionApproverEntities = new List<Guid>();

        foreach (var entityId in legalEntityIds)
        {
            if ((await evaluator.Evaluate(
                new PermissionRequest(PlatformPermissions.InventoryAdjustApprove, ScopeType.LegalEntity, entityId),
                cancellationToken)).Permitted)
            {
                inventoryApproverEntities.Add(entityId);
            }

            if ((await evaluator.Evaluate(
                new PermissionRequest(PlatformPermissions.ProcurementRequisitionApprove, ScopeType.LegalEntity, entityId),
                cancellationToken)).Permitted)
            {
                requisitionApproverEntities.Add(entityId);
            }
        }

        query = query.Where(x =>
            x.RequestedByUserId == userId
            || database.ApprovalSteps.Any(step =>
                step.TenantId == tenantId
                && step.InstanceId == x.Id
                && database.RoleAssignments.Any(assignment =>
                    assignment.MembershipId == membershipId
                    && assignment.EffectiveFrom <= now
                    && assignment.RoleCode == step.ApproverRoleCode
                    && (assignment.ScopeType == "tenant"
                        || (assignment.ScopeType == "legal_entity" && assignment.ScopeId != null && assignment.ScopeId.Value == x.LegalEntityId)
                        || (assignment.ScopeType == "organization"
                            && assignment.ScopeId != null
                            && database.LegalEntities.Any(entity =>
                                entity.TenantId == tenantId
                                && entity.Id == x.LegalEntityId
                                && entity.OrganizationId == assignment.ScopeId.Value)))))
            || (!database.ApprovalSteps.Any(step => step.TenantId == tenantId && step.InstanceId == x.Id)
                && (database.ApprovalConfigurations.Any(configuration =>
                        configuration.TenantId == tenantId
                        && configuration.LegalEntityId == x.LegalEntityId
                        && configuration.DocumentType == x.DocumentType
                        && database.RoleAssignments.Any(assignment =>
                            assignment.MembershipId == membershipId
                            && assignment.EffectiveFrom <= now
                            && assignment.RoleCode == configuration.ApproverRoleCode
                            && (assignment.ScopeType == "tenant"
                                || (assignment.ScopeType == "legal_entity" && assignment.ScopeId != null && assignment.ScopeId.Value == x.LegalEntityId)
                                || (assignment.ScopeType == "organization"
                                    && assignment.ScopeId != null
                                    && database.LegalEntities.Any(entity =>
                                        entity.TenantId == tenantId
                                        && entity.Id == x.LegalEntityId
                                        && entity.OrganizationId == assignment.ScopeId.Value)))))
                    || (x.DocumentType == "purchase_requisition"
                        && requisitionApproverEntities.Contains(x.LegalEntityId)
                        && !database.ApprovalConfigurations.Any(configuration =>
                            configuration.TenantId == tenantId
                            && configuration.LegalEntityId == x.LegalEntityId
                            && configuration.DocumentType == x.DocumentType))
                    || ((x.DocumentType == "stock_adjustment" || x.DocumentType == "cycle_count")
                        && inventoryApproverEntities.Contains(x.LegalEntityId)
                        && !database.ApprovalConfigurations.Any(configuration =>
                            configuration.TenantId == tenantId
                            && configuration.LegalEntityId == x.LegalEntityId
                            && configuration.DocumentType == x.DocumentType)))));

        var rows = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Take(filter.Limit + 1)
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > filter.Limit;

        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var instanceIds = rows.Select(x => x.Id).ToList();
        var stepRows = instanceIds.Count == 0
            ? new List<ApprovalStep>()
            : await database.ApprovalSteps
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && instanceIds.Contains(x.InstanceId))
                .OrderBy(x => x.StepOrder)
                .ToListAsync(cancellationToken);
        var stepsByInstance = stepRows
            .GroupBy(x => x.InstanceId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ApprovalStepSnapshot>)group.Select(x => new ApprovalStepSnapshot(
                    x.StepOrder,
                    x.ApproverRoleCode,
                    x.Status,
                    x.DecidedByUserId,
                    x.Reason,
                    x.DecidedAt)).ToList());
        var items = rows
            .Select(row => Snapshot(
                row,
                stepsByInstance.TryGetValue(row.Id, out var steps) && steps.Count > 0 ? steps : null))
            .ToList();

        return new ApprovalInstancePage(items, hasMore);
    }

    private async Task<bool> IsVisibleAsync(
        ApprovalInstance instance,
        SessionIdentity session,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (instance.RequestedByUserId == session.UserId)
        {
            return true;
        }

        var membershipId = session.RequiredMembershipId;
        var now = DateTimeOffset.UtcNow;
        var hasSteps = await database.ApprovalSteps
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.InstanceId == instance.Id, cancellationToken);

        if (hasSteps)
        {
            return await database.ApprovalSteps
                .AsNoTracking()
                .AnyAsync(
                    step => step.TenantId == tenantId
                        && step.InstanceId == instance.Id
                        && database.RoleAssignments.Any(assignment =>
                            assignment.MembershipId == membershipId
                            && assignment.EffectiveFrom <= now
                            && assignment.RoleCode == step.ApproverRoleCode
                            && (assignment.ScopeType == "tenant"
                                || (assignment.ScopeType == "legal_entity" && assignment.ScopeId != null && assignment.ScopeId.Value == instance.LegalEntityId)
                                || (assignment.ScopeType == "organization"
                                    && assignment.ScopeId != null
                                    && database.LegalEntities.Any(entity =>
                                        entity.TenantId == tenantId
                                        && entity.Id == instance.LegalEntityId
                                        && entity.OrganizationId == assignment.ScopeId.Value)))),
                    cancellationToken);
        }

        var configVisible = await database.ApprovalConfigurations
            .AsNoTracking()
            .AnyAsync(
                configuration => configuration.TenantId == tenantId
                    && configuration.LegalEntityId == instance.LegalEntityId
                    && configuration.DocumentType == instance.DocumentType
                    && database.RoleAssignments.Any(assignment =>
                        assignment.MembershipId == membershipId
                        && assignment.EffectiveFrom <= now
                        && assignment.RoleCode == configuration.ApproverRoleCode
                        && (assignment.ScopeType == "tenant"
                            || (assignment.ScopeType == "legal_entity" && assignment.ScopeId != null && assignment.ScopeId.Value == instance.LegalEntityId)
                            || (assignment.ScopeType == "organization"
                                && assignment.ScopeId != null
                                && database.LegalEntities.Any(entity =>
                                    entity.TenantId == tenantId
                                    && entity.Id == instance.LegalEntityId
                                    && entity.OrganizationId == assignment.ScopeId.Value)))),
                cancellationToken);

        if (configVisible)
        {
            return true;
        }

        var hasConfig = await database.ApprovalConfigurations
            .AsNoTracking()
            .AnyAsync(
                configuration => configuration.TenantId == tenantId
                    && configuration.LegalEntityId == instance.LegalEntityId
                    && configuration.DocumentType == instance.DocumentType,
                cancellationToken);

        if (hasConfig)
        {
            return false;
        }

        if (instance.DocumentType == "purchase_requisition")
        {
            return (await evaluator.Evaluate(
                new PermissionRequest(PlatformPermissions.ProcurementRequisitionApprove, ScopeType.LegalEntity, instance.LegalEntityId),
                cancellationToken)).Permitted;
        }

        if (instance.DocumentType is "stock_adjustment" or "cycle_count")
        {
            return (await evaluator.Evaluate(
                new PermissionRequest(PlatformPermissions.InventoryAdjustApprove, ScopeType.LegalEntity, instance.LegalEntityId),
                cancellationToken)).Permitted;
        }

        return false;
    }

    private async Task<ApprovalInstanceSnapshot> SnapshotAsync(
        ApprovalInstance instance,
        CancellationToken cancellationToken)
    {
        var steps = await database.ApprovalSteps
            .AsNoTracking()
            .Where(x => x.TenantId == instance.TenantId && x.InstanceId == instance.Id)
            .OrderBy(x => x.StepOrder)
            .Select(x => new ApprovalStepSnapshot(
                x.StepOrder,
                x.ApproverRoleCode,
                x.Status,
                x.DecidedByUserId,
                x.Reason,
                x.DecidedAt))
            .ToListAsync(cancellationToken);

        return Snapshot(instance, steps.Count == 0 ? null : steps);
    }

    private static ApprovalInstanceSnapshot Snapshot(
        ApprovalInstance instance,
        IReadOnlyList<ApprovalStepSnapshot>? steps) =>
        new(
            instance.Id,
            instance.TenantId,
            instance.LegalEntityId,
            instance.DocumentType,
            instance.DocumentId,
            instance.Amount,
            instance.Currency,
            instance.InstanceNumber,
            instance.Status,
            instance.RequestedByUserId,
            instance.DecidedByUserId,
            instance.Reason,
            instance.CreatedAt,
            instance.DecidedAt,
            instance.CurrentStepOrder,
            instance.TotalSteps,
            steps,
            instance.Version);
}
