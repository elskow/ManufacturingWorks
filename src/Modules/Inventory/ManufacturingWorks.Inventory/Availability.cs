using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class StockAvailabilityReader(
    InventoryDbContext database,
    IItemCatalog items,
    IHttpContextAccessor httpContextAccessor) : IStockAvailabilityReader
{
    internal sealed record AvailabilityEntry(StockAvailability Row, Guid Anchor);

    public async Task<IReadOnlyList<StockAvailability>> Get(
        StockAvailabilityQuery query,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var rows = await QueryAsync(tenantId, query, null, null, cancellationToken);
        var catalog = await CatalogAsync(rows, cancellationToken);

        return rows.Select(row => Map(row, catalog)).ToList();
    }

    internal async Task<(List<AvailabilityEntry> Rows, bool HasMore)> PageAsync(
        Guid tenantId,
        StockAvailabilityQuery query,
        int limit,
        Guid? cursor,
        CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(tenantId, query, limit, cursor, cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(limit);
        }

        var catalog = await CatalogAsync(rows, cancellationToken);

        return (rows.Select(row => new AvailabilityEntry(Map(row, catalog), Guid.Empty)).ToList(), hasMore);
    }

    private async Task<Dictionary<Guid, ItemSnapshot>> CatalogAsync(
        List<AvailabilityAggregate> rows,
        CancellationToken cancellationToken) =>
        await InventoryItems.SnapshotsAsync(items, rows.Select(x => x.ItemId), cancellationToken);

    private static StockAvailability Map(
        AvailabilityAggregate row,
        Dictionary<Guid, ItemSnapshot> catalog)
    {
        var uom = catalog.GetValueOrDefault(row.ItemId)?.BaseUom ?? "";
        var status = row.HasAvailable ? StockStatuses.Available : row.DominantStatus;

        return new StockAvailability(
            row.ItemId,
            row.WarehouseId,
            row.StorageLocationId,
            row.LotId,
            row.SerialId,
            status,
            row.OnHand,
            row.Reserved,
            row.QualityHeld,
            row.Blocked,
            row.InTransit,
            Math.Max(0, row.AvailableQuantity - row.AvailableReserved),
            uom);
    }

    private async Task<List<AvailabilityAggregate>> QueryAsync(
        Guid tenantId,
        StockAvailabilityQuery query,
        int? limit,
        Guid? cursor,
        CancellationToken cancellationToken)
    {
        var balances = database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == query.LegalEntityId);

        if (query.ItemId != Guid.Empty)
        {
            balances = balances.Where(x => x.ItemId == query.ItemId);
        }

        if (query.WarehouseId is { } warehouseId)
        {
            balances = balances.Where(x => x.WarehouseId == warehouseId);
        }

        if (query.StorageLocationId is { } storageLocationId)
        {
            balances = balances.Where(x => x.StorageLocationId == storageLocationId);
        }

        if (query.LotId is { } lotId)
        {
            balances = balances.Where(x => x.LotId == lotId);
        }

        if (query.SerialId is { } serialId)
        {
            balances = balances.Where(x => x.SerialId == serialId);
        }

        var grouped = balances
            .GroupBy(x => new { x.ItemId, x.WarehouseId, x.StorageLocationId, x.LotId, x.SerialId })
            .Select(g => new AvailabilityAggregate
            {
                ItemId = g.Key.ItemId,
                WarehouseId = g.Key.WarehouseId,
                StorageLocationId = g.Key.StorageLocationId,
                LotId = g.Key.LotId,
                SerialId = g.Key.SerialId,
                OnHand = g.Sum(x => x.StockStatus == StockStatuses.InTransit ? 0m : x.Quantity),
                Reserved = g.Sum(x => x.Reserved),
                QualityHeld = g.Sum(x => x.StockStatus == StockStatuses.QualityHold ? x.Quantity : 0m),
                Blocked = g.Sum(x => x.StockStatus == StockStatuses.Blocked ? x.Quantity : 0m),
                InTransit = g.Sum(x => x.StockStatus == StockStatuses.InTransit ? x.Quantity : 0m),
                AvailableQuantity = g.Sum(x => x.StockStatus == StockStatuses.Available ? x.Quantity : 0m),
                AvailableReserved = g.Sum(x => x.StockStatus == StockStatuses.Available ? x.Reserved : 0m),
                HasAvailable = g.Any(x => x.StockStatus == StockStatuses.Available),
                DominantStatus = g.Max(x => x.StockStatus) ?? StockStatuses.Available,
            });

        grouped = grouped
            .OrderBy(x => x.ItemId)
            .ThenBy(x => x.WarehouseId)
            .ThenBy(x => x.StorageLocationId)
            .ThenBy(x => x.LotId)
            .ThenBy(x => x.SerialId);

        if (limit is { } pageSize)
        {
            grouped = grouped.Take(pageSize + 1);
        }

        return await grouped.ToListAsync(cancellationToken);
    }

    internal sealed class AvailabilityAggregate
    {
        public Guid ItemId { get; set; }
        public Guid WarehouseId { get; set; }
        public Guid StorageLocationId { get; set; }
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public decimal OnHand { get; set; }
        public decimal Reserved { get; set; }
        public decimal QualityHeld { get; set; }
        public decimal Blocked { get; set; }
        public decimal InTransit { get; set; }
        public decimal AvailableQuantity { get; set; }
        public decimal AvailableReserved { get; set; }
        public bool HasAvailable { get; set; }
        public string DominantStatus { get; set; } = "";
    }
}

internal static class StockAvailabilityEndpoint
{
    internal static async Task<IResult> Handle(
        StockAvailabilityReader reader,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? warehouseId,
        Guid? storageLocationId,
        Guid? lotId,
        Guid? serialId,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        if (legalEntityId is null || storageLocationId is null)
        {
            throw new Rejection(
                "INVENTORY_STOCK_KEY_INCOMPLETE",
                "legalEntityId and storageLocationId are required for an availability query.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = legalEntityId is null ? "Required." : "Present.",
                    ["storageLocationId"] = storageLocationId is null ? "Required." : "Present.",
                });
        }

        var query = new StockAvailabilityQuery(
            legalEntityId.Value,
            itemId ?? Guid.Empty,
            warehouseId,
            storageLocationId,
            lotId,
            serialId);

        var limit = InventoryRequest.Limit(request);
        var tenantId = session.RequiredTenantId;
        var (rows, hasMore) = await reader.PageAsync(tenantId, query, limit, null, cancellationToken);

        var page = new PageMetaView(null, hasMore);

        return Results.Ok(new PageView<StockAvailabilityRowView>(
            rows.Select(entry => new StockAvailabilityRowView(
                legalEntityId.Value,
                entry.Row.ItemId,
                entry.Row.WarehouseId,
                entry.Row.StorageLocationId,
                entry.Row.LotId,
                entry.Row.SerialId,
                InventoryFormat.Quantity(entry.Row.OnHand, entry.Row.Uom),
                InventoryFormat.Quantity(entry.Row.Reserved, entry.Row.Uom),
                InventoryFormat.Quantity(entry.Row.QualityHeld, entry.Row.Uom),
                InventoryFormat.Quantity(entry.Row.Blocked, entry.Row.Uom),
                InventoryFormat.Quantity(entry.Row.InTransit, entry.Row.Uom),
                InventoryFormat.Quantity(entry.Row.Available, entry.Row.Uom))).ToList(),
            page));
    }
}
