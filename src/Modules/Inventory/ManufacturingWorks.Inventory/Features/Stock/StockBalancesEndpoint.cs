using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class StockBalancesEndpoint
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
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId is required for a balance query.",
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
        var (resolvedOwnership, resolvedOwnerPartyId) = await StockOwnership.ResolveAsync(
            businessPartners,
            tenantId,
            ownership,
            ownerPartyId,
            cancellationToken);
        var resolvedStatus = string.IsNullOrWhiteSpace(stockStatus)
            ? null
            : StockStatusTransitions.EnsureKnown(stockStatus);

        var query = database.StockBalances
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

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (serialId is { } serial)
        {
            query = query.Where(x => x.SerialId == serial);
        }

        if (resolvedStatus is not null)
        {
            query = query.Where(x => x.StockStatus == resolvedStatus);
        }

        query = query.Where(x => x.Ownership == resolvedOwnership);

        if (resolvedOwnerPartyId is { } resolvedOwner)
        {
            query = query.Where(x => x.OwnerPartyId == resolvedOwner);
        }
        else
        {
            query = query.Where(x => x.OwnerPartyId == null);
        }

        var (rows, page) = await InventoryQueries.PageByIdAsync(query, request, cancellationToken);

        if (rows.Count == 0)
        {
            return Results.Ok(new PageView<StockBalanceView>([], page));
        }

        var entity = await legalEntities.Get(legalEntityId.Value, cancellationToken);
        var itemIds = rows.Select(x => x.ItemId).Distinct().ToList();
        var valuations = await database.StockValuations
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId.Value
                && itemIds.Contains(x.ItemId))
            .ToDictionaryAsync(
                x => new ValuationKey(x.ItemId, x.Ownership, x.OwnerPartyId),
                cancellationToken);
        var catalog = await InventoryItems.SnapshotsAsync(items, tenantId, rows.Select(x => x.ItemId), cancellationToken);
        var lots = await InventoryItems.LotsAsync(database, tenantId, rows.Select(x => x.LotId), cancellationToken);
        var serials = await InventoryItems.SerialsAsync(database, tenantId, rows.Select(x => x.SerialId), cancellationToken);

        return Results.Ok(new PageView<StockBalanceView>(
            rows.Select(row =>
            {
                var uom = catalog.GetValueOrDefault(row.ItemId)?.BaseUom ?? "";
                var lot = row.LotId is { } lotId ? lots.GetValueOrDefault(lotId) : null;
                var lotCode = lot?.Code;
                var serialCode = row.SerialId is { } serialId && serials.TryGetValue(serialId, out var serial) ? serial.Code : null;
                var scrap = string.Equals(row.StockStatus, StockStatuses.Scrap, StringComparison.Ordinal);
                var unitCost = scrap
                    ? 0m
                    : valuations.TryGetValue(new ValuationKey(row.ItemId, row.Ownership, row.OwnerPartyId), out var valuation)
                        ? InventoryValuations.DisplayAverage(valuation)
                        : 0m;
                var value = scrap ? 0m : Valuation.RoundValue(row.Value);

                return new StockBalanceView(
                    row.LegalEntityId,
                    row.ItemId,
                    row.WarehouseId,
                    row.StorageLocationId,
                    row.LotId,
                    row.SerialId,
                    lotCode,
                    lot?.ExpiresAt,
                    serialCode,
                    row.StockStatus,
                    Format.Quantity(Amounts.RoundQuantity(row.Quantity), uom),
                    Format.Money(unitCost, entity.BaseCurrency),
                    Format.Money(value, entity.BaseCurrency),
                    row.Ownership,
                    row.OwnerPartyId);
            }).ToList(),
            page));
    }
}
