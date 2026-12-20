using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed record ApprovalConfigurationCreateRequest(
    Guid LegalEntityId,
    string? DocumentType,
    decimal? Threshold,
    string? ApproverRoleCode,
    DateOnly? EffectiveFrom,
    bool? SegregationRequired,
    IReadOnlyList<string>? ApproverRoleCodes = null);

public sealed record ApprovalConfigurationResponse(
    Guid Id,
    Guid LegalEntityId,
    string DocumentType,
    decimal Threshold,
    string ApproverRoleCode,
    DateOnly EffectiveFrom,
    bool SegregationRequired,
    bool IsActive,
    DateTimeOffset CreatedAt,
    int Version);

public sealed record ApprovalConfigurationPage(
    IReadOnlyList<ApprovalConfigurationResponse> Items,
    PageMetaView Page);

public static class ApprovalConfigurationEndpoints
{
    public static async Task<IResult> List(
        PlatformDbContext database,
        IPermissionEvaluator evaluator,
        IScopeAuthorizer scopeAuthorizer,
        HttpContext httpContext,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        var tenantId = session.RequiredTenantId;
        var limit = httpContext.Request.Limit();
        var cursor = httpContext.Request.Cursor();
        var query = database.ApprovalConfigurations.AsNoTracking().Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entityId && entityId != Guid.Empty)
        {
            await scopeAuthorizer.Demand("platform.approval.configure", entityId, cancellationToken);
            query = query.Where(x => x.LegalEntityId == entityId);
        }
        else
        {
            if (!session.Holds("platform.approval.configure"))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_PERMISSION_DENIED,
                    "The session does not hold platform.approval.configure.");
            }

            var entityIds = await database.LegalEntities
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId)
                .Select(x => x.Id)
                .ToListAsync(cancellationToken);
            var allowed = new List<Guid>();

            foreach (var id in entityIds)
            {
                var decision = await evaluator.Evaluate(
                    new PermissionRequest("platform.approval.configure", ScopeType.LegalEntity, id),
                    cancellationToken);

                if (decision.Permitted)
                {
                    allowed.Add(id);
                }
            }

            if (allowed.Count == 0)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SCOPE_FORBIDDEN,
                    "No assignment covers any legal entity for approval configuration.");
            }

            query = query.Where(x => allowed.Contains(x.LegalEntityId));
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);
        var items = rows.Select(View).ToList();
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new ApprovalConfigurationPage(items, page));
    }

    public static async Task<IResult> Create(
        PlatformDbContext database,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext httpContext,
        ApprovalConfigurationCreateRequest body,
        CancellationToken cancellationToken)
    {
        if (body is null)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "An approval configuration requires a legal entity, document type, threshold, approver role, and effective date.");
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        if (body.LegalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand("platform.approval.configure", body.LegalEntityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, body.LegalEntityId, cancellationToken);

        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.ACCOUNTING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }

        var documentType = (body.DocumentType ?? "").Trim().ToLowerInvariant();

        if (documentType.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "documentType is required and may not exceed 64 characters.",
                new Dictionary<string, string> { ["documentType"] = "Required, at most 64 characters." });
        }

        if (body.Threshold is not { } threshold || threshold < 0m || decimal.Round(threshold, 4) != threshold)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "threshold must be non-negative with at most four decimal places.",
                new Dictionary<string, string> { ["threshold"] = "Non-negative, at most four decimal places." });
        }

        string roleCode;

        if (body.ApproverRoleCodes is { } roleCodes)
        {
            if (roleCodes.Count != 1)
            {
                throw new Rejection(
                    RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                    "One approval step carries exactly one approver role.",
                    new Dictionary<string, string> { ["approverRoleCodes"] = "Exactly one role." });
            }

            roleCode = (roleCodes[0] ?? "").Trim();
        }
        else
        {
            roleCode = (body.ApproverRoleCode ?? "").Trim();
        }

        if (!RoleCatalog.Contains(roleCode) || RoleCatalog.IsPlatformRole(roleCode))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "approverRoleCode must name one tenant role from the release catalog.",
                new Dictionary<string, string> { ["approverRoleCode"] = "One tenant role from the catalog." });
        }

        if (body.ApproverRoleCode is { Length: > 0 } explicitRole
            && !string.Equals(explicitRole.Trim(), roleCode, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "approverRoleCode and approverRoleCodes disagree.",
                new Dictionary<string, string> { ["approverRoleCode"] = "Must match the single approver role." });
        }

        if (body.SegregationRequired ?? false)
        {
            var observed = DateTimeOffset.UtcNow;
            var creatorRoleCodes = await database.RoleAssignments
                .AsNoTracking()
                .Where(x => x.MembershipId == session.RequiredMembershipId && x.EffectiveFrom <= observed)
                .Select(x => x.RoleCode)
                .Distinct()
                .ToListAsync(cancellationToken);

            if (creatorRoleCodes.Contains(roleCode, StringComparer.Ordinal))
            {
                throw new Rejection(
                    RejectionCodes.WORKFLOW_SELF_APPROVAL_FORBIDDEN,
                    "Segregation requires the approver role to differ from the creator's own roles.",
                    new Dictionary<string, string> { ["approverRoleCode"] = "Must differ from the creator role." });
            }
        }

        if (body.EffectiveFrom is not { } effectiveFrom || effectiveFrom == default)
        {
            throw new Rejection(
                RejectionCodes.WORKFLOW_APPROVAL_CONFIGURATION_INVALID,
                "effectiveFrom is required.",
                new Dictionary<string, string> { ["effectiveFrom"] = "Required." });
        }

        var now = DateTimeOffset.UtcNow;
        var configuration = new ApprovalConfiguration
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            DocumentType = documentType,
            Threshold = threshold,
            ApproverRoleCode = roleCode,
            EffectiveFrom = effectiveFrom,
            SegregationRequired = body.SegregationRequired ?? false,
            IsActive = true,
            CreatedAt = now,
            Version = 1,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var active = await database.ApprovalConfigurations
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == body.LegalEntityId
                && x.DocumentType == documentType
                && x.IsActive)
            .ToListAsync(cancellationToken);

        foreach (var prior in active)
        {
            database.Entry(prior).CurrentValues.SetValues(prior with
            {
                IsActive = false,
                Version = prior.Version + 1,
            });
        }

        if (active.Count > 0)
        {
            await database.SaveChangesAsync(cancellationToken);
        }

        database.ApprovalConfigurations.Add(configuration);

        var configurationEventId = Guid.NewGuid();
        PlatformOutbox.Add(database, PlatformOutbox.Create(
            tenantId,
            configurationEventId,
            "ApprovalConfigurationChanged",
            new
            {
                eventId = configurationEventId,
                tenantId,
                legalEntityId = configuration.LegalEntityId,
                docType = configuration.DocumentType,
                threshold = configuration.Threshold,
                approverRole = configuration.ApproverRoleCode,
                effectiveFrom = configuration.EffectiveFrom,
            },
            now,
            httpContext.TraceIdentifier));

        try
        {
            await database.SaveChangesAsync(cancellationToken);

            await auditTrail.Append(
                new AuditEntry(
                    "approval-configuration.create",
                    "ApprovalConfiguration",
                    configuration.Id,
                    configuration.LegalEntityId,
                    null,
                    new
                    {
                        configuration.DocumentType,
                        configuration.Threshold,
                        configuration.ApproverRoleCode,
                        configuration.EffectiveFrom,
                        configuration.SegregationRequired,
                    }),
                cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                "Another approval configuration was activated for the same document type.");
        }

        httpContext.SetVersionHeader(configuration.Version);
        return Results.Created(
            $"/api/v1/approval-configurations/{configuration.Id}",
            View(configuration));
    }

    private static ApprovalConfigurationResponse View(ApprovalConfiguration configuration) => new(
        configuration.Id,
        configuration.LegalEntityId,
        configuration.DocumentType,
        configuration.Threshold,
        configuration.ApproverRoleCode,
        configuration.EffectiveFrom,
        configuration.SegregationRequired,
        configuration.IsActive,
        configuration.CreatedAt,
        configuration.Version);
}
