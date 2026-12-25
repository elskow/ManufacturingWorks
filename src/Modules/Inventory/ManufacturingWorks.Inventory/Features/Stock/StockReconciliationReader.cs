using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal sealed class StockReconciliationReader(
    InventoryDbContext database,
    ILegalEntityDirectory legalEntities,
    IItemCatalog items)
{
    internal async Task<StockReconciliationView> Read(
        Guid tenantId,
        Guid legalEntityId,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var entity = await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);
        var ledgerQuery = database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId);

        if (itemId is { } filterItem)
        {
            ledgerQuery = ledgerQuery.Where(x => x.ItemId == filterItem);
        }

        var ledgerRows = await ledgerQuery
            .GroupBy(x => new
            {
                x.ItemId,
                x.WarehouseId,
                x.StorageLocationId,
                x.LotId,
                x.SerialId,
                x.StockStatus,
                x.Ownership,
                x.OwnerPartyId
            })
            .Select(group => new
            {
                group.Key.ItemId,
                group.Key.WarehouseId,
                group.Key.StorageLocationId,
                group.Key.LotId,
                group.Key.SerialId,
                group.Key.StockStatus,
                group.Key.Ownership,
                group.Key.OwnerPartyId,
                Quantity = group.Sum(x => x.Quantity),
                Value = group.Sum(x => x.Value)
            })
            .ToListAsync(cancellationToken);
        var valuationLedgerQuery = database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.StockStatus != StockStatuses.InTransit
                && x.StockStatus != StockStatuses.Scrap);

        if (itemId is { } valuationFilterItem)
        {
            valuationLedgerQuery = valuationLedgerQuery.Where(x => x.ItemId == valuationFilterItem);
        }

        var ledgerValuations = await valuationLedgerQuery
            .GroupBy(x => new { x.ItemId, x.Ownership, x.OwnerPartyId })
            .Select(group => new
            {
                group.Key.ItemId,
                group.Key.Ownership,
                group.Key.OwnerPartyId,
                Quantity = group.Sum(x => x.Quantity),
                Value = group.Sum(x => x.Value)
            })
            .ToListAsync(cancellationToken);
        var balanceQuery = database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId);

        if (itemId is { } balanceFilterItem)
        {
            balanceQuery = balanceQuery.Where(x => x.ItemId == balanceFilterItem);
        }

        var balances = await balanceQuery.ToListAsync(cancellationToken);
        var valuationQuery = database.StockValuations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId);

        if (itemId is { } valuationItemFilter)
        {
            valuationQuery = valuationQuery.Where(x => x.ItemId == valuationItemFilter);
        }

        var stockValuations = await valuationQuery.ToListAsync(cancellationToken);
        var useFifo = InventoryValuationMethods.IsFifo(await InventorySettingLookup.ValuationMethodAsync(
            database,
            tenantId,
            legalEntityId,
            cancellationToken));
        var layerQuery = database.InventoryCostLayers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId);

        if (itemId is { } layerItemFilter)
        {
            layerQuery = layerQuery.Where(x => x.ItemId == layerItemFilter);
        }

        if (!useFifo)
        {
            layerQuery = layerQuery.Where(x => x.RemainingQuantity > 0 || x.RemainingValue > 0);
        }

        var layerAggregates = await layerQuery
            .GroupBy(x => new { x.ItemId, x.Ownership, x.OwnerPartyId })
            .Select(group => new
            {
                group.Key.ItemId,
                group.Key.Ownership,
                group.Key.OwnerPartyId,
                Quantity = group.Sum(x => x.RemainingQuantity),
                Value = group.Sum(x => x.RemainingValue)
            })
            .ToListAsync(cancellationToken);
        var ledgerByKey = ledgerRows.ToDictionary(
            x => new StockKey(
                x.ItemId,
                x.WarehouseId,
                x.StorageLocationId,
                x.LotId,
                x.SerialId,
                x.StockStatus,
                x.Ownership,
                x.OwnerPartyId),
            x => (x.Quantity, x.Value));
        var balanceByKey = balances.ToDictionary(
            x => new StockKey(
                x.ItemId,
                x.WarehouseId,
                x.StorageLocationId,
                x.LotId,
                x.SerialId,
                x.StockStatus,
                x.Ownership,
                x.OwnerPartyId),
            x => (x.Quantity, x.Value));
        var keys = ledgerByKey.Keys
            .Union(balanceByKey.Keys)
            .OrderBy(x => x.Order, StringComparer.Ordinal)
            .ToList();
        var ledgerValuationByItem = ledgerValuations.ToDictionary(
            x => new ValuationKey(x.ItemId, x.Ownership, x.OwnerPartyId),
            x => (x.Quantity, Valuation.RoundValue(x.Value)));
        var valuationByItem = stockValuations.ToDictionary(
            x => new ValuationKey(x.ItemId, x.Ownership, x.OwnerPartyId),
            x => (x.Quantity, Valuation.RoundValue(x.Value)));
        var valuationItems = ledgerValuationByItem.Keys
            .Union(valuationByItem.Keys)
            .OrderBy(x => x.ItemId)
            .ThenBy(x => x.Ownership, StringComparer.Ordinal)
            .ThenBy(x => x.OwnerPartyId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ToList();
        var layerByItem = layerAggregates.ToDictionary(
            x => new ValuationKey(x.ItemId, x.Ownership, x.OwnerPartyId),
            x => (x.Quantity, Valuation.RoundValue(x.Value)));
        var layerKeys = useFifo
            ? layerByItem.Keys.Union(valuationByItem.Keys)
            : layerByItem.Keys;
        var layerItems = layerKeys
            .OrderBy(x => x.ItemId)
            .ThenBy(x => x.Ownership, StringComparer.Ordinal)
            .ThenBy(x => x.OwnerPartyId?.ToString("N") ?? "", StringComparer.Ordinal)
            .ToList();
        var itemSnapshots = await InventoryItems.SnapshotsAsync(
            items,
            tenantId,
            keys.Select(x => x.ItemId).Concat(valuationItems.Select(x => x.ItemId)).Concat(layerItems.Select(x => x.ItemId)).Distinct(),
            cancellationToken);
        var balanceRows = new List<StockReconciliationBalanceRow>(keys.Count);

        foreach (var key in keys)
        {
            var ledger = ledgerByKey.GetValueOrDefault(key);
            var balance = balanceByKey.GetValueOrDefault(key);
            var quantityDifference = Amounts.RoundQuantity(ledger.Item1 - balance.Item1);
            var valueDifference = Valuation.RoundValue(ledger.Item2 - balance.Item2);
            var uom = itemSnapshots.TryGetValue(key.ItemId, out var snapshot) ? snapshot.BaseUom : "";

            balanceRows.Add(new StockReconciliationBalanceRow(
                key.ItemId,
                key.WarehouseId,
                key.StorageLocationId,
                key.LotId,
                key.SerialId,
                key.StockStatus,
                Format.Quantity(ledger.Item1, uom),
                Format.Quantity(balance.Item1, uom),
                Format.Quantity(quantityDifference, uom),
                Format.Money(ledger.Item2, entity.BaseCurrency),
                Format.Money(balance.Item2, entity.BaseCurrency),
                Format.Money(valueDifference, entity.BaseCurrency),
                quantityDifference == 0m && valueDifference == 0m,
                key.Ownership,
                key.OwnerPartyId));
        }

        var valuationRows = new List<StockReconciliationValuationRow>(valuationItems.Count);

        foreach (var valuationItem in valuationItems)
        {
            var ledger = ledgerValuationByItem.GetValueOrDefault(valuationItem);
            var valuation = valuationByItem.GetValueOrDefault(valuationItem);
            var quantityDifference = Amounts.RoundQuantity(ledger.Item1 - valuation.Item1);
            var valueDifference = Valuation.RoundValue(ledger.Item2 - valuation.Item2);
            var uom = itemSnapshots.TryGetValue(valuationItem.ItemId, out var snapshot) ? snapshot.BaseUom : "";

            valuationRows.Add(new StockReconciliationValuationRow(
                valuationItem.ItemId,
                Format.Quantity(ledger.Item1, uom),
                Format.Quantity(valuation.Item1, uom),
                Format.Quantity(quantityDifference, uom),
                Format.Money(ledger.Item2, entity.BaseCurrency),
                Format.Money(valuation.Item2, entity.BaseCurrency),
                Format.Money(valueDifference, entity.BaseCurrency),
                quantityDifference == 0m && valueDifference == 0m,
                valuationItem.Ownership,
                valuationItem.OwnerPartyId));
        }

        var layerReconciliationRows = new List<StockReconciliationLayerRow>(layerItems.Count);

        foreach (var layerItem in layerItems)
        {
            var layers = layerByItem.GetValueOrDefault(layerItem);
            var valuation = valuationByItem.GetValueOrDefault(layerItem);
            var quantityDifference = Amounts.RoundQuantity(layers.Item1 - valuation.Item1);
            var valueDifference = Valuation.RoundValue(layers.Item2 - valuation.Item2);
            var uom = itemSnapshots.TryGetValue(layerItem.ItemId, out var snapshot) ? snapshot.BaseUom : "";

            layerReconciliationRows.Add(new StockReconciliationLayerRow(
                layerItem.ItemId,
                Format.Quantity(layers.Item1, uom),
                Format.Quantity(valuation.Item1, uom),
                Format.Quantity(quantityDifference, uom),
                Format.Money(layers.Item2, entity.BaseCurrency),
                Format.Money(valuation.Item2, entity.BaseCurrency),
                Format.Money(valueDifference, entity.BaseCurrency),
                quantityDifference == 0m && valueDifference == 0m,
                layerItem.Ownership,
                layerItem.OwnerPartyId));
        }

        var discrepancyCount = balanceRows.Count(x => !x.Matches)
            + valuationRows.Count(x => !x.Matches)
            + layerReconciliationRows.Count(x => !x.Matches);

        return new StockReconciliationView(
            legalEntityId,
            DateTimeOffset.UtcNow,
            discrepancyCount == 0,
            discrepancyCount,
            balanceRows,
            valuationRows,
            layerReconciliationRows);
    }
}
