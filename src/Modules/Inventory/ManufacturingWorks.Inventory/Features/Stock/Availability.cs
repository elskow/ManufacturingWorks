using ManufacturingWorks.Contracts;
using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class StockAvailabilityReader(
    InventoryDbContext database,
    IItemCatalog items,
    IBusinessPartnerDirectory businessPartners,
    IHttpContextAccessor httpContextAccessor) : IStockAvailabilityReader
{
    internal readonly record struct AvailabilityCursor(
        Guid ItemId,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId);

    public async Task<IReadOnlyList<StockAvailability>> Get(
        StockAvailabilityQuery query,
        CancellationToken cancellationToken)
    {
        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var (ownership, ownerPartyId) = await StockOwnership.ResolveAsync(
            businessPartners,
            tenantId,
            query.Ownership,
            query.OwnerPartyId,
            cancellationToken);
        var status = string.IsNullOrWhiteSpace(query.StockStatus)
            ? null
            : StockStatusTransitions.EnsureKnown(query.StockStatus);
        var normalized = query with
        {
            Ownership = ownership,
            OwnerPartyId = ownerPartyId,
            StockStatus = status
        };
        var rows = await QueryAsync(tenantId, normalized, null, null, cancellationToken);
        var catalog = await CatalogAsync(tenantId, rows, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        return rows.Select(row => Map(row, catalog, now, ownership, ownerPartyId)).ToList();
    }

    public async Task<IReadOnlyList<StockAvailability>> GetMany(
        Guid legalEntityId,
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var tenantId = InventoryRequestContext.TenantId(httpContextAccessor);
        var rows = await QueryAsync(
            tenantId,
            legalEntityId,
            itemIds,
            null,
            null,
            null,
            null,
            StockOwnership.Owned,
            null,
            null,
            null,
            null,
            cancellationToken);
        var catalog = await CatalogAsync(tenantId, rows, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        return rows.Select(row => Map(row, catalog, now, StockOwnership.Owned, null)).ToList();
    }

    internal async Task<(List<StockAvailability> Rows, string? NextCursor, bool HasMore)> PageAsync(
        Guid tenantId,
        StockAvailabilityQuery query,
        int limit,
        AvailabilityCursor? cursor,
        CancellationToken cancellationToken)
    {
        var (ownership, ownerPartyId) = await StockOwnership.ResolveAsync(
            businessPartners,
            tenantId,
            query.Ownership,
            query.OwnerPartyId,
            cancellationToken);
        var status = string.IsNullOrWhiteSpace(query.StockStatus)
            ? null
            : StockStatusTransitions.EnsureKnown(query.StockStatus);
        var normalized = query with
        {
            Ownership = ownership,
            OwnerPartyId = ownerPartyId,
            StockStatus = status
        };
        var rows = await QueryAsync(tenantId, normalized, limit, cursor, cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(limit);
        }

        var catalog = await CatalogAsync(tenantId, rows, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var nextCursor = rows.Count == 0 ? null : EncodeCursor(rows[^1]);

        return (rows.Select(row => Map(row, catalog, now, ownership, ownerPartyId)).ToList(), nextCursor, hasMore);
    }

    internal static string EncodeCursor(AvailabilityAggregate row) =>
        CursorCodec.Encode(Encoding.UTF8.GetBytes(
            string.Join(
                ':',
                row.ItemId.ToString("N"),
                row.WarehouseId.ToString("N"),
                row.StorageLocationId.ToString("N"),
                row.LotId?.ToString("N") ?? "-",
                row.SerialId?.ToString("N") ?? "-")));

    private async Task<Dictionary<Guid, ItemSnapshot>> CatalogAsync(
        Guid tenantId,
        List<AvailabilityAggregate> rows,
        CancellationToken cancellationToken) =>
        await InventoryItems.SnapshotsAsync(items, tenantId, rows.Select(x => x.ItemId), cancellationToken);

    private static StockAvailability Map(
        AvailabilityAggregate row,
        Dictionary<Guid, ItemSnapshot> catalog,
        DateTimeOffset now,
        string ownership,
        Guid? ownerPartyId)
    {
        var snapshot = catalog.GetValueOrDefault(row.ItemId);
        var uom = snapshot?.BaseUom ?? "";
        var expired = snapshot is not null
            && snapshot.Tracking.ExpiryRequired
            && row.LotId is not null
            && (row.LotExpiresAt is null || row.LotExpiresAt < now);
        var hasAvailable = !expired && row.HasAvailable;
        var status = hasAvailable ? StockStatuses.Available : row.DominantStatus;

        return new StockAvailability(
            row.ItemId,
            row.WarehouseId,
            row.StorageLocationId,
            row.LotId,
            row.SerialId,
            status,
            Amounts.RoundQuantity(row.OnHand),
            Amounts.RoundQuantity(expired ? 0m : row.Reserved),
            Amounts.RoundQuantity(expired ? 0m : row.QualityHeld),
            Amounts.RoundQuantity(row.Blocked),
            Amounts.RoundQuantity(row.InTransit),
            Amounts.RoundQuantity(expired ? 0m : Math.Max(0, row.AvailableQuantity - row.AvailableReserved)),
            uom,
            ownership,
            ownerPartyId,
            row.LotExpiresAt);
    }

    private Task<List<AvailabilityAggregate>> QueryAsync(
        Guid tenantId,
        StockAvailabilityQuery query,
        int? limit,
        AvailabilityCursor? cursor,
        CancellationToken cancellationToken) =>
        QueryAsync(
            tenantId,
            query.LegalEntityId,
            query.ItemId == Guid.Empty ? null : new[] { query.ItemId },
            query.WarehouseId,
            query.StorageLocationId,
            query.LotId,
            query.SerialId,
            query.Ownership ?? StockOwnership.Owned,
            query.OwnerPartyId,
            query.StockStatus,
            limit,
            cursor,
            cancellationToken);

    private async Task<List<AvailabilityAggregate>> QueryAsync(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<Guid>? itemIds,
        Guid? warehouseId,
        Guid? storageLocationId,
        Guid? lotId,
        Guid? serialId,
        string ownership,
        Guid? ownerPartyId,
        string? stockStatus,
        int? limit,
        AvailabilityCursor? cursor,
        CancellationToken cancellationToken)
    {
        var balances = database.StockBalances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Ownership == ownership);

        if (ownerPartyId is { } owner)
        {
            balances = balances.Where(x => x.OwnerPartyId == owner);
        }
        else
        {
            balances = balances.Where(x => x.OwnerPartyId == null);
        }

        if (stockStatus is not null)
        {
            balances = balances.Where(x => x.StockStatus == stockStatus);
        }

        if (itemIds is { Count: > 0 })
        {
            balances = balances.Where(x => itemIds.Contains(x.ItemId));
        }

        if (warehouseId is { } warehouse)
        {
            balances = balances.Where(x => x.WarehouseId == warehouse);
        }

        if (storageLocationId is { } location)
        {
            balances = balances.Where(x => x.StorageLocationId == location);
        }

        if (lotId is { } lot)
        {
            balances = balances.Where(x => x.LotId == lot);
        }

        if (serialId is { } serial)
        {
            balances = balances.Where(x => x.SerialId == serial);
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
                OnHand = g.Sum(x => x.StockStatus == StockStatuses.InTransit || x.StockStatus == StockStatuses.Scrap ? 0m : x.Quantity),
                Reserved = g.Sum(x => x.Reserved),
                QualityHeld = g.Sum(x => x.StockStatus == StockStatuses.QualityHold ? x.Quantity : 0m),
                Blocked = g.Sum(x => x.StockStatus == StockStatuses.Blocked ? x.Quantity : 0m),
                InTransit = g.Sum(x => x.StockStatus == StockStatuses.InTransit ? x.Quantity : 0m),
                AvailableQuantity = g.Sum(x => x.StockStatus == StockStatuses.Available ? x.Quantity : 0m),
                AvailableReserved = g.Sum(x => x.StockStatus == StockStatuses.Available ? x.Reserved : 0m),
                HasAvailable = g.Any(x => x.StockStatus == StockStatuses.Available),
                DominantStatus = g.Max(x => x.StockStatus) ?? StockStatuses.Available
            });

        if (cursor is { } after)
        {
            grouped = grouped.Where(x =>
                x.ItemId > after.ItemId
                || (x.ItemId == after.ItemId && x.WarehouseId > after.WarehouseId)
                || (x.ItemId == after.ItemId && x.WarehouseId == after.WarehouseId
                    && x.StorageLocationId > after.StorageLocationId)
                || (x.ItemId == after.ItemId && x.WarehouseId == after.WarehouseId
                    && x.StorageLocationId == after.StorageLocationId
                    && (x.LotId ?? Guid.Empty) > (after.LotId ?? Guid.Empty))
                || (x.ItemId == after.ItemId && x.WarehouseId == after.WarehouseId
                    && x.StorageLocationId == after.StorageLocationId
                    && (x.LotId ?? Guid.Empty) == (after.LotId ?? Guid.Empty)
                    && (x.SerialId ?? Guid.Empty) > (after.SerialId ?? Guid.Empty)));
        }

        grouped = grouped
            .OrderBy(x => x.ItemId)
            .ThenBy(x => x.WarehouseId)
            .ThenBy(x => x.StorageLocationId)
            .ThenBy(x => x.LotId ?? Guid.Empty)
            .ThenBy(x => x.SerialId ?? Guid.Empty);

        if (limit is { } pageSize)
        {
            grouped = grouped.Take(pageSize + 1);
        }

        var rows = await grouped.ToListAsync(cancellationToken);
        var lotIds = rows
            .Where(x => x.LotId is not null)
            .Select(x => x.LotId!.Value)
            .Distinct()
            .ToArray();

        if (lotIds.Length > 0)
        {
            var expiries = await database.Lots
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && lotIds.Contains(x.Id))
                .Select(x => new { x.Id, x.ExpiresAt })
                .ToDictionaryAsync(x => x.Id, x => x.ExpiresAt, cancellationToken);

            foreach (var row in rows)
            {
                if (row.LotId is { } rowLotId && expiries.TryGetValue(rowLotId, out var expiresAt))
                {
                    row.LotExpiresAt = expiresAt;
                }
            }
        }

        return rows;
    }

    internal sealed class AvailabilityAggregate
    {
        public Guid ItemId { get; set; }
        public Guid WarehouseId { get; set; }
        public Guid StorageLocationId { get; set; }
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public DateTimeOffset? LotExpiresAt { get; set; }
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
        InventoryDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? warehouseId,
        Guid? storageLocationId,
        Guid? lotId,
        Guid? serialId,
        string? ownership,
        Guid? ownerPartyId,
        string? stockStatus,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        if (legalEntityId is null || storageLocationId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STOCK_KEY_INCOMPLETE,
                "legalEntityId and storageLocationId are required for an availability query.",
                new Dictionary<string, string>
                {
                    ["legalEntityId"] = legalEntityId is null ? "Required." : "Present.",
                    ["storageLocationId"] = storageLocationId is null ? "Required." : "Present."
                });
        }

        await InventoryScope.DemandAsync(
            scopeAuthorizer,
            session,
            InventoryPermissions.StockRead,
            legalEntityId,
            cancellationToken);

        var query = new StockAvailabilityQuery(
            legalEntityId.Value,
            itemId ?? Guid.Empty,
            warehouseId,
            storageLocationId,
            lotId,
            serialId,
            ownership,
            ownerPartyId,
            stockStatus);

        var limit = request.Limit();
        var tenantId = session.RequiredTenantId;
        var (rows, nextCursor, hasMore) = await reader.PageAsync(
            tenantId,
            query,
            limit,
            CursorValue(request),
            cancellationToken);

        var page = new PageMetaView(nextCursor, hasMore);
        var lots = await InventoryItems.LotsAsync(database, tenantId, rows.Select(x => x.LotId), cancellationToken);
        var serials = await InventoryItems.SerialsAsync(database, tenantId, rows.Select(x => x.SerialId), cancellationToken);

        return Results.Ok(new PageView<StockAvailabilityRowView>(
            rows.Select(entry =>
            {
                var lot = entry.LotId is { } lotId && lots.TryGetValue(lotId, out var lotRow) ? lotRow : null;
                var lotCode = lot?.Code;
                var serialCode = entry.SerialId is { } serialId && serials.TryGetValue(serialId, out var serial) ? serial.Code : null;

                return new StockAvailabilityRowView(
                    legalEntityId.Value,
                    entry.ItemId,
                    entry.WarehouseId,
                    entry.StorageLocationId,
                    entry.LotId,
                    entry.SerialId,
                    lotCode,
                    lot?.ExpiresAt,
                    serialCode,
                    Format.Quantity(entry.OnHand, entry.Uom),
                    Format.Quantity(entry.Reserved, entry.Uom),
                    Format.Quantity(entry.QualityHeld, entry.Uom),
                    Format.Quantity(entry.Blocked, entry.Uom),
                    Format.Quantity(entry.InTransit, entry.Uom),
                    Format.Quantity(entry.Available, entry.Uom),
                    entry.Ownership,
                    entry.OwnerPartyId);
            }).ToList(),
            page));
    }

    private static StockAvailabilityReader.AvailabilityCursor? CursorValue(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var parts = Encoding.UTF8.GetString(CursorCodec.Decode(raw)).Split(':');

            if (parts.Length != 5)
            {
                throw new FormatException();
            }

            return new StockAvailabilityReader.AvailabilityCursor(
                Guid.ParseExact(parts[0], "N"),
                Guid.ParseExact(parts[1], "N"),
                Guid.ParseExact(parts[2], "N"),
                parts[3] == "-" ? null : Guid.ParseExact(parts[3], "N"),
                parts[4] == "-" ? null : Guid.ParseExact(parts[4], "N"));
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }
    }
}
