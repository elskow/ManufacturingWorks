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
        session.Demand(IntegrationValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(IntegrationValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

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
        session.Demand(IntegrationValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(IntegrationValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var delivery = await database.WebhookDeliveries
            .FirstOrDefaultAsync(x => x.Id == deliveryId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND, "The webhook delivery does not exist.");

        if (delivery.Status != WebhookDeliveryStatus.Failed)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_RETRYABLE,
                $"A delivery in status {delivery.Status} cannot be retried; only failed deliveries retry.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        var subscription = await database.WebhookSubscriptions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == delivery.SubscriptionId && x.TenantId == tenantId, cancellationToken);

        if (subscription is null || !subscription.Active)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_SUBSCRIPTION_INACTIVE,
                "The delivery subscription is inactive.");
        }

        var now = DateTimeOffset.UtcNow;
        var updated = delivery with
        {
            Status = WebhookDeliveryStatus.Pending,
            Attempts = 0,
            NextAttemptAt = now,
            LastAttemptAt = null,
            LastError = null,
            CompletedAt = null
        };

        var entry = database.Entry(delivery);

        entry.Property(x => x.Status).CurrentValue = updated.Status;
        entry.Property(x => x.Attempts).CurrentValue = updated.Attempts;
        entry.Property(x => x.NextAttemptAt).CurrentValue = updated.NextAttemptAt;
        entry.Property(x => x.LastAttemptAt).CurrentValue = updated.LastAttemptAt;
        entry.Property(x => x.LastError).CurrentValue = updated.LastError;
        entry.Property(x => x.CompletedAt).CurrentValue = updated.CompletedAt;

        await database.SaveChangesAsync(cancellationToken);

        return Results.Ok(WebhookDeliveryView.From(updated));
    }

    internal static async Task<IResult> Replay(
        Guid deliveryId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(IntegrationValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(IntegrationValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var delivery = await database.WebhookDeliveries
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == deliveryId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_FOUND, "The webhook delivery does not exist.");

        if (delivery.Status is not (WebhookDeliveryStatus.Succeeded or WebhookDeliveryStatus.Failed))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_NOT_REPLAYABLE,
                $"A delivery in status {delivery.Status} cannot be replayed.",
                new Dictionary<string, string> { ["status"] = delivery.Status });
        }

        if (!WebhookValidation.IsValidJson(delivery.Payload))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_DELIVERY_INVALID,
                "The delivery payload is not valid JSON.",
                new Dictionary<string, string> { ["payload"] = "Valid JSON is required." });
        }

        var subscription = await database.WebhookSubscriptions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == delivery.SubscriptionId && x.TenantId == tenantId, cancellationToken);

        if (subscription is null || !subscription.Active)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_SUBSCRIPTION_INACTIVE,
                "The delivery subscription is inactive.");
        }

        var now = DateTimeOffset.UtcNow;
        var replay = new WebhookDelivery
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SubscriptionId = delivery.SubscriptionId,
            Module = delivery.Module,
            EventId = delivery.EventId,
            EventType = delivery.EventType,
            Payload = delivery.Payload,
            OccurredAt = delivery.OccurredAt,
            CorrelationId = delivery.CorrelationId,
            Status = WebhookDeliveryStatus.Pending,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now,
            ReplayOfDeliveryId = delivery.Id,
            Sandbox = delivery.Sandbox
        };

        database.WebhookDeliveries.Add(replay);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "replayed",
            "WebhookDelivery",
            replay.Id,
            null,
            new
            {
                replayOf = delivery.Id,
                delivery.SubscriptionId,
                delivery.Module,
                delivery.EventId,
                delivery.EventType,
                delivery.Sandbox
            },
            cancellationToken);

        return Results.Created($"/api/v1/webhook-deliveries/{replay.Id}", WebhookDeliveryView.From(replay));
    }
}
