using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class StockLedgerEntriesEndpoint
{
    internal static async Task<IResult> Handle(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? warehouseId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(InventoryPermissions.StockRead);

        if (legalEntityId is null)
        {
            throw new Rejection(
                "INVENTORY_STOCK_KEY_INCOMPLETE",
                "legalEntityId is required for a ledger query.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var tenantId = session.RequiredTenantId;
        var limit = InventoryRequest.Limit(request);
        var cursor = InventoryRequest.LedgerCursorValue(request);

        var query = database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId.Value);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (warehouseId is { } warehouse)
        {
            query = query.Where(x => x.WarehouseId == warehouse);
        }

        if (from is { } fromValue)
        {
            query = query.Where(x => x.PostedAt >= fromValue);
        }

        if (to is { } toValue)
        {
            query = query.Where(x => x.PostedAt <= toValue);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.PostedAt < after.PostedAt
                || (x.PostedAt == after.PostedAt && x.Id < after.Id));
        }

        var (rows, hasMore) = await InventoryPaging.PageAsync(
            query.OrderByDescending(x => x.PostedAt).ThenByDescending(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? InventoryRequest.EncodeLedgerCursor(rows[^1].PostedAt, rows[^1].Id)
                : null,
            hasMore);

        if (rows.Count == 0)
        {
            return Results.Ok(new PageView<StockLedgerEntryView>([], page));
        }

        var entity = await legalEntities.Get(legalEntityId.Value, cancellationToken);
        var catalog = await InventoryItems.SnapshotsAsync(items, rows.Select(x => x.ItemId), cancellationToken);

        return Results.Ok(new PageView<StockLedgerEntryView>(
            rows.Select(row =>
            {
                var uom = catalog.GetValueOrDefault(row.ItemId)?.BaseUom ?? "";

                return new StockLedgerEntryView(
                    row.Id,
                    row.LegalEntityId,
                    row.ItemId,
                    row.WarehouseId,
                    row.StorageLocationId,
                    row.LotId,
                    row.SerialId,
                    row.StockStatus,
                    InventoryFormat.Quantity(row.Quantity, uom),
                    InventoryFormat.Money(row.UnitCost, entity.BaseCurrency),
                    InventoryFormat.Money(row.Value, entity.BaseCurrency),
                    new DocumentRefView(
                        row.SourceModule,
                        row.SourceType,
                        row.SourceId,
                        string.IsNullOrWhiteSpace(row.DocumentNumber) ? null : row.DocumentNumber,
                        null),
                    row.PostedAt,
                    row.ActorUserId,
                    row.EventId,
                    row.ReversalOfEntryId);
            }).ToList(),
            page));
    }
}
