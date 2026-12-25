using System.Globalization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed partial class ApprovalWorkflow
{
    private async Task<ApprovalInstanceSnapshot> DecideAsync(
        Guid instanceId,
        string status,
        string? reason,
        bool requireReason,
        int? expectedVersion,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;
        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        if (requireReason && normalizedReason is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A rejection requires a reason.",
                "reason",
                "Required.");
        }

        if (normalizedReason is { Length: > 512 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "reason may not exceed 512 characters.",
                "reason",
                "At most 512 characters.");
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var instance = await database.ApprovalInstances
            .FromSqlInterpolated(
                $"""
                SELECT * FROM platform.approval_instances
                WHERE tenant_id = {tenantId} AND id = {instanceId}
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No approval instance matches the identifier.");

        if (expectedVersion is { } version && version != instance.Version)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The approval instance is at version {instance.Version}.",
                "version",
                instance.Version.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.Equals(instance.Status, ApprovalStatuses.Pending, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_INSTANCE_NOT_PENDING,
                $"The approval instance is already {instance.Status}.",
                "status",
                instance.Status);
        }

        if (instance.RequestedByUserId == session.UserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The requestor cannot decide the approval instance.");
        }

        var steps = await database.ApprovalSteps
            .Where(x => x.TenantId == tenantId && x.InstanceId == instance.Id)
            .OrderBy(x => x.StepOrder)
            .ToListAsync(cancellationToken);

        if (steps.Count > 0)
        {
            return await DecideStepAsync(instance, steps, status, normalizedReason, session, tenantId, now, transaction, cancellationToken);
        }

        var instanceDate = DateOnly.FromDateTime(instance.CreatedAt.UtcDateTime);
        var config = await database.ApprovalConfigurations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == instance.LegalEntityId
                && x.DocumentType == instance.DocumentType
                && x.EffectiveFrom <= instanceDate)
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (config is null)
        {
            if (!IsThresholdDocumentType(instance.DocumentType))
            {
                throw new Rejection(
                    RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                    "The approval instance has no valid approver role configuration.");
            }

            var fallbackPermission = instance.DocumentType switch
            {
                "purchase_requisition" => PlatformPermissions.ProcurementRequisitionApprove,
                _ => PlatformPermissions.InventoryAdjustApprove
            };
            var fallback = await evaluator.Evaluate(
                new PermissionRequest(fallbackPermission, ScopeType.LegalEntity, instance.LegalEntityId),
                cancellationToken);

            if (!fallback.Permitted)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_PERMISSION_DENIED,
                    $"The session does not hold {fallbackPermission} at this legal entity.");
            }
        }
        else
        {
            if (!RoleCatalog.Contains(config.ApproverRoleCode)
                || RoleCatalog.IsPlatformRole(config.ApproverRoleCode))
            {
                throw new Rejection(
                    RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                    "The approval instance has no valid approver role configuration.");
            }

            var entity = await database.LegalEntities
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.Id == instance.LegalEntityId)
                .Select(x => new { x.OrganizationId })
                .SingleOrDefaultAsync(cancellationToken);
            var membershipId = session.RequiredMembershipId;
            var roleAssignments = await database.RoleAssignments
                .AsNoTracking()
                .Where(x => x.MembershipId == membershipId && x.RoleCode == config.ApproverRoleCode)
                .Select(x => new { x.ScopeType, x.ScopeId })
                .ToListAsync(cancellationToken);
            var coversScope = roleAssignments.Any(assignment => assignment.ScopeType switch
            {
                "tenant" => true,
                "organization" => entity is not null && assignment.ScopeId == entity.OrganizationId,
                "legal_entity" => assignment.ScopeId == instance.LegalEntityId,
                _ => false
            });

            if (!coversScope)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_PERMISSION_DENIED,
                    $"The session does not hold the configured approver role {config.ApproverRoleCode} at this scope.");
            }
        }

        var updated = instance with
        {
            Status = status,
            DecidedByUserId = session.UserId,
            Reason = normalizedReason,
            DecidedAt = now,
            Version = instance.Version + 1
        };

        database.Entry(instance).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                status == ApprovalStatuses.Approved ? "platform.approval.approve" : "platform.approval.reject",
                "ApprovalInstance",
                updated.Id,
                updated.LegalEntityId,
                new { status = instance.Status },
                new { updated.Status, updated.DecidedByUserId, updated.Reason, updated.DecidedAt }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return await SnapshotAsync(updated, cancellationToken);
    }

    private async Task<ApprovalInstanceSnapshot> DecideStepAsync(
        ApprovalInstance instance,
        List<ApprovalStep> steps,
        string status,
        string? normalizedReason,
        SessionIdentity session,
        Guid tenantId,
        DateTimeOffset now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        var current = steps.FirstOrDefault(x => string.Equals(x.Status, ApprovalStatuses.Pending, StringComparison.Ordinal))
            ?? throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_INSTANCE_NOT_PENDING,
                "The approval instance has no pending step.",
                "status",
                instance.Status);

        if (steps.Any(x => x.DecidedByUserId == session.UserId && string.Equals(x.Status, ApprovalStatuses.Approved, StringComparison.Ordinal)))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The same approver cannot decide more than one step of an approval instance.");
        }

        await EnsureStepRoleAsync(current.ApproverRoleCode, instance.LegalEntityId, tenantId, cancellationToken);

        var updatedStep = current with
        {
            Status = status,
            DecidedByUserId = session.UserId,
            Reason = normalizedReason,
            DecidedAt = now,
            Version = current.Version + 1
        };
        database.Entry(current).CurrentValues.SetValues(updatedStep);

        var isFinal = status == ApprovalStatuses.Rejected || current.StepOrder >= instance.TotalSteps;
        var updated = isFinal
            ? instance with
            {
                Status = status,
                CurrentStepOrder = current.StepOrder,
                DecidedByUserId = session.UserId,
                Reason = normalizedReason,
                DecidedAt = now,
                Version = instance.Version + 1
            }
            : instance with
            {
                CurrentStepOrder = current.StepOrder + 1,
                Version = instance.Version + 1
            };

        database.Entry(instance).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                status == ApprovalStatuses.Approved ? "platform.approval.approve" : "platform.approval.reject",
                "ApprovalInstance",
                updated.Id,
                updated.LegalEntityId,
                new { status = instance.Status, stepOrder = current.StepOrder },
                new
                {
                    updated.Status,
                    updated.DecidedByUserId,
                    updated.Reason,
                    updated.DecidedAt,
                    stepOrder = current.StepOrder,
                    approverRoleCode = current.ApproverRoleCode,
                    currentStepOrder = updated.CurrentStepOrder,
                    totalSteps = updated.TotalSteps
                }),
            cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        return await SnapshotAsync(updated, cancellationToken);
    }

    private async Task EnsureStepRoleAsync(
        string roleCode,
        Guid legalEntityId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();

        if (!RoleCatalog.Contains(roleCode) || RoleCatalog.IsPlatformRole(roleCode))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "The approval instance has no valid approver role configuration.");
        }

        var entity = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.Id == legalEntityId)
            .Select(x => new { x.OrganizationId })
            .SingleOrDefaultAsync(cancellationToken);
        var membershipId = session.RequiredMembershipId;
        var roleAssignments = await database.RoleAssignments
            .AsNoTracking()
            .Where(x => x.MembershipId == membershipId && x.RoleCode == roleCode)
            .Select(x => new { x.ScopeType, x.ScopeId })
            .ToListAsync(cancellationToken);
        var coversScope = roleAssignments.Any(assignment => assignment.ScopeType switch
        {
            "tenant" => true,
            "organization" => entity is not null && assignment.ScopeId == entity.OrganizationId,
            "legal_entity" => assignment.ScopeId == legalEntityId,
            _ => false
        });

        if (!coversScope)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PERMISSION_DENIED,
                $"The session does not hold the configured approver role {roleCode} at this scope.");
        }
    }
}
