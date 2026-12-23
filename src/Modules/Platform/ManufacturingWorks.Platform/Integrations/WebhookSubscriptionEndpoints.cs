using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform.Integrations;

public sealed record WebhookSubscriptionCreateRequest(
    string? Name,
    string? Url,
    string[]? EventTypes,
    bool? Active);

public sealed record WebhookSubscriptionPatchRequest(
    string? Name,
    string? Url,
    string[]? EventTypes,
    bool? Active);

internal static partial class WebhookSubscriptionEndpoints
{
    private static async Task<WebhookSubscriptionView> ViewAsync(
        PlatformDbContext database,
        WebhookSubscription subscription,
        CancellationToken cancellationToken)
    {
        var counts = await database.WebhookDeliveries
            .AsNoTracking()
            .Where(x => x.TenantId == subscription.TenantId && x.SubscriptionId == subscription.Id && !x.Sandbox)
            .GroupBy(x => x.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        var pending = counts
            .Where(x => x.Status == WebhookDeliveryStatus.Pending)
            .Sum(x => x.Count);
        var failed = counts
            .Where(x => x.Status == WebhookDeliveryStatus.Failed)
            .Sum(x => x.Count);

        return WebhookSubscriptionView.From(subscription, pending, failed);
    }

    private static Guid Tenant(ClaimsPrincipal principal)
    {
        var session = principal.Session();
        session.Demand(WebhookValidation.Manage);

        return session.RequiredTenantId;
    }
}
