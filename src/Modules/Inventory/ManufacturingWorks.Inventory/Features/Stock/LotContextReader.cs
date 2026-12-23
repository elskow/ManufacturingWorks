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
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var lot = await database.Lots
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == lotId, cancellationToken);

        if (lot is null)
        {
            return null;
        }

        var balance = await database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.LotId == lotId
                && x.Ownership == StockOwnership.Owned)
            .OrderByDescending(x => x.Quantity)
            .ThenBy(x => x.WarehouseId)
            .ThenBy(x => x.StorageLocationId)
            .ThenBy(x => x.StockStatus)
            .FirstOrDefaultAsync(cancellationToken);

        if (balance is null)
        {
            return null;
        }

        var item = await items.Get(tenantId, lot.ItemId, cancellationToken);

        return new LotContext(
            lotId,
            lot.ItemId,
            legalEntityId,
            balance.WarehouseId,
            balance.StorageLocationId,
            balance.StockStatus,
            balance.Quantity,
            item.BaseUom);
    }
}
