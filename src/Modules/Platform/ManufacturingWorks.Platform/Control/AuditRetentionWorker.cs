using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Platform.Control;

public sealed class AuditRetentionWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<AuditRetentionWorker> logger) : BackgroundService
{
    private const int BatchSize = 5000;
    private const string SummaryActor = "system:audit-retention";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await PurgeAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Audit retention sweep failed.");
        }

        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));

        while (!stoppingToken.IsCancellationRequested)
        {
            if (!await timer.WaitForNextTickAsync(stoppingToken))
            {
                return;
            }

            try
            {
                await PurgeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Audit retention sweep failed.");
            }
        }
    }

    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        var cutoff = DateTimeOffset.UtcNow.AddYears(-7);
        var heldEntityIds = database.LegalEntities
            .AsNoTracking()
            .Where(x => x.LegalHold)
            .Select(x => x.Id);

        while (!cancellationToken.IsCancellationRequested)
        {
            var batch = await database.AuditRecords
                .AsNoTracking()
                .Where(x => x.OccurredAt < cutoff
                    && (x.LegalEntityId == null || !heldEntityIds.Contains(x.LegalEntityId.Value)))
                .OrderBy(x => x.OccurredAt)
                .Take(BatchSize)
                .Select(x => new { x.Id, x.TenantId })
                .ToListAsync(cancellationToken);

            if (batch.Count == 0)
            {
                return;
            }

            var ids = batch.Select(x => x.Id).ToArray();
            await database.AuditRecords
                .Where(x => ids.Contains(x.Id))
                .ExecuteDeleteAsync(cancellationToken);

            var now = DateTimeOffset.UtcNow;

            foreach (var group in batch.GroupBy(x => x.TenantId))
            {
                database.AuditRecords.Add(new AuditRecord
                {
                    Id = Guid.NewGuid(),
                    TenantId = group.Key,
                    LegalEntityId = null,
                    ActorUserId = null,
                    Actor = SummaryActor,
                    ScopeType = group.Key is null ? "platform" : "tenant",
                    ScopeId = group.Key,
                    Action = "audit.retention.purge",
                    EntityType = "AuditRecord",
                    EntityId = Guid.NewGuid(),
                    BeforeJson = null,
                    AfterJson = JsonSerializer.Serialize(new { purgedCount = group.Count(), cutoff }),
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    OccurredAt = now,
                });
            }

            await database.SaveChangesAsync(cancellationToken);

            logger.LogInformation(
                "Audit retention purged {Count} record(s) older than {Cutoff}.",
                batch.Count,
                cutoff);

            if (batch.Count < BatchSize)
            {
                return;
            }
        }
    }
}
