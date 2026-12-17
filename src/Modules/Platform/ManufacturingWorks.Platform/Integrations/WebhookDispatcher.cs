using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Integrations;

public sealed class WebhookDispatcher(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<WebhookDispatcher> logger) : BackgroundService
{
    private const int BatchSize = 200;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Platform:WebhookDispatchSeconds") ?? 10);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Webhook dispatch sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }
        }
    }

    private async Task DispatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var feeds = scope.ServiceProvider.GetServices<IOutboxFeed>().ToArray();

        if (feeds.Length == 0)
        {
            return;
        }

        var batches = new List<(IOutboxFeed Feed, IReadOnlyList<OutboxEvent> Events)>();

        foreach (var feed in feeds)
        {
            try
            {
                var pending = await feed.ReadPendingAsync(BatchSize, cancellationToken);

                if (pending.Count > 0)
                {
                    batches.Add((feed, pending));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Outbox feed {Feed} could not be read.", feed.GetType().Name);
            }
        }

        if (batches.Count == 0)
        {
            return;
        }

        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var events = batches
            .SelectMany(batch => batch.Events)
            .GroupBy(item => (item.Module, item.Id))
            .Select(group => group.First())
            .ToArray();
        var tenantIds = events.Select(item => item.TenantId).Distinct().ToArray();

        var subscriptions = await database.WebhookSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.Active && tenantIds.Contains(subscription.TenantId))
            .ToListAsync(cancellationToken);

        var subscriptionsByTenant = subscriptions
            .GroupBy(subscription => subscription.TenantId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        var eventIds = events.Select(item => item.Id).Distinct().ToArray();
        var existing = await database.WebhookDeliveries
            .AsNoTracking()
            .Where(delivery => tenantIds.Contains(delivery.TenantId) && eventIds.Contains(delivery.EventId))
            .Select(delivery => new { delivery.SubscriptionId, delivery.Module, delivery.EventId })
            .ToListAsync(cancellationToken);

        var seen = existing
            .Select(delivery => (delivery.SubscriptionId, delivery.Module, delivery.EventId))
            .ToHashSet();

        var now = DateTimeOffset.UtcNow;
        var created = new List<WebhookDelivery>();

        foreach (var item in events)
        {
            if (!subscriptionsByTenant.TryGetValue(item.TenantId, out var tenantSubscriptions))
            {
                continue;
            }

            foreach (var subscription in tenantSubscriptions)
            {
                if (!Matches(subscription, item.Type) || !seen.Add((subscription.Id, item.Module, item.Id)))
                {
                    continue;
                }

                created.Add(new WebhookDelivery
                {
                    Id = Guid.NewGuid(),
                    TenantId = item.TenantId,
                    SubscriptionId = subscription.Id,
                    Module = item.Module,
                    EventId = item.Id,
                    EventType = item.Type,
                    Payload = item.Payload,
                    OccurredAt = item.OccurredAt,
                    CorrelationId = WebhookValidation.Truncate(item.CorrelationId, 128),
                    Status = WebhookDeliveryStatus.Pending,
                    Attempts = 0,
                    NextAttemptAt = now,
                    CreatedAt = now,
                });
            }
        }

        if (created.Count > 0)
        {
            database.WebhookDeliveries.AddRange(created);
            await database.SaveChangesAsync(cancellationToken);
        }

        foreach (var batch in batches)
        {
            try
            {
                await batch.Feed.MarkDispatchedAsync(batch.Events, now, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Outbox feed {Feed} could not be marked dispatched.",
                    batch.Feed.GetType().Name);
            }
        }
    }

    private static bool Matches(WebhookSubscription subscription, string type) =>
        subscription.EventTypes.Contains(WebhookCatalog.Wildcard, StringComparer.Ordinal)
        || subscription.EventTypes.Contains(type, StringComparer.Ordinal);
}
