using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class ItemUnitCostReader(
    InventoryDbContext database,
    ILegalEntityDirectory legalEntities) : IItemUnitCostReader
{
    public async Task<IReadOnlyDictionary<Guid, ItemUnitCost>> GetMany(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return new Dictionary<Guid, ItemUnitCost>();
        }

        var distinctIds = itemIds.Distinct().ToArray();
        var entity = await legalEntities.Get(legalEntityId, cancellationToken);
        var currency = entity.BaseCurrency;
        var valuationMethod = await InventorySettingLookup.ValuationMethodAsync(
            database,
            tenantId,
            legalEntityId,
            cancellationToken);

        if (InventoryValuationMethods.IsStandardCost(valuationMethod))
        {
            var standards = await database.StandardCosts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && distinctIds.Contains(x.ItemId))
                .ToListAsync(cancellationToken);

            return standards.ToDictionary(
                x => x.ItemId,
                x => new ItemUnitCost(
                    x.ItemId,
                    Valuation.RoundValue(x.UnitCost),
                    currency,
                    InventoryValuationMethods.StandardCost));
        }

        var valuations = await database.StockValuations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Ownership == StockOwnership.Owned
                && x.OwnerPartyId == null
                && x.Quantity > 0
                && distinctIds.Contains(x.ItemId))
            .ToListAsync(cancellationToken);

        var result = new Dictionary<Guid, ItemUnitCost>(distinctIds.Length);

        foreach (var valuation in valuations)
        {
            result[valuation.ItemId] = new ItemUnitCost(
                valuation.ItemId,
                Valuation.UnitCost(valuation.Quantity, valuation.Value),
                currency,
                valuationMethod);
        }

        var missingIds = distinctIds.Where(id => !result.ContainsKey(id)).ToArray();

        if (missingIds.Length > 0)
        {
            var fallbackStandards = await database.StandardCosts
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && missingIds.Contains(x.ItemId))
                .ToListAsync(cancellationToken);

            foreach (var standard in fallbackStandards)
            {
                result[standard.ItemId] = new ItemUnitCost(
                    standard.ItemId,
                    Valuation.RoundValue(standard.UnitCost),
                    currency,
                    InventoryValuationMethods.StandardCost);
            }
        }

        return result;
    }
}
