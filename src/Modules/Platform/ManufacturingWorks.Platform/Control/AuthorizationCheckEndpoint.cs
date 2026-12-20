using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed record AuthorizationCheckRequest(string? Permission, string? ScopeType, Guid? ScopeId, Guid? UserId);

public sealed record AuthorizationDecisionResponse(
    bool Permitted,
    string? DecidingScopeType,
    Guid? DecidingScopeId,
    string? ReasonCode);

public static class AuthorizationCheckEndpoint
{
    internal const string RoleRead = "platform.role.read";

    public static async Task<IResult> Handle(
        AuthorizationCheckRequest request,
        IPermissionEvaluator evaluator,
        IScopeAuthorizer authorizer,
        PlatformDbContext database,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Permission))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A permission is required.");
        }

        var scopeType = ParseScopeType(request.ScopeType);
        var scopeId = request.ScopeId
            ?? throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A scope identifier is required.");

        var session = principal.Session();
        var permission = request.Permission.Trim();

        PermissionDecision decision;

        if (request.UserId is { } targetUserId && targetUserId != session.UserId)
        {
            var tenantId = session.RequiredTenantId;
            var membership = await database.Memberships
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.UserId == targetUserId, cancellationToken)
                ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No membership matches the user identifier.");

            await authorizer.DemandScope(RoleRead, scopeType, scopeId, cancellationToken);

            decision = await evaluator.EvaluateForUser(
                new PermissionRequest(permission, scopeType, scopeId),
                targetUserId,
                membership.Id,
                tenantId,
                cancellationToken);
        }
        else
        {
            decision = await evaluator.Evaluate(
                new PermissionRequest(permission, scopeType, scopeId),
                cancellationToken);
        }

        return Results.Ok(new AuthorizationDecisionResponse(
            decision.Permitted,
            decision.DecidingScopeType is { } decided ? ToWireName(decided) : null,
            decision.DecidingScopeId,
            decision.ReasonCode));
    }

    private static ScopeType ParseScopeType(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "tenant" => ScopeType.Tenant,
        "organization" => ScopeType.Organization,
        "legal_entity" or "legalentity" => ScopeType.LegalEntity,
        "facility" => ScopeType.Facility,
        "warehouse" => ScopeType.Warehouse,
        "storage_location" or "storagelocation" => ScopeType.StorageLocation,
        _ => throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The scope type is not recognized."),
    };

    private static string ToWireName(ScopeType scopeType) => scopeType switch
    {
        ScopeType.Tenant => "tenant",
        ScopeType.Organization => "organization",
        ScopeType.LegalEntity => "legal_entity",
        ScopeType.Facility => "facility",
        ScopeType.Warehouse => "warehouse",
        ScopeType.StorageLocation => "storage_location",
        _ => throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "The scope type is not recognized."),
    };
}
