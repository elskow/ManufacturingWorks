using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Accounting;

internal sealed class ControlReconciliationWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<ControlReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Control reconciliation sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();
        var legalEntities = scope.ServiceProvider.GetRequiredService<ILegalEntityDirectory>();
        var closeService = scope.ServiceProvider.GetRequiredService<PeriodCloseService>();

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:accounting:control_reconciliation",
            token => ReconcileAsync(database, legalEntities, closeService, token),
            cancellationToken);
    }

    private async Task ReconcileAsync(
        AccountingDbContext database,
        ILegalEntityDirectory legalEntities,
        PeriodCloseService closeService,
        CancellationToken cancellationToken)
    {
        var openPeriods = await database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.Status == "open")
            .OrderBy(x => x.TenantId)
            .ThenBy(x => x.LegalEntityId)
            .ThenBy(x => x.Year)
            .ThenBy(x => x.Month)
            .ToListAsync(cancellationToken);

        foreach (var period in openPeriods)
            try
            {
                var entity = await legalEntities.GetForTenant(period.TenantId, period.LegalEntityId, cancellationToken);
                var report = await closeService.ReconcileAsync(period.TenantId, entity, period, cancellationToken);
                var evaluation = closeService.BuildChecklist(period, report);

                await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
                await closeService.RecordControlDiscrepanciesAsync(
                    period,
                    evaluation,
                    Guid.Empty,
                    Guid.NewGuid().ToString("N"),
                    DateTimeOffset.UtcNow,
                    cancellationToken);
                await Subledger.SaveAndCommitAsync(database, transaction, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                database.ChangeTracker.Clear();
                logger.LogWarning(
                    exception,
                    "Control reconciliation failed for legal entity {LegalEntityId} period {Year}-{Month:D2}.",
                    period.LegalEntityId,
                    period.Year,
                    period.Month);
            }
    }
}