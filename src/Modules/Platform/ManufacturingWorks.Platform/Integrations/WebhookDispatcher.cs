using System.Text.Json;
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
    private readonly string _owner = Guid.NewGuid().ToString("N");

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

            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
        }
    }

    private async Task DispatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:platform:webhook_dispatcher",
            token => DispatchLockedAsync(scope.ServiceProvider, database, token),
            cancellationToken);
    }

    private async Task DispatchLockedAsync(
        IServiceProvider services,
        PlatformDbContext database,
        CancellationToken cancellationToken)
    {
        var feeds = services.GetServices<IOutboxFeed>().ToArray();

        if (feeds.Length == 0) return;

        var batches = (await Task.WhenAll(feeds.Select(feed => ReadFeedAsync(feed, cancellationToken))))
            .Where(batch => batch is not null)
            .Select(batch => batch!.Value)
            .ToArray();

        if (batches.Length == 0) return;

        var events = batches
            .SelectMany(batch => batch.Events)
            .GroupBy(item => (item.Module, item.Id))
            .Select(group => group.First())
            .ToArray();

        if (events.Length == 0) return;

        var tenantIds = events.Select(item => item.TenantId).Distinct().ToArray();
        var eventIds = events.Select(item => item.Id).Distinct().ToArray();
        var eventKeys = events
            .Select(item => (item.TenantId, item.Module, item.Id))
            .ToHashSet();

        var subscriptions = await database.WebhookSubscriptions
            .AsNoTracking()
            .Where(subscription => subscription.Active && tenantIds.Contains(subscription.TenantId))
            .ToListAsync(cancellationToken);

        var subscriptionsByTenant = subscriptions
            .GroupBy(subscription => subscription.TenantId)
            .ToDictionary(group => group.Key, group => group.ToArray());

        var existingDeliveries = await database.WebhookDeliveries
            .AsNoTracking()
            .Where(delivery => tenantIds.Contains(delivery.TenantId) && eventIds.Contains(delivery.EventId))
            .Select(delivery => new { delivery.TenantId, delivery.SubscriptionId, delivery.Module, delivery.EventId })
            .ToListAsync(cancellationToken);

        var seen = existingDeliveries
            .Select(delivery => (delivery.SubscriptionId, delivery.Module, delivery.EventId))
            .ToHashSet();

        var deliveredEvents = existingDeliveries
            .Select(delivery => (delivery.TenantId, delivery.Module, delivery.EventId))
            .ToHashSet();

        var marks = await database.WebhookDispatchMarks
            .AsNoTracking()
            .Where(mark => tenantIds.Contains(mark.TenantId) && eventIds.Contains(mark.EventId))
            .ToListAsync(cancellationToken);

        var markByKey = marks
            .Where(mark => eventKeys.Contains((mark.TenantId, mark.Module, mark.EventId)))
            .ToDictionary(mark => (mark.TenantId, mark.Module, mark.EventId));

        var now = DateTimeOffset.UtcNow;
        var leaseSeconds = Math.Max(1, configuration.GetValue<int?>("Platform:OutboxLeaseSeconds") ?? 60);
        var leaseUntil = now.AddSeconds(leaseSeconds);

        await database.OutboxLeases
            .Where(lease => lease.LeaseUntil <= now)
            .ExecuteDeleteAsync(cancellationToken);

        var fresh = events
            .Where(item => !markByKey.ContainsKey((item.TenantId, item.Module, item.Id)))
            .ToArray();

        var claimed = new HashSet<(Guid TenantId, string Module, Guid EventId)>();

        foreach (var item in fresh)
        {
            var affected = await database.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO platform.outbox_leases (tenant_id, module, event_id, owner, leased_at, lease_until)
                 VALUES ({item.TenantId}, {item.Module}, {item.Id}, {_owner}, {now}, {leaseUntil})
                 ON CONFLICT (tenant_id, module, event_id) DO UPDATE
                 SET owner = EXCLUDED.owner, leased_at = EXCLUDED.leased_at, lease_until = EXCLUDED.lease_until
                 WHERE platform.outbox_leases.lease_until <= {now}
                 """,
                cancellationToken);

            if (affected == 1) claimed.Add((item.TenantId, item.Module, item.Id));
        }

        foreach (var item in fresh)
        {
            var key = (item.TenantId, item.Module, item.Id);

            if (!claimed.Contains(key)) continue;

            var mark = await EvaluateAsync(
                database,
                item,
                subscriptionsByTenant,
                seen,
                deliveredEvents,
                now,
                cancellationToken);

            if (mark is null) continue;

            markByKey[key] = mark;
            await ReleaseLeaseAsync(database, item, cancellationToken);
        }

        foreach (var batch in batches)
        {
            var markable = batch.Events
                .Where(item => markByKey.ContainsKey((item.TenantId, item.Module, item.Id)))
                .ToArray();

            if (markable.Length == 0) continue;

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

    private async Task<(IOutboxFeed Feed, IReadOnlyList<OutboxEvent> Events)?> ReadFeedAsync(
        IOutboxFeed feed,
        CancellationToken cancellationToken)
    {
        try
        {
            var pending = await feed.ReadPendingAsync(BatchSize, cancellationToken);

            if (pending.Count == 0) return null;

            return (feed, pending);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Outbox feed {Feed} could not be read.", feed.GetType().Name);
            return null;
        }
    }

    private async Task<WebhookDispatchMark?> EvaluateAsync(
        PlatformDbContext database,
        OutboxEvent item,
        IReadOnlyDictionary<Guid, WebhookSubscription[]> subscriptionsByTenant,
        HashSet<(Guid SubscriptionId, string Module, Guid EventId)> seen,
        HashSet<(Guid TenantId, string Module, Guid EventId)> deliveredEvents,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        try
        {
            var validPayload = IsValidPayload(item.Payload);
            var createdDeliveries = new List<WebhookDelivery>();
            var createdCount = 0;

            if (subscriptionsByTenant.TryGetValue(item.TenantId, out var tenantSubscriptions))
                foreach (var subscription in tenantSubscriptions)
                {
                    if (!WebhookCatalog.Matches(subscription.EventTypes, item.Module, item.Type)) continue;

                    if (!seen.Add((subscription.Id, item.Module, item.Id))) continue;

                    createdCount++;
                    deliveredEvents.Add((item.TenantId, item.Module, item.Id));
                    createdDeliveries.Add(CreateDelivery(item, subscription.Id, now));
                }

            var outcome = !WebhookCatalog.IsKnownForModule(item.Module, item.Type)
                ? WebhookDispatchOutcome.UnknownEvent
                : !validPayload
                    ? WebhookDispatchOutcome.InvalidPayload
                    : createdCount > 0
                        ? WebhookDispatchOutcome.Delivered
                        : deliveredEvents.Contains((item.TenantId, item.Module, item.Id))
                            ? WebhookDispatchOutcome.Existing
                            : WebhookDispatchOutcome.Unmatched;

            var mark = new WebhookDispatchMark
            {
                TenantId = item.TenantId,
                Module = item.Module,
                EventId = item.Id,
                EventType = item.Type,
                Outcome = outcome,
                FailureReason = validPayload ? null : "The event payload is not valid JSON.",
                EvaluatedAt = now
            };

            if (createdDeliveries.Count > 0) database.WebhookDeliveries.AddRange(createdDeliveries);

            database.WebhookDispatchMarks.Add(mark);
            await database.SaveChangesAsync(cancellationToken);

            return mark;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Webhook event {Module}/{EventId} could not be evaluated.",
                item.Module,
                item.Id);
            database.ChangeTracker.Clear();

            try
            {
                var failure = new WebhookDispatchMark
                {
                    TenantId = item.TenantId,
                    Module = item.Module,
                    EventId = item.Id,
                    EventType = item.Type,
                    Outcome = WebhookDispatchOutcome.Failed,
                    FailureReason = WebhookValidation.Truncate(exception.Message, 1000),
                    EvaluatedAt = DateTimeOffset.UtcNow
                };

                database.WebhookDispatchMarks.Add(failure);
                await database.SaveChangesAsync(cancellationToken);
                return failure;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception markException)
            {
                logger.LogWarning(
                    markException,
                    "Webhook event {Module}/{EventId} failure mark could not be stored.",
                    item.Module,
                    item.Id);
                database.ChangeTracker.Clear();
                return null;
            }
        }
    }

    private async Task ReleaseLeaseAsync(
        PlatformDbContext database,
        OutboxEvent item,
        CancellationToken cancellationToken)
    {
        try
        {
            await database.OutboxLeases
                .Where(lease => lease.TenantId == item.TenantId
                                && lease.Module == item.Module
                                && lease.EventId == item.Id
                                && lease.Owner == _owner)
                .ExecuteDeleteAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(
                exception,
                "Outbox lease for {Module}/{EventId} could not be released.",
                item.Module,
                item.Id);
        }
    }

    private static WebhookDelivery CreateDelivery(OutboxEvent item, Guid subscriptionId, DateTimeOffset now)
    {
        return new WebhookDelivery
        {
            Id = Guid.NewGuid(),
            TenantId = item.TenantId,
            SubscriptionId = subscriptionId,
            Module = item.Module,
            EventId = item.Id,
            EventType = item.Type,
            Payload = item.Payload,
            OccurredAt = item.OccurredAt,
            CorrelationId = WebhookValidation.Truncate(item.CorrelationId, 128),
            Status = WebhookDeliveryStatus.Pending,
            Attempts = 0,
            NextAttemptAt = now,
            CreatedAt = now
        };
    }

    private static bool IsValidPayload(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}