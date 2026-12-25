using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class LotContextReader(
    InventoryDbContext database,
    IItemCatalog items,
    IHttpContextAccessor httpContextAccessor) : ILotContextReader
{
    public async Task<LotContext?> GetLotContext(
        Guid lotId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var contexts = await GetMany([lotId], legalEntityId, cancellationToken);
        return contexts.GetValueOrDefault(lotId);
    }

    public async Task<IReadOnlyDictionary<Guid, LotContext>> GetMany(
        IReadOnlyList<Guid> lotIds,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        if (lotIds.Count == 0)
        {
            return new Dictionary<Guid, LotContext>();
        }

        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var distinctLotIds = lotIds.Distinct().ToList();
        var lots = await database.Lots
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && distinctLotIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        if (lots.Count == 0)
        {
            return new Dictionary<Guid, LotContext>();
        }

        var balances = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.LotId != null
                && distinctLotIds.Contains(x.LotId.Value)
                && x.Ownership == StockOwnership.Owned)
            .OrderByDescending(x => x.Quantity)
            .ThenBy(x => x.WarehouseId)
            .ThenBy(x => x.StorageLocationId)
            .ThenBy(x => x.StockStatus)
            .ToListAsync(cancellationToken);
        var balanceByLotId = new Dictionary<Guid, StockBalance>();

        foreach (var balance in balances)
        {
            if (balance.LotId is { } lotId)
            {
                balanceByLotId.TryAdd(lotId, balance);
            }
        }

        if (balanceByLotId.Count == 0)
        {
            return new Dictionary<Guid, LotContext>();
        }

        var lotById = lots.ToDictionary(x => x.Id);
        var matchedLots = balanceByLotId.Keys
            .Where(lotById.ContainsKey)
            .Select(lotId => lotById[lotId])
            .ToList();

        if (matchedLots.Count == 0)
        {
            return new Dictionary<Guid, LotContext>();
        }

        var itemIds = matchedLots.Select(x => x.ItemId).Distinct().ToList();
        var itemsById = (await items.GetMany(tenantId, itemIds, cancellationToken))
            .ToDictionary(x => x.ItemId);
        var contexts = new Dictionary<Guid, LotContext>(matchedLots.Count);

        foreach (var lot in matchedLots)
        {
            var balance = balanceByLotId[lot.Id];

            if (!itemsById.TryGetValue(lot.ItemId, out var item))
            {
                throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");
            }

            contexts[lot.Id] = new LotContext(
                lot.Id,
                lot.ItemId,
                legalEntityId,
                balance.WarehouseId,
                balance.StorageLocationId,
                balance.StockStatus,
                balance.Quantity,
                item.BaseUom);
        }

        return contexts;
    }
}
