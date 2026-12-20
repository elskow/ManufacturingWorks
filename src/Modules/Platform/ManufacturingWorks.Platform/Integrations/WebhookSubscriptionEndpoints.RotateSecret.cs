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
    internal static async Task<IResult> RotateSecret(
        Guid webhookId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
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

        var secret = WebhookValidation.NewSecret();
        var updated = subscription with
        {
            Secret = secret,
            Version = subscription.Version + 1,
            UpdatedAt = DateTimeOffset.UtcNow,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var subscriptionEntry = database.Entry(subscription);

        subscriptionEntry.Property(x => x.Secret).CurrentValue = updated.Secret;
        subscriptionEntry.Property(x => x.Version).CurrentValue = updated.Version;
        subscriptionEntry.Property(x => x.UpdatedAt).CurrentValue = updated.UpdatedAt;

        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "secret-rotated",
            "WebhookSubscription",
            subscription.Id,
            new { subscription.Version },
            new { updated.Version },
            cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(new WebhookSecretView(secret));
    }

}
