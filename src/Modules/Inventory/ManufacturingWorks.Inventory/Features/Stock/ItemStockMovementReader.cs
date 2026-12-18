using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class ItemStockMovementReader(InventoryDbContext database) : IItemStockMovementReader
{
    public Task<bool> HasAny(Guid tenantId, Guid itemId, CancellationToken cancellationToken) =>
        database.StockLedgerEntries
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.ItemId == itemId, cancellationToken);
}
