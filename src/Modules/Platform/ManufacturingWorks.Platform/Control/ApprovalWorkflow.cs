using System.Globalization;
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
        var chain = await ResolveChainAsync(tenantId, query.LegalEntityId, documentType, Amounts.RoundMoney(query.Amount), query.Date, cancellationToken);

        if (chain is not null)
        {
            return new ApprovalDecision(
                true,
                chain.Value.BandId,
                chain.Value.StepRoles[0],
                chain.Value.MinAmount,
                chain.Value.StepRoles.Count,
                chain.Value.StepRoles);
        }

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

        var chain = await ResolveChainAsync(tenantId, legalEntityId, normalizedType, roundedAmount, date, cancellationToken);

        if (!force && chain is null)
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
            CurrentStepOrder = 1,
            TotalSteps = chain?.StepRoles.Count ?? 1,
            RequestedByUserId = session.UserId,
            CreatedAt = now,
            Version = 1,
        };

        database.ApprovalInstances.Add(instance);

        if (chain is { } resolved)
        {
            foreach (var (roleCode, index) in resolved.StepRoles.Select((role, position) => (role, position)))
            {
                database.ApprovalSteps.Add(new ApprovalStep
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    LegalEntityId = legalEntityId,
                    InstanceId = instance.Id,
                    StepOrder = index + 1,
                    ApproverRoleCode = roleCode,
                    Status = ApprovalStatuses.Pending,
                    CreatedAt = now,
                    Version = 1,
                });
            }
        }

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return await SnapshotAsync(instance, cancellationToken);
    }

    public Task<ApprovalInstanceSnapshot> Approve(
        Guid instanceId,
        string? reason,
        CancellationToken cancellationToken,
        int? expectedVersion = null) =>
        DecideAsync(instanceId, ApprovalStatuses.Approved, reason, false, expectedVersion, cancellationToken);

    public Task<ApprovalInstanceSnapshot> Reject(
        Guid instanceId,
        string reason,
        CancellationToken cancellationToken,
        int? expectedVersion = null) =>
        DecideAsync(instanceId, ApprovalStatuses.Rejected, reason, true, expectedVersion, cancellationToken);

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
                    new Dictionary<string, string> { ["status"] = "pending, approved, or rejected." });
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
                new PermissionRequest("inventory.adjust.approve", ScopeType.LegalEntity, entityId),
                cancellationToken)).Permitted)
            {
                inventoryApproverEntities.Add(entityId);
            }

            if ((await evaluator.Evaluate(
                new PermissionRequest("procurement.requisition.approve", ScopeType.LegalEntity, entityId),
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
                new PermissionRequest("procurement.requisition.approve", ScopeType.LegalEntity, instance.LegalEntityId),
                cancellationToken)).Permitted;
        }

        if (instance.DocumentType is "stock_adjustment" or "cycle_count")
        {
            return (await evaluator.Evaluate(
                new PermissionRequest("inventory.adjust.approve", ScopeType.LegalEntity, instance.LegalEntityId),
                cancellationToken)).Permitted;
        }

        return false;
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

        if (expectedVersion is { } version && version != instance.Version)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The approval instance is at version {instance.Version}.",
                new Dictionary<string, string>
                {
                    ["version"] = instance.Version.ToString(CultureInfo.InvariantCulture),
                });
        }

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

        return await SnapshotAsync(updated, cancellationToken);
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
                new Dictionary<string, string> { ["status"] = instance.Status });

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
            Version = current.Version + 1,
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
                Version = instance.Version + 1,
            }
            : instance with
            {
                CurrentStepOrder = current.StepOrder + 1,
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
                    totalSteps = updated.TotalSteps,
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
            _ => false,
        });

        if (!coversScope)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PERMISSION_DENIED,
                $"The session does not hold the configured approver role {roleCode} at this scope.");
        }
    }

    private readonly record struct ResolvedChain(
        Guid BandId,
        decimal MinAmount,
        IReadOnlyList<string> StepRoles);

    private async Task<ResolvedChain?> ResolveChainAsync(
        Guid tenantId,
        Guid legalEntityId,
        string documentType,
        decimal amount,
        DateOnly date,
        CancellationToken cancellationToken)
    {
        var band = await database.ApprovalBands
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.DocumentType == documentType
                && x.EffectiveFrom <= date
                && amount >= x.MinAmount)
            .OrderByDescending(x => x.MinAmount)
            .ThenByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (band is null)
        {
            return null;
        }

        var roles = await database.ApprovalBandSteps
            .AsNoTracking()
            .Where(x => x.BandId == band.Id)
            .OrderBy(x => x.StepOrder)
            .Select(x => x.ApproverRoleCode)
            .ToListAsync(cancellationToken);

        return roles.Count == 0 ? null : new ResolvedChain(band.Id, band.MinAmount, roles);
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

internal static class ApprovalStatuses
{
    internal const string Pending = "pending";
    internal const string Approved = "approved";
    internal const string Rejected = "rejected";
}
