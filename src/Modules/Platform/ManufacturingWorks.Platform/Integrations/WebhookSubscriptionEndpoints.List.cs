using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform.Integrations;

internal static partial class WebhookSubscriptionEndpoints
{
    internal static async Task<IResult> List(
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var tenantId = Tenant(principal);
        await authorizer.DemandScope(WebhookValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var subscriptions = await database.WebhookSubscriptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var counts = await database.WebhookDeliveries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && !x.Sandbox
                && (x.Status == WebhookDeliveryStatus.Pending
                    || x.Status == WebhookDeliveryStatus.Failed))
            .GroupBy(x => new { x.SubscriptionId, x.Status })
            .Select(group => new { group.Key.SubscriptionId, group.Key.Status, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var pending = counts
            .Where(x => x.Status == WebhookDeliveryStatus.Pending)
            .GroupBy(x => x.SubscriptionId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.Count));

        var failed = counts
            .Where(x => x.Status == WebhookDeliveryStatus.Failed)
            .GroupBy(x => x.SubscriptionId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.Count));

        return Results.Ok(subscriptions
            .Select(subscription => WebhookSubscriptionView.From(
                subscription,
                pending.GetValueOrDefault(subscription.Id),
                failed.GetValueOrDefault(subscription.Id)))
            .ToArray());
    }

}
