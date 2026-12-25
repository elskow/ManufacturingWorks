using System.Text.Json;
using ManufacturingWorks.SharedKernel;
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
            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;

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

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:platform:audit_retention",
            token => PurgeTenantsAsync(database, token),
            cancellationToken);
    }

    private async Task PurgeTenantsAsync(PlatformDbContext database, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var retentionByTenant = await database.TenantSettings
            .AsNoTracking()
            .Select(x => new { x.TenantId, x.AuditRetentionYears })
            .ToDictionaryAsync(x => x.TenantId, x => x.AuditRetentionYears, cancellationToken);
        var tenantIds = await database.AuditRecords
            .AsNoTracking()
            .Select(x => x.TenantId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var tenantId in tenantIds)
        {
            if (cancellationToken.IsCancellationRequested) return;

            var years = tenantId is { } id && retentionByTenant.TryGetValue(id, out var configured)
                ? configured
                : TenantSettings.DefaultAuditRetentionYears;
            var cutoff = now.AddYears(-years);
            var heldEntityIds = tenantId is { } entityTenantId
                ? await database.LegalEntities
                    .AsNoTracking()
                    .Where(x => x.TenantId == entityTenantId && x.LegalHold)
                    .Select(x => x.Id)
                    .ToListAsync(cancellationToken)
                : [];

            while (!cancellationToken.IsCancellationRequested)
            {
                var query = database.AuditRecords
                    .AsNoTracking()
                    .Where(x => x.TenantId == tenantId && x.OccurredAt < cutoff);

                if (heldEntityIds.Count > 0)
                    query = query.Where(x => x.LegalEntityId == null || !heldEntityIds.Contains(x.LegalEntityId.Value));

                var batch = await query
                    .OrderBy(x => x.OccurredAt)
                    .Take(BatchSize)
                    .Select(x => new { x.Id, x.TenantId })
                    .ToListAsync(cancellationToken);

                if (batch.Count == 0) break;

                var ids = batch.Select(x => x.Id).ToArray();
                await database.AuditRecords
                    .Where(x => ids.Contains(x.Id))
                    .ExecuteDeleteAsync(cancellationToken);

                foreach (var group in batch.GroupBy(x => x.TenantId))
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
                        OccurredAt = now
                    });

                await database.SaveChangesAsync(cancellationToken);

                logger.LogInformation(
                    "Audit retention purged {Count} record(s) older than {Cutoff} for tenant {TenantId}.",
                    batch.Count,
                    cutoff,
                    tenantId);

                if (batch.Count < BatchSize) break;
            }
        }
    }
}