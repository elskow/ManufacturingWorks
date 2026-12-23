using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Integrations;

public sealed class WebhookDeliveryWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<WebhookDeliveryWorker> logger) : BackgroundService
{
    private const int BatchSize = 20;

    private static readonly TimeSpan[] Backoff =
    [
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15),
        TimeSpan.FromHours(1),
        TimeSpan.FromHours(6),
        TimeSpan.FromHours(12),
        TimeSpan.FromHours(24),
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(configuration.GetValue<int?>("Platform:WebhookDeliverySeconds") ?? 10);

        using var timer = new PeriodicTimer(interval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DeliverAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Webhook delivery sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }
        }
    }

    private async Task DeliverAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<WebhookSender>();
        var maxAttempts = Math.Max(1, configuration.GetValue<int?>("Platform:WebhookMaxAttempts") ?? 8);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var due = await database.WebhookDeliveries
            .FromSqlInterpolated(
                $"""
                SELECT * FROM platform.webhook_deliveries
                WHERE status = {WebhookDeliveryStatus.Pending} AND next_attempt_at IS NOT NULL AND next_attempt_at <= {now}
                ORDER BY next_attempt_at
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        if (due.Count == 0)
        {
            return;
        }

        var subscriptionIds = due.Select(delivery => delivery.SubscriptionId).Distinct().ToArray();

        var subscriptions = await database.WebhookSubscriptions
            .Where(subscription => subscriptionIds.Contains(subscription.Id))
            .ToDictionaryAsync(subscription => subscription.Id, cancellationToken);

        var latestSubscriptions = new Dictionary<Guid, WebhookSubscription>(subscriptions);

        foreach (var delivery in due)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                if (!subscriptions.TryGetValue(delivery.SubscriptionId, out var subscription)
                    || subscription.TenantId != delivery.TenantId)
                {
                    await CancelAsync(database, delivery, "The subscription no longer exists.", cancellationToken);
                    continue;
                }

                if (!subscription.Active)
                {
                    await CancelAsync(database, delivery, "The subscription is inactive.", cancellationToken);
                    continue;
                }

                WebhookSendResult outcome;

                try
                {
                    outcome = await sender.SendAsync(subscription, delivery, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    outcome = new WebhookSendResult(false, null, exception.Message);
                }

                var attemptedAt = DateTimeOffset.UtcNow;
                var attempts = delivery.Attempts + 1;
                var terminal = outcome.Success || !outcome.Retryable || attempts >= maxAttempts;

                var updated = delivery with
                {
                    Status = outcome.Success
                        ? WebhookDeliveryStatus.Succeeded
                        : terminal
                            ? WebhookDeliveryStatus.Failed
                            : WebhookDeliveryStatus.Pending,
                    Attempts = attempts,
                    LastAttemptAt = attemptedAt,
                    ResponseStatus = outcome.ResponseStatus,
                    LastError = outcome.Success ? null : WebhookValidation.Truncate(outcome.Error, 1000),
                    NextAttemptAt = terminal ? null : attemptedAt + Backoff[Math.Min(attempts - 1, Backoff.Length - 1)],
                    CompletedAt = terminal ? attemptedAt : null,
                };

                var deliveryEntry = database.Entry(delivery);

                deliveryEntry.Property(x => x.Status).CurrentValue = updated.Status;
                deliveryEntry.Property(x => x.Attempts).CurrentValue = updated.Attempts;
                deliveryEntry.Property(x => x.LastAttemptAt).CurrentValue = updated.LastAttemptAt;
                deliveryEntry.Property(x => x.ResponseStatus).CurrentValue = updated.ResponseStatus;
                deliveryEntry.Property(x => x.LastError).CurrentValue = updated.LastError;
                deliveryEntry.Property(x => x.NextAttemptAt).CurrentValue = updated.NextAttemptAt;
                deliveryEntry.Property(x => x.CompletedAt).CurrentValue = updated.CompletedAt;

                if (!delivery.Sandbox)
                {
                    var currentSubscription = latestSubscriptions[subscription.Id];
                    var lastSuccessAt = outcome.Success ? attemptedAt : currentSubscription.LastSuccessAt;
                    var lastFailureAt = outcome.Success ? currentSubscription.LastFailureAt : attemptedAt;
                    var entry = database.Entry(subscription);

                    entry.Property(x => x.LastSuccessAt).CurrentValue = lastSuccessAt;
                    entry.Property(x => x.LastFailureAt).CurrentValue = lastFailureAt;

                    latestSubscriptions[subscription.Id] = currentSubscription with
                    {
                        LastSuccessAt = lastSuccessAt,
                        LastFailureAt = lastFailureAt,
                    };
                }

                await database.SaveChangesAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Webhook delivery {DeliveryId} could not be processed.", delivery.Id);
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task CancelAsync(
        PlatformDbContext database,
        WebhookDelivery delivery,
        string reason,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var updated = delivery with
        {
            Status = WebhookDeliveryStatus.Failed,
            LastError = reason,
            NextAttemptAt = null,
            CompletedAt = now,
        };

        var entry = database.Entry(delivery);

        entry.Property(x => x.Status).CurrentValue = updated.Status;
        entry.Property(x => x.LastError).CurrentValue = updated.LastError;
        entry.Property(x => x.NextAttemptAt).CurrentValue = updated.NextAttemptAt;
        entry.Property(x => x.CompletedAt).CurrentValue = updated.CompletedAt;

        await database.SaveChangesAsync(cancellationToken);
    }
}
