using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal static class WebhookDeliveryEndpoints
{
    internal static async Task<IResult> List(
        Guid webhookId,
        HttpRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(WebhookValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(WebhookValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var exists = await database.WebhookSubscriptions
            .AsNoTracking()
            .AnyAsync(x => x.Id == webhookId && x.TenantId == tenantId, cancellationToken);

        if (!exists)
        {
            throw new Rejection(RejectionCodes.PLATFORM_WEBHOOK_NOT_FOUND, "The webhook subscription does not exist.");
        }

        var limit = request.Limit();
        var status = request.Query["status"].ToString().Trim();

        if (status.Length > 0 && !WebhookDeliveryStatus.IsKnown(status))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_STATUS_INVALID,
                "The delivery status is pending, succeeded, or failed.",
                new Dictionary<string, string> { ["status"] = "pending, succeeded, or failed." });
        }

        var query = database.WebhookDeliveries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.SubscriptionId == webhookId);

        if (status.Length > 0)
        {
            query = query.Where(x => x.Status == status);
        }

        var deliveries = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return Results.Ok(deliveries.Select(WebhookDeliveryView.From).ToArray());
    }

    internal static async Task<IResult> Retry(
        Guid deliveryId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(WebhookValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(WebhookValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var delivery = await database.WebhookDeliveries
            .FirstOrDefaultAsync(x => x.Id == deliveryId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND, "The webhook delivery does not exist.");

        var updated = delivery with
        {
            Status = WebhookDeliveryStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow,
            CompletedAt = null,
        };

        var entry = database.Entry(delivery);

        entry.Property(x => x.Status).CurrentValue = updated.Status;
        entry.Property(x => x.NextAttemptAt).CurrentValue = updated.NextAttemptAt;
        entry.Property(x => x.CompletedAt).CurrentValue = updated.CompletedAt;

        await database.SaveChangesAsync(cancellationToken);

        return Results.Ok(WebhookDeliveryView.From(updated));
    }
}
