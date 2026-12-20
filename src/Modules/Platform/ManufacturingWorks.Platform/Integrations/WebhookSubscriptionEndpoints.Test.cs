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
    internal static async Task<IResult> Test(
        Guid webhookId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        WebhookSender sender,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(WebhookValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(WebhookValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var subscription = await database.WebhookSubscriptions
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
            EventType = "WebhookTest",
            Payload = JsonSerializer.Serialize(new { subscriptionId = subscription.Id, test = true }),
            OccurredAt = now,
            CorrelationId = http.TraceIdentifier,
            Status = WebhookDeliveryStatus.Pending,
            Attempts = 0,
            NextAttemptAt = now.AddMinutes(5),
            CreatedAt = now,
        };

        database.WebhookDeliveries.Add(delivery);
        await database.SaveChangesAsync(cancellationToken);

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
            CompletedAt = attemptedAt,
        };

        database.Entry(delivery).CurrentValues.SetValues(completed);

        var subscriptionEntry = database.Entry(subscription);
        subscriptionEntry.Property(x => x.LastSuccessAt).CurrentValue =
            outcome.Success ? attemptedAt : subscription.LastSuccessAt;
        subscriptionEntry.Property(x => x.LastFailureAt).CurrentValue =
            outcome.Success ? subscription.LastFailureAt : attemptedAt;

        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "test-sent",
            "WebhookDelivery",
            delivery.Id,
            null,
            new
            {
                subscriptionId = subscription.Id,
                success = outcome.Success,
                outcome.ResponseStatus,
            },
            cancellationToken);

        await database.SaveChangesAsync(cancellationToken);

        return Results.Ok(new WebhookTestView(
            delivery.Id,
            outcome.Success,
            outcome.ResponseStatus,
            outcome.Success ? null : WebhookValidation.Truncate(outcome.Error, 1000)));
    }

}
