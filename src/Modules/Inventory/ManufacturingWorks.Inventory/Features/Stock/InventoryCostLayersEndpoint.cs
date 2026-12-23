using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class InventoryCostLayersEndpoint
{
    internal static async Task<IResult> Handle(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IBusinessPartnerDirectory businessPartners,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? warehouseId,
        Guid? storageLocationId,
        Guid? lotId,
        Guid? serialId,
        string? stockStatus,
        string? ownership,
        Guid? ownerPartyId,
        bool? remainingOnly,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for a cost layer query.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(InventoryPermissions.StockRead, entityId, cancellationToken);
        var entity = await legalEntities.Get(entityId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = InventoryRequest.LedgerCursorValue(request);

        var query = database.InventoryCostLayers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == entityId);

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (warehouseId is { } warehouse)
        {
            query = query.Where(x => x.WarehouseId == warehouse);
        }

        if (storageLocationId is { } location)
        {
            query = query.Where(x => x.StorageLocationId == location);
        }

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (serialId is { } serial)
        {
            query = query.Where(x => x.SerialId == serial);
        }

        if (!string.IsNullOrWhiteSpace(stockStatus))
        {
            var normalizedStatus = StockStatusTransitions.EnsureKnown(stockStatus);
            query = query.Where(x => x.StockStatus == normalizedStatus);
        }

        if (!string.IsNullOrWhiteSpace(ownership) || ownerPartyId is not null)
        {
            var (resolvedOwnership, resolvedOwnerPartyId) = await StockOwnership.ResolveAsync(
                businessPartners,
                tenantId,
                ownership,
                ownerPartyId,
                cancellationToken);
            query = query.Where(x => x.Ownership == resolvedOwnership);
            query = resolvedOwnerPartyId is { } owner
                ? query.Where(x => x.OwnerPartyId == owner)
                : query.Where(x => x.OwnerPartyId == null);
        }

        if (remainingOnly is true)
        {
            query = query.Where(x => x.RemainingQuantity > 0);
        }

        if (cursor is { } after)
        {
            query = query.Where(x =>
                x.ReceivedAt > after.PostedAt
                || (x.ReceivedAt == after.PostedAt && x.Id > after.Id));
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.ReceivedAt).ThenBy(x => x.Id),
            limit,
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0
                ? InventoryRequest.EncodeLedgerCursor(rows[^1].ReceivedAt, rows[^1].Id)
                : null,
            hasMore);

        if (rows.Count == 0)
        {
            return Results.Ok(new PageView<InventoryCostLayerView>([], page));
        }

        var now = DateTimeOffset.UtcNow;
        var catalog = await InventoryItems.SnapshotsAsync(items, tenantId, rows.Select(x => x.ItemId), cancellationToken);
        var lots = await InventoryItems.LotsAsync(database, tenantId, rows.Select(x => x.LotId), cancellationToken);
        var serials = await InventoryItems.SerialsAsync(database, tenantId, rows.Select(x => x.SerialId), cancellationToken);

        return Results.Ok(new PageView<InventoryCostLayerView>(
            rows.Select(row =>
            {
                var item = catalog.GetValueOrDefault(row.ItemId);
                var uom = item?.BaseUom ?? "";
                var lotCode = row.LotId is { } rowLotId && lots.TryGetValue(rowLotId, out var lot)
                    ? lot.Code
                    : null;
                var serialCode = row.SerialId is { } rowSerialId && serials.TryGetValue(rowSerialId, out var serial)
                    ? serial.Code
                    : null;
                var ageDays = Math.Max(0, (int)((now - row.ReceivedAt).Ticks / TimeSpan.TicksPerDay));

                return new InventoryCostLayerView(
                    row.Id,
                    row.LegalEntityId,
                    row.ItemId,
                    item?.Code ?? "",
                    item?.Name ?? "",
                    uom,
                    row.WarehouseId,
                    row.StorageLocationId,
                    row.LotId,
                    lotCode,
                    row.SerialId,
                    serialCode,
                    row.StockStatus,
                    row.Ownership,
                    row.OwnerPartyId,
                    row.SourceLedgerEntryId,
                    row.SourceLineNumber,
                    Format.Quantity(row.OriginalQuantity, uom),
                    Format.Quantity(row.RemainingQuantity, uom),
                    Format.Money(row.UnitCost, entity.BaseCurrency),
                    Format.Money(row.OriginalValue, entity.BaseCurrency),
                    Format.Money(row.RemainingValue, entity.BaseCurrency),
                    row.ReceivedAt,
                    row.CreatedAt,
                    ageDays,
                    row.Version);
            }).ToList(),
            page));
    }
}
