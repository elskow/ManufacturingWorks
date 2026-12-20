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

        var eventKeys = events
            .Select(item => (item.TenantId, item.Module, item.Id))
            .ToHashSet();
        var existingMarks = await database.WebhookDispatchMarks
            .AsNoTracking()
            .Where(mark => tenantIds.Contains(mark.TenantId) && eventIds.Contains(mark.EventId))
            .Select(mark => new { mark.TenantId, mark.Module, mark.EventId })
            .ToListAsync(cancellationToken);
        var evaluated = existingMarks
            .Select(mark => (mark.TenantId, mark.Module, mark.EventId))
            .Where(key => eventKeys.Contains(key))
            .ToHashSet();

        var deliveredEvents = existing
            .Select(delivery => (delivery.Module, delivery.EventId))
            .ToHashSet();
        var created = new List<WebhookDelivery>();
        var fresh = new List<OutboxEvent>();

        foreach (var item in events)
        {
            if (evaluated.Contains((item.TenantId, item.Module, item.Id)))
            {
                continue;
            }

            fresh.Add(item);

            if (!subscriptionsByTenant.TryGetValue(item.TenantId, out var tenantSubscriptions))
            {
                continue;
            }

            foreach (var subscription in tenantSubscriptions)
            {
                if (!WebhookCatalog.Matches(subscription.EventTypes, item.Module, item.Type)
                    || !seen.Add((subscription.Id, item.Module, item.Id)))
                {
                    continue;
                }

                deliveredEvents.Add((item.Module, item.Id));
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

        var marks = fresh
            .Select(item => new WebhookDispatchMark
            {
                TenantId = item.TenantId,
                Module = item.Module,
                EventId = item.Id,
                EventType = item.Type,
                EvaluatedAt = now,
            })
            .ToArray();

        if (created.Count > 0 || marks.Length > 0)
        {
            database.WebhookDeliveries.AddRange(created);
            database.WebhookDispatchMarks.AddRange(marks);
            await database.SaveChangesAsync(cancellationToken);
        }

        foreach (var batch in batches)
        {
            var markable = batch.Events
                .Where(item => deliveredEvents.Contains((item.Module, item.Id))
                    || !WebhookCatalog.IsKnownForModule(item.Module, item.Type))
                .ToArray();

            if (markable.Length == 0)
            {
                continue;
            }

            try
            {
                await batch.Feed.MarkDispatchedAsync(markable, now, cancellationToken);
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
}
