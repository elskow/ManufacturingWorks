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
    internal static async Task<IResult> Create(
        WebhookSubscriptionCreateRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IHostEnvironment environment,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(WebhookValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(WebhookValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var name = WebhookValidation.Name(request.Name);
        var url = WebhookValidation.Url(request.Url, environment.IsDevelopment());
        var eventTypes = WebhookValidation.EventTypes(request.EventTypes);

        var now = DateTimeOffset.UtcNow;
        var subscription = new WebhookSubscription
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Name = name,
            Url = url,
            Secret = WebhookValidation.NewSecret(),
            EventTypes = eventTypes,
            Active = request.Active ?? true,
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        await database.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"webhook-subscriptions:{tenantId:N}"}, 0))",
            cancellationToken);

        var existing = await database.WebhookSubscriptions
            .CountAsync(x => x.TenantId == tenantId, cancellationToken);

        if (existing >= WebhookValidation.MaxSubscriptions)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_LIMIT_REACHED,
                $"A tenant may have at most {WebhookValidation.MaxSubscriptions} webhook subscriptions.",
                new Dictionary<string, string> { ["subscriptions"] = WebhookValidation.MaxSubscriptions.ToString() });
        }

        database.WebhookSubscriptions.Add(subscription);
        await database.SaveChangesAsync(cancellationToken);

        await TenancySupport.AuditAsync(
            database,
            http,
            tenantId,
            null,
            session.UserId,
            "tenant",
            tenantId,
            "created",
            "WebhookSubscription",
            subscription.Id,
            null,
            new { subscription.Name, subscription.Url, subscription.EventTypes, subscription.Active },
            cancellationToken);

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(subscription.Version);

        return Results.Created(
            $"/api/v1/webhooks/{subscription.Id}",
            new WebhookCreatedView(WebhookSubscriptionView.From(subscription, 0, 0), subscription.Secret));
    }

}
