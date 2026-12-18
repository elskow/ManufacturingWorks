using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Control;

public sealed record AuthorizationCheckRequest(string? Permission, string? ScopeType, Guid? ScopeId);

public sealed record AuthorizationDecisionResponse(
    bool Permitted,
    string? DecidingScopeType,
    Guid? DecidingScopeId,
    string? ReasonCode);

public static class AuthorizationCheckEndpoint
{
    public static async Task<IResult> Handle(
        AuthorizationCheckRequest request,
        IPermissionEvaluator evaluator,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Permission))
        {
            throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A permission is required.");
        }

        var scopeType = ParseScopeType(request.ScopeType);
        var scopeId = request.ScopeId
            ?? throw new Rejection(RejectionCodes.PLATFORM_SETTING_VALUE_INVALID, "A scope identifier is required.");

        var decision = await evaluator.Evaluate(
            new PermissionRequest(request.Permission.Trim(), scopeType, scopeId),
            cancellationToken);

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
