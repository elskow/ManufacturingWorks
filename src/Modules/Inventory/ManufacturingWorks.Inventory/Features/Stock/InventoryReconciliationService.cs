using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ManufacturingWorks.Inventory;

public sealed class InventoryReconciliationService(
    IServiceScopeFactory scopeFactory,
    ILogger<InventoryReconciliationService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));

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
                logger.LogError(exception, "Inventory reconciliation sweep failed.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken)) return;
        }
    }

    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var reader = scope.ServiceProvider.GetRequiredService<StockReconciliationReader>();

        await AdvisoryLocks.TryRunExclusiveAsync(
            database.Database,
            "worker:inventory:reconciliation",
            token => ReconcileAsync(database, reader, token),
            cancellationToken);
    }

    private async Task ReconcileAsync(
        InventoryDbContext database,
        StockReconciliationReader reader,
        CancellationToken cancellationToken)
    {
        var scopes = await database.StockLedgerEntries
            .AsNoTracking()
            .Select(x => new { x.TenantId, x.LegalEntityId })
            .Union(database.StockBalances
                .AsNoTracking()
                .Select(x => new { x.TenantId, x.LegalEntityId }))
            .Union(database.StockValuations
                .AsNoTracking()
                .Select(x => new { x.TenantId, x.LegalEntityId }))
            .Union(database.InventoryCostLayers
                .AsNoTracking()
                .Select(x => new { x.TenantId, x.LegalEntityId }))
            .ToListAsync(cancellationToken);

        foreach (var item in scopes)
            try
            {
                var result = await reader.Read(item.TenantId, item.LegalEntityId, null, cancellationToken);

                foreach (var row in result.Balances.Where(x => !x.Matches))
                    logger.LogWarning(
                        "INVENTORY_LEDGER_PROJECTION_MISMATCH tenant {TenantId} legal entity {LegalEntityId} item {ItemId} warehouse {WarehouseId} location {StorageLocationId} lot {LotId} serial {SerialId} status {StockStatus} ledger quantity {LedgerQuantity} balance quantity {BalanceQuantity} ledger value {LedgerValue} balance value {BalanceValue}",
                        item.TenantId,
                        item.LegalEntityId,
                        row.ItemId,
                        row.WarehouseId,
                        row.StorageLocationId,
                        row.LotId,
                        row.SerialId,
                        row.StockStatus,
                        row.LedgerQuantity.Value,
                        row.BalanceQuantity.Value,
                        row.LedgerValue.Amount,
                        row.BalanceValue.Amount);

                foreach (var row in result.Valuations.Where(x => !x.Matches))
                    logger.LogWarning(
                        "INVENTORY_LEDGER_PROJECTION_MISMATCH tenant {TenantId} legal entity {LegalEntityId} item {ItemId} ledger valuation quantity {LedgerQuantity} valuation quantity {ValuationQuantity} ledger valuation value {LedgerValue} valuation value {ValuationValue}",
                        item.TenantId,
                        item.LegalEntityId,
                        row.ItemId,
                        row.LedgerQuantity.Value,
                        row.ValuationQuantity.Value,
                        row.LedgerValue.Amount,
                        row.ValuationValue.Amount);

                foreach (var row in result.Layers.Where(x => !x.Matches))
                    logger.LogWarning(
                        "INVENTORY_COST_LAYER_MISMATCH tenant {TenantId} legal entity {LegalEntityId} item {ItemId} layer quantity {LayerQuantity} valuation quantity {ValuationQuantity} layer value {LayerValue} valuation value {ValuationValue}",
                        item.TenantId,
                        item.LegalEntityId,
                        row.ItemId,
                        row.LayerQuantity.Value,
                        row.ValuationQuantity.Value,
                        row.LayerValue.Amount,
                        row.ValuationValue.Amount);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                logger.LogError(
                    exception,
                    "Inventory reconciliation failed for tenant {TenantId} legal entity {LegalEntityId}.",
                    item.TenantId,
                    item.LegalEntityId);
            }
    }
}