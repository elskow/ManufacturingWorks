using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class StockLedgerEntriesEndpoint
{
    internal static async Task<IResult> Handle(
        InventoryDbContext database,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IUserDirectory users,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? warehouseId,
        Guid? storageLocationId,
        string? stockStatus,
        DateTimeOffset? from,
        DateTimeOffset? to,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for a ledger query.",
                "legalEntityId",
                "Required.");
        }

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockRead,
            legalEntityId,
            cancellationToken);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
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

        if (storageLocationId is { } location)
        {
            query = query.Where(x => x.StorageLocationId == location);
        }

        if (!string.IsNullOrWhiteSpace(stockStatus))
        {
            var normalizedStatus = StockStatusTransitions.EnsureKnown(stockStatus);
            query = query.Where(x => x.StockStatus == normalizedStatus);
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

        var (rows, hasMore) = await Paging.PageAsync(query.OrderByDescending(x => x.PostedAt).ThenByDescending(x => x.Id),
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
        var catalog = await InventoryItems.SnapshotsAsync(items, tenantId, rows.Select(x => x.ItemId), cancellationToken);
        var actorEmails = await users.GetEmails(
            tenantId,
            rows.Select(x => x.ActorUserId).Distinct().ToArray(),
            cancellationToken);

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
                    Format.Quantity(row.Quantity, uom),
                    Format.Money(row.UnitCost, entity.BaseCurrency),
                    Format.Money(row.Value, entity.BaseCurrency),
                    new DocumentRefView(
                        row.SourceModule,
                        row.SourceType,
                        row.SourceId,
                        string.IsNullOrWhiteSpace(row.DocumentNumber) ? null : row.DocumentNumber,
                        null),
                    row.PostedAt,
                    row.ActorUserId,
                    actorEmails.GetValueOrDefault(row.ActorUserId),
                    row.EventId,
                    row.ReversalOfEntryId,
                    row.Ownership,
                    row.OwnerPartyId);
            }).ToList(),
            page));
    }
}
