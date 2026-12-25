using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed partial class ApprovalWorkflow(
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
                "documentType",
                "Required, at most 64 characters.");
        }

        return normalized;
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
}

internal static class ApprovalStatuses
{
    internal const string Pending = "pending";
    internal const string Approved = "approved";
    internal const string Rejected = "rejected";
}
