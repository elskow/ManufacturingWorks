using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace ManufacturingWorks.Platform.Integrations;

internal static partial class WebhookSubscriptionEndpoints
{
    internal static async Task<IResult> Patch(
        Guid webhookId,
        WebhookSubscriptionPatchRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IHostEnvironment environment,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(PlatformPermissions.IntegrationManage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(PlatformPermissions.IntegrationManage, ScopeType.Tenant, tenantId, cancellationToken);

        var subscription = await database.WebhookSubscriptions
            .FirstOrDefaultAsync(x => x.Id == webhookId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_WEBHOOK_NOT_FOUND, "The webhook subscription does not exist.");

        var version = http.Request.RequireVersion(subscription.Version);

        var name = request.Name is null ? subscription.Name : WebhookValidation.Name(request.Name);
        var url = request.Url is null
            ? subscription.Url
            : WebhookValidation.Url(request.Url, environment.IsDevelopment());
        var eventTypes = request.EventTypes is null
            ? subscription.EventTypes
            : WebhookValidation.EventTypes(request.EventTypes);
        var active = request.Active ?? subscription.Active;

        if (name == subscription.Name
            && url == subscription.Url
            && active == subscription.Active
            && eventTypes.SequenceEqual(subscription.EventTypes, StringComparer.Ordinal))
        {
            http.SetVersionHeader(subscription.Version);

            return Results.Ok(await ViewAsync(database, subscription, cancellationToken));
        }

        var updated = subscription with
        {
            Name = name,
            Url = url,
            EventTypes = eventTypes,
            Active = active,
            Version = version + 1,
            UpdatedAt = DateTimeOffset.UtcNow
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var entry = database.Entry(subscription);

        entry.Property(x => x.Name).CurrentValue = updated.Name;
        entry.Property(x => x.Url).CurrentValue = updated.Url;
        entry.Property(x => x.EventTypes).CurrentValue = updated.EventTypes;
        entry.Property(x => x.Active).CurrentValue = updated.Active;
        entry.Property(x => x.Version).CurrentValue = updated.Version;
        entry.Property(x => x.UpdatedAt).CurrentValue = updated.UpdatedAt;

        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "updated",
            "WebhookSubscription",
            subscription.Id,
            new
            {
                subscription.Name,
                subscription.Url,
                subscription.EventTypes,
                subscription.Active,
                subscription.Version
            },
            new { updated.Name, updated.Url, updated.EventTypes, updated.Active, updated.Version },
            cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(await ViewAsync(database, updated, cancellationToken));
    }

}
