using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Integrations;

internal static partial class WebhookSubscriptionEndpoints
{
    internal static async Task<IResult> Events(
        ClaimsPrincipal principal,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var tenantId = Tenant(principal);
        await authorizer.DemandScope(PlatformPermissions.IntegrationManage, ScopeType.Tenant, tenantId, cancellationToken);

        return Results.Ok(WebhookCatalog.Modules);
    }

}
