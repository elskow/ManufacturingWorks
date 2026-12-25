using System.Security.Claims;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal static partial class WebhookSubscriptionEndpoints
{
    internal static async Task<IResult> Sandbox(
        Guid webhookId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        WebhookSender sender,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(PlatformPermissions.IntegrationManage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(PlatformPermissions.IntegrationManage, ScopeType.Tenant, tenantId, cancellationToken);

        var subscription = await database.WebhookSubscriptions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == webhookId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_WEBHOOK_NOT_FOUND, "The webhook subscription does not exist.");

        var now = DateTimeOffset.UtcNow;
        var delivery = new WebhookDelivery
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            SubscriptionId = subscription.Id,
            Module = "Platform",
            EventId = Guid.NewGuid(),
            EventType = "Platform:WebhookSandbox",
            Payload = JsonSerializer.Serialize(new { subscriptionId = subscription.Id, sandbox = true }),
            OccurredAt = now,
            CorrelationId = http.TraceIdentifier,
            Status = WebhookDeliveryStatus.Pending,
            Attempts = 0,
            NextAttemptAt = null,
            CreatedAt = now,
            Sandbox = true
        };

        var outcome = await sender.SendAsync(subscription, delivery, cancellationToken);
        var attemptedAt = DateTimeOffset.UtcNow;
        var completed = delivery with
        {
            Status = outcome.Success ? WebhookDeliveryStatus.Succeeded : WebhookDeliveryStatus.Failed,
            Attempts = 1,
            LastAttemptAt = attemptedAt,
            ResponseStatus = outcome.ResponseStatus,
            LastError = outcome.Success ? null : WebhookValidation.Truncate(outcome.Error, 1000),
            NextAttemptAt = null,
            CompletedAt = attemptedAt
        };

        database.WebhookDeliveries.Add(completed);
        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "sandbox-sent",
            "WebhookDelivery",
            completed.Id,
            null,
            new
            {
                subscriptionId = subscription.Id,
                success = outcome.Success,
                outcome.ResponseStatus,
                sandbox = true
            },
            cancellationToken);

        return Results.Ok(new WebhookTestView(
            completed.Id,
            outcome.Success,
            outcome.ResponseStatus,
            outcome.Success ? null : WebhookValidation.Truncate(outcome.Error, 1000)));
    }
}
