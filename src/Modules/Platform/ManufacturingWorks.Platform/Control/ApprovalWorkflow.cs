using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed class ApprovalWorkflow(
    PlatformDbContext database,
    IHttpContextAccessor httpContextAccessor,
    IAuditTrail auditTrail,
    IPermissionEvaluator evaluator) : IApprovalWorkflow
{
    public async Task<ApprovalDecision> Decide(ApprovalQuery query, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;

        if (query.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "An approval query requires a legal entity.");
        }

        var documentType = NormalizeDocumentType(query.DocumentType);
        var config = await database.ApprovalConfigurations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.DocumentType == documentType
                && x.EffectiveFrom <= query.Date)
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (config is null)
        {
            return new ApprovalDecision(false, null, null, 0m);
        }

        var amount = Amounts.RoundMoney(query.Amount);
        return new ApprovalDecision(
            amount >= config.Threshold,
            config.Id,
            config.ApproverRoleCode,
            config.Threshold);
    }

    public Task<ApprovalInstanceSnapshot?> Open(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        CancellationToken cancellationToken) =>
        OpenCore(documentType, legalEntityId, documentId, amount, currency, date, false, cancellationToken);

    public async Task<ApprovalInstanceSnapshot> OpenRequired(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var instance = await OpenCore(
            documentType,
            legalEntityId,
            documentId,
            amount,
            currency,
            date,
            true,
            cancellationToken);

        return instance ?? throw new Rejection(
            RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
            "The approval instance could not be opened.");
    }

    private async Task<ApprovalInstanceSnapshot?> OpenCore(
        string documentType,
        Guid legalEntityId,
        Guid documentId,
        decimal amount,
        string currency,
        DateOnly date,
        bool force,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var normalizedType = NormalizeDocumentType(documentType);
        var roundedAmount = Amounts.RoundMoney(amount);

        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "An approval open requires a legal entity.");
        }

        if (roundedAmount < 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An approval amount cannot be negative.",
                new Dictionary<string, string> { ["amount"] = "Non-negative." });
        }

        if (!force)
        {
            var decision = await Decide(
                new ApprovalQuery(legalEntityId, normalizedType, roundedAmount, date),
                cancellationToken);

            if (!decision.RequiresApproval)
            {
                return null;
            }
        }

        var normalizedCurrency = (currency ?? "").Trim().ToUpperInvariant();

        if (normalizedCurrency.Length != 3)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "currency must be a three-letter ISO 4217 code.",
                new Dictionary<string, string> { ["currency"] = "Three-letter ISO 4217 code." });
        }

        var now = DateTimeOffset.UtcNow;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = $"{tenantId:N}:approval:{normalizedType}:{documentId:N}";

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))",
            cancellationToken);

        var lastNumber = await database.ApprovalInstances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.DocumentType == normalizedType
                && x.DocumentId == documentId)
            .MaxAsync(x => (int?)x.InstanceNumber, cancellationToken) ?? 0;

        var instance = new ApprovalInstance
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            DocumentType = normalizedType,
            DocumentId = documentId,
            Amount = roundedAmount,
            Currency = normalizedCurrency,
            InstanceNumber = lastNumber + 1,
            Status = ApprovalStatuses.Pending,
            RequestedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.ApprovalInstances.Add(instance);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Snapshot(instance);
    }

    public Task<ApprovalInstanceSnapshot> Approve(Guid instanceId, string? reason, CancellationToken cancellationToken) =>
        DecideAsync(instanceId, ApprovalStatuses.Approved, reason, false, cancellationToken);

    public Task<ApprovalInstanceSnapshot> Reject(Guid instanceId, string reason, CancellationToken cancellationToken) =>
        DecideAsync(instanceId, ApprovalStatuses.Rejected, reason, true, cancellationToken);

    public async Task<ApprovalInstanceSnapshot> Get(Guid instanceId, CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var instance = await database.ApprovalInstances
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == instanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No approval instance matches the identifier.");

        return Snapshot(instance);
    }

    public async Task<bool> RequiresSegregation(
        Guid legalEntityId,
        string documentType,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var session = RequireSession();
        var tenantId = session.RequiredTenantId;
        var normalizedType = NormalizeDocumentType(documentType);

        var config = await database.ApprovalConfigurations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.DocumentType == normalizedType
                && x.IsActive
                && x.EffectiveFrom <= date)
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return config?.SegregationRequired ?? false;
    }

    private async Task<ApprovalInstanceSnapshot> DecideAsync(
        Guid instanceId,
        string status,
        string? reason,
        bool requireReason,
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
                new Dictionary<string, string> { ["reason"] = "Required." });
        }

        if (normalizedReason is { Length: > 512 })
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "reason may not exceed 512 characters.",
                new Dictionary<string, string> { ["reason"] = "At most 512 characters." });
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

        if (!string.Equals(instance.Status, ApprovalStatuses.Pending, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_INSTANCE_NOT_PENDING,
                $"The approval instance is already {instance.Status}.",
                new Dictionary<string, string> { ["status"] = instance.Status });
        }

        if (instance.RequestedByUserId == session.UserId)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                "The requestor cannot decide the approval instance.");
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
                "purchase_requisition" => "procurement.requisition.approve",
                _ => "inventory.adjust.approve",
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
                _ => false,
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
            Version = instance.Version + 1,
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

        return Snapshot(updated);
    }

    private SessionIdentity RequireSession() =>
        httpContextAccessor.HttpContext?.User.Session()
        ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "An approval operation requires an active session.");

    private static bool IsThresholdDocumentType(string documentType) =>
        documentType is "stock_adjustment" or "cycle_count" or "purchase_requisition";

    private static string NormalizeDocumentType(string? value)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (normalized.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "documentType is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["documentType"] = "Required, at most 64 characters." });
        }

        return normalized;
    }

    private static ApprovalInstanceSnapshot Snapshot(ApprovalInstance instance) => new(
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
        instance.DecidedAt);
}

internal static class ApprovalStatuses
{
    internal const string Pending = "pending";
    internal const string Approved = "approved";
    internal const string Rejected = "rejected";
}
