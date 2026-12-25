using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Inventory;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class InventoryPermissions
{
    internal const string StockRead = "inventory.stock.read";
    internal const string StockPost = "inventory.stock.post";
    internal const string ReservationManage = "inventory.reservation.manage";
    internal const string AdjustManage = "inventory.adjust.manage";
    internal const string AdjustApprove = "inventory.adjust.approve";
    internal const string TransferManage = "inventory.transfer.manage";
}

internal static class InventoryRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The inventory module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static Guid ActorUserId(IHttpContextAccessor accessor) => Session(accessor).UserId;

    internal static string CorrelationId(HttpContext? context) =>
        context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class InventoryRequest
{
    internal readonly record struct LedgerCursor(DateTimeOffset PostedAt, Guid Id);

    internal static LedgerCursor? LedgerCursorValue(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            var text = Encoding.UTF8.GetString(CursorCodec.Decode(raw));
            var separator = text.IndexOf(':');

            if (separator < 0)
            {
                throw new FormatException();
            }

            var ticks = long.Parse(text[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture);
            var id = Guid.ParseExact(text[(separator + 1)..], "N");

            return new LedgerCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or ArgumentOutOfRangeException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }
    }

    internal static string EncodeLedgerCursor(DateTimeOffset postedAt, Guid id) =>
        CursorCodec.Encode(Encoding.UTF8.GetBytes($"{postedAt.UtcTicks}:{id:N}"));
}

internal static class InventoryFormat
{

    internal static (decimal Value, string Uom) ParseQuantity(QuantityPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Value)
            || !decimal.TryParse(payload.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A quantity value is required.",
                new Dictionary<string, string> { [$"{field}.value"] = "A decimal quantity is required." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (Amounts.RoundQuantity(value), uom);
    }

    internal static DocumentReference ParseDocument(DocumentRefPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Module)
            || string.IsNullOrWhiteSpace(payload.DocumentType)
            || payload.DocumentId is null
            || payload.DocumentId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A source document reference is required.",
                new Dictionary<string, string> { [field] = "module, documentType, and documentId are required." });
        }

        return new DocumentReference(
            payload.Module.Trim(),
            payload.DocumentType.Trim(),
            payload.DocumentId.Value)
        {
            DocumentNumber = string.IsNullOrWhiteSpace(payload.DocumentNumber) ? null : payload.DocumentNumber.Trim(),
            Version = payload.Version
        };
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.INVENTORY_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }
    }

}

internal static class InventoryItems
{
    internal static async Task<Dictionary<Guid, ItemSnapshot>> SnapshotsAsync(
        IItemCatalog catalog,
        Guid tenantId,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var distinct = itemIds.Distinct().ToList();

        if (distinct.Count == 0)
        {
            return [];
        }

        var snapshots = await catalog.GetMany(tenantId, distinct, cancellationToken);
        var map = snapshots.ToDictionary(x => x.ItemId);

        foreach (var missing in distinct.Where(id => !map.ContainsKey(id)).ToList())
        {
            map[missing] = await catalog.Get(tenantId, missing, cancellationToken);
        }

        return map;
    }

    internal static async Task<Dictionary<Guid, ItemCompanySettings>> SettingsAsync(
        IItemCatalog catalog,
        Guid tenantId,
        IEnumerable<Guid> itemIds,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var settings = await catalog.GetCompanySettingsMany(
            tenantId,
            itemIds.Distinct().ToArray(),
            legalEntityId,
            cancellationToken);

        return settings.ToDictionary(x => x.ItemId);
    }

    internal static void EnsureStockManaged(ItemSnapshot item, ItemCompanySettings settings)
    {
        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = item.ItemId.ToString() });
        }

        if (!settings.StockManaged)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_ITEM_NOT_STOCK_MANAGED,
                $"The item {item.Code} is not stock-managed for this legal entity.",
                new Dictionary<string, string> { ["itemId"] = item.ItemId.ToString() });
        }
    }

    internal static Task<decimal> BaseQuantityAsync(
        IUomConverter? converter,
        Guid tenantId,
        ItemSnapshot item,
        decimal quantity,
        string? uom,
        CancellationToken cancellationToken) =>
        QuantityConversion.ToBaseAsync(
            tenantId,
            converter,
            item,
            quantity,
            uom,
            RejectionCodes.INVENTORY_UOM_MISMATCH,
            cancellationToken);

    internal static string LotCode(string? value) => TrackingCode(value, "lotCode");

    internal static string SerialCode(string? value) => TrackingCode(value, "serialCode");

    private static string TrackingCode(string? value, string field)
    {
        var code = value?.Trim() ?? "";

        if (code.Length is 0 or > 64)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A tracking code must be between 1 and 64 characters.",
                new Dictionary<string, string> { [field] = "Between 1 and 64 characters." });
        }

        return code;
    }

    internal static async Task<Dictionary<Guid, Lot>> LotsAsync(
        InventoryDbContext database,
        Guid tenantId,
        IEnumerable<Guid?> lotIds,
        CancellationToken cancellationToken)
    {
        var ids = lotIds.Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();

        if (ids.Count == 0)
        {
            return [];
        }

        return await database.Lots
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
    }

    internal static async Task<Dictionary<Guid, SerialNumber>> SerialsAsync(
        InventoryDbContext database,
        Guid tenantId,
        IEnumerable<Guid?> serialIds,
        CancellationToken cancellationToken)
    {
        var ids = serialIds.Where(x => x is not null).Select(x => x!.Value).Distinct().ToList();

        if (ids.Count == 0)
        {
            return [];
        }

        return await database.SerialNumbers
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
    }

    internal static void EnsureTracking(
        ItemSnapshot item,
        decimal quantity,
        Guid? lotId,
        Guid? serialId,
        Lot? lot,
        SerialNumber? serial,
        DateTimeOffset now)
    {
        if (item.Tracking.LotTracked && lotId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_REQUIRED,
                $"The item {item.Code} requires a lot.",
                new Dictionary<string, string> { ["lotId"] = "Required for a lot-tracked item." });
        }

        if (item.Tracking.SerialTracked && serialId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                $"The item {item.Code} requires a serial number.",
                new Dictionary<string, string> { ["serialId"] = "Required for a serial-tracked item." });
        }

        if (item.Tracking.SerialTracked && quantity != 1m)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                "A serial-tracked line carries a quantity of exactly one.",
                new Dictionary<string, string> { ["quantity"] = Amounts.RoundQuantity(quantity).ToString(CultureInfo.InvariantCulture) });
        }

        if (lotId is not null && lot is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                "No lot matches the identifier.",
                new Dictionary<string, string> { ["lotId"] = lotId.Value.ToString() });
        }

        if (serialId is not null && serial is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                "No serial number matches the identifier.",
                new Dictionary<string, string> { ["serialId"] = serialId.Value.ToString() });
        }

        if (lot is not null && lot.ItemId != item.ItemId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH,
                "The lot belongs to another item.",
                new Dictionary<string, string> { ["lotId"] = lot.Id.ToString() });
        }

        if (serial is not null && serial.ItemId != item.ItemId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_ITEM_MISMATCH,
                "The serial number belongs to another item.",
                new Dictionary<string, string> { ["serialId"] = serial.Id.ToString() });
        }

        if (serial is not null && lotId is not null && serial.LotId is not null && serial.LotId != lotId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_LOT_MISMATCH,
                "The serial number belongs to another lot.",
                new Dictionary<string, string> { ["serialId"] = serial.Id.ToString() });
        }

        EnsureLotNotExpired(item, lot, now);
    }

    internal static bool IsExpiredLot(ItemSnapshot? item, Lot? lot, DateTimeOffset now) =>
        item is not null
        && item.Tracking.ExpiryRequired
        && lot is not null
        && (lot.ExpiresAt is null || lot.ExpiresAt < now);

    internal static void EnsureLotNotExpired(ItemSnapshot item, Lot? lot, DateTimeOffset now)
    {
        if (IsExpiredLot(item, lot, now))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_EXPIRED,
                "The lot carries no valid expiry for an expiry-controlled item.",
                new Dictionary<string, string> { ["lotId"] = lot!.Id.ToString() });
        }
    }
}

internal static class StockOwnership
{
    internal const string Owned = "owned";
    internal const string Consignment = "consignment";

    internal static async Task<(string Ownership, Guid? OwnerPartyId)> ResolveAsync(
        IBusinessPartnerDirectory partners,
        Guid tenantId,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var normalized = Normalize(ownership, ownerPartyId);
        if (normalized.Ownership == Consignment && normalized.OwnerPartyId is { } consignmentOwnerId)
        {
            BusinessPartnerSnapshot? partner;

            try
            {
                partner = await partners.Get(tenantId, consignmentOwnerId, cancellationToken);
            }
            catch (Rejection)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_OWNERSHIP_INVALID,
                    "The consignment owner must be an active supplier business partner.",
                    new Dictionary<string, string>
                    {
                        ["ownerPartyId"] = consignmentOwnerId.ToString()
                    });
            }

            if (partner is null || !partner.IsActive || !partner.IsSupplier)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_OWNERSHIP_INVALID,
                    "The consignment owner must be an active supplier business partner.",
                    new Dictionary<string, string>
                    {
                        ["ownerPartyId"] = consignmentOwnerId.ToString()
                    });
            }
        }
        return normalized;
    }

    internal static (string Ownership, Guid? OwnerPartyId) Normalize(string? ownership, Guid? ownerPartyId)
    {
        var normalized = string.IsNullOrWhiteSpace(ownership) ? Owned : ownership.Trim().ToLowerInvariant();

        if (normalized == Owned)
        {
            return (Owned, null);
        }

        if (normalized == Consignment && ownerPartyId is { } owner && owner != Guid.Empty)
        {
            return (Consignment, owner);
        }

        throw new Rejection(
            RejectionCodes.INVENTORY_OWNERSHIP_INVALID,
            "Ownership is either owned stock of the legal entity or consignment stock naming the owning party.",
            new Dictionary<string, string> { ["ownership"] = "owned, or consignment with an ownerPartyId." });
    }
}

internal readonly record struct StockKey(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus,
    string Ownership = StockOwnership.Owned,
    Guid? OwnerPartyId = null)
{
    internal string Order =>
        $"{ItemId:N}|{WarehouseId:N}|{StorageLocationId:N}|{LotId?.ToString("N") ?? ""}|{SerialId?.ToString("N") ?? ""}|{StockStatus}|{Ownership}|{OwnerPartyId?.ToString("N") ?? ""}";
}

internal readonly record struct ValuationKey(Guid ItemId, string Ownership, Guid? OwnerPartyId);

internal static class InventoryLocations
{
    internal static async Task<Guid> ResolveAsync(
        IWarehouseDirectory warehouses,
        Guid legalEntityId,
        Guid warehouseId,
        Guid? storageLocationId,
        CancellationToken cancellationToken)
    {
        var requestedLocationId = storageLocationId is { } requested && requested != Guid.Empty
            ? requested
            : (Guid?)null;
        var snapshot = await warehouses.Resolve(warehouseId, requestedLocationId, cancellationToken);

        if (snapshot is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_INVALID,
                "No warehouse matches the identifier in this tenant.",
                new Dictionary<string, string> { ["warehouseId"] = warehouseId.ToString() });
        }

        if (snapshot.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_WAREHOUSE_ENTITY_MISMATCH,
                "The warehouse belongs to another legal entity.",
                new Dictionary<string, string>
                {
                    ["warehouseId"] = warehouseId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString()
                });
        }

        if (!snapshot.IsWarehouseActive)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_INVALID,
                "The warehouse is not active.",
                new Dictionary<string, string> { ["warehouseId"] = warehouseId.ToString() });
        }

        if (requestedLocationId is { } locationId)
        {
            if (snapshot.RequestedLocation is not { } location)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "No storage location matches the identifier in this tenant.",
                    new Dictionary<string, string> { ["storageLocationId"] = locationId.ToString() });
            }

            if (location.WarehouseId != warehouseId)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_WAREHOUSE_MISMATCH,
                    "The storage location belongs to another warehouse.",
                    new Dictionary<string, string>
                    {
                        ["warehouseId"] = warehouseId.ToString(),
                        ["storageLocationId"] = locationId.ToString()
                    });
            }

            if (!location.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOCATION_INVALID,
                    "The storage location is not active.",
                    new Dictionary<string, string> { ["storageLocationId"] = locationId.ToString() });
            }

            return locationId;
        }

        if (snapshot.DefaultStorageLocationId is not { } defaultLocationId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_INVALID,
                "The warehouse has no active default storage location.",
                new Dictionary<string, string> { ["warehouseId"] = warehouseId.ToString() });
        }

        return defaultLocationId;
    }
}

internal static class InventoryValuations
{
    internal static async Task<StockValuation> LockAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid itemId,
        DateTimeOffset now,
        CancellationToken cancellationToken,
        string ownership = StockOwnership.Owned,
        Guid? ownerPartyId = null)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO inventory.stock_valuations
                (id, tenant_id, legal_entity_id, item_id, ownership, owner_party_id, quantity, value, average_cost, version, updated_at)
            VALUES
                ({Guid.NewGuid()}, {tenantId}, {legalEntityId}, {itemId}, {ownership}, {ownerPartyId}, 0, 0, 0, 1, {now})
            ON CONFLICT (tenant_id, legal_entity_id, item_id, ownership, owner_party_id)
            DO NOTHING
            """,
            cancellationToken);

        return await database.StockValuations
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_valuations
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND item_id = {itemId}
                  AND ownership = {ownership}
                  AND owner_party_id IS NOT DISTINCT FROM {ownerPartyId}::uuid
                FOR UPDATE
                """)
            .AsTracking()
            .SingleAsync(cancellationToken);
    }

    internal static Task<Dictionary<ValuationKey, StockValuation>> LockManyAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<Guid> itemIds,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        LockManyAsync(
            database,
            tenantId,
            legalEntityId,
            itemIds.Distinct().Select(itemId => new ValuationKey(itemId, StockOwnership.Owned, null)),
            now,
            cancellationToken);

    internal static async Task<Dictionary<ValuationKey, StockValuation>> LockManyAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<ValuationKey> keys,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var locked = new Dictionary<ValuationKey, StockValuation>();

        foreach (var key in keys.Distinct().OrderBy(x => x.ItemId).ThenBy(x => x.Ownership, StringComparer.Ordinal).ThenBy(x => x.OwnerPartyId?.ToString("N") ?? "", StringComparer.Ordinal))
        {
            locked[key] = await LockAsync(database, tenantId, legalEntityId, key.ItemId, now, cancellationToken, key.Ownership, key.OwnerPartyId);
        }

        return locked;
    }

    internal static decimal CurrentUnitCost(StockValuation valuation) =>
        valuation.Quantity == 0 ? 0 : Valuation.UnitCost(valuation.Quantity, valuation.Value);

    internal static decimal DisplayAverage(StockValuation valuation) =>
        valuation.Quantity == 0 ? 0 : valuation.AverageCost;

    internal static void Set(InventoryDbContext database, StockValuation current, StockValuation updated)
    {
        database.Entry(current).CurrentValues.SetValues(updated);
    }

    internal static void Commit(
        InventoryDbContext database,
        IReadOnlyDictionary<ValuationKey, StockValuation> locked,
        IReadOnlyDictionary<ValuationKey, StockValuation> updated)
    {
        foreach (var (key, valuation) in updated)
        {
            var current = locked[key];

            if (!ReferenceEquals(current, valuation))
            {
                Set(database, current, valuation);
            }
        }
    }

    internal static void EnqueueChanged(
        InventoryDbContext database,
        Guid tenantId,
        StockValuation before,
        StockValuation after,
        string sourceRef,
        DateTimeOffset now,
        string correlationId)
    {
        if (before.Quantity == after.Quantity && before.Value == after.Value)
        {
            return;
        }

        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                "InventoryValuationChanged",
                new
                {
                    eventId,
                    tenantId,
                    legalEntityId = after.LegalEntityId,
                    itemId = after.ItemId,
                    ownership = after.Ownership,
                    ownerPartyId = after.OwnerPartyId,
                    quantity = after.Quantity,
                    value = after.Value,
                    unitCost = DisplayAverage(after),
                    sourceRef,
                    occurredAt = now
                },
                now,
                correlationId));
    }
}

internal static class InventoryBalances
{
    internal static async Task UpsertAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO inventory.stock_balances
                (id, tenant_id, legal_entity_id, item_id, warehouse_id, storage_location_id, lot_id, serial_id, stock_status, ownership, owner_party_id, quantity, reserved, value, average_cost, version)
            VALUES
                ({Guid.NewGuid()}, {tenantId}, {legalEntityId}, {key.ItemId}, {key.WarehouseId}, {key.StorageLocationId}, {key.LotId}, {key.SerialId}, {key.StockStatus}, {key.Ownership}, {key.OwnerPartyId}, 0, 0, 0, 0, 1)
            ON CONFLICT (tenant_id, legal_entity_id, item_id, warehouse_id, storage_location_id, lot_id, serial_id, stock_status, ownership, owner_party_id)
            DO NOTHING
            """,
            cancellationToken);
    }

    internal static async Task<StockBalance> LockOneAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken)
    {
        await UpsertAsync(database, tenantId, legalEntityId, key, cancellationToken);

        return await database.StockBalances
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_balances
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND item_id = {key.ItemId}
                  AND warehouse_id = {key.WarehouseId}
                  AND storage_location_id = {key.StorageLocationId}
                  AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid
                  AND serial_id IS NOT DISTINCT FROM {key.SerialId}::uuid
                  AND stock_status = {key.StockStatus}
                  AND ownership = {key.Ownership}
                  AND owner_party_id IS NOT DISTINCT FROM {key.OwnerPartyId}::uuid
                FOR UPDATE
                """)
            .AsTracking()
            .SingleAsync(cancellationToken);
    }

    internal static async Task<List<StockBalance>> LockStatusGroupAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken)
    {
        return await database.StockBalances
            .FromSqlInterpolated($"""
                SELECT *
                FROM inventory.stock_balances
                WHERE tenant_id = {tenantId}
                AND legal_entity_id = {legalEntityId}
                AND item_id = {key.ItemId}
                AND warehouse_id = {key.WarehouseId}
                AND storage_location_id = {key.StorageLocationId}
                AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid
                AND serial_id IS NOT DISTINCT FROM {key.SerialId}::uuid
                AND ownership = {key.Ownership}
                AND owner_party_id IS NOT DISTINCT FROM {key.OwnerPartyId}::uuid
                ORDER BY id
                FOR UPDATE
                """)
            .AsTracking()
            .ToListAsync(cancellationToken);
    }

    internal static async Task<StockBalance?> LockExistingOneAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken)
    {
        return await database.StockBalances
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_balances
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND item_id = {key.ItemId}
                  AND warehouse_id = {key.WarehouseId}
                  AND storage_location_id = {key.StorageLocationId}
                  AND lot_id IS NOT DISTINCT FROM {key.LotId}::uuid
                  AND serial_id IS NOT DISTINCT FROM {key.SerialId}::uuid
                  AND stock_status = {key.StockStatus}
                  AND ownership = {key.Ownership}
                  AND owner_party_id IS NOT DISTINCT FROM {key.OwnerPartyId}::uuid
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);
    }

    internal static void Set(InventoryDbContext database, StockBalance current, StockBalance updated)
    {
        var tracked = database.StockBalances.Local.FirstOrDefault(x => x.Id == current.Id) ?? current;
        database.Entry(tracked).CurrentValues.SetValues(updated);
    }

    internal static StockBalance Find(List<StockBalance> rows, StockKey key) =>
        rows.Single(x =>
            x.ItemId == key.ItemId
            && x.WarehouseId == key.WarehouseId
            && x.StorageLocationId == key.StorageLocationId
            && x.LotId == key.LotId
            && x.SerialId == key.SerialId
            && x.StockStatus == key.StockStatus
            && x.Ownership == key.Ownership
            && x.OwnerPartyId == key.OwnerPartyId);
}

internal static class InventoryPostingKeys
{
    internal static async Task<bool> TryReserveAsync(
        InventoryDbContext database,
        PostingKey key,
        CancellationToken cancellationToken)
    {
        database.PostingKeys.Add(key);

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            database.Entry(key).State = EntityState.Detached;
            return false;
        }
    }

    internal static Task<PostingKey?> FindAsync(
        InventoryDbContext database,
        Guid tenantId,
        string kind,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        database.PostingKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Kind == kind && x.IdempotencyKey == idempotencyKey,
                cancellationToken);

    internal static string Fingerprint(object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    internal static void EnsureCompatible(PostingKey existing, string fingerprint, string idempotencyKey)
    {
        if (!string.IsNullOrEmpty(existing.RequestFingerprint)
            && !string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key is already bound to a different stock request.",
                new Dictionary<string, string> { ["idempotencyKey"] = idempotencyKey });
        }
    }
}

internal static class InventoryValuationMethods
{
    internal const string MovingAverage = "moving_average";
    internal const string Fifo = "fifo";
    internal const string StandardCost = "standard_cost";
    internal const string LockedCode = "INVENTORY_VALUATION_METHOD_LOCKED";

    internal static string Normalize(string? value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? "";

        return normalized switch
        {
            MovingAverage => MovingAverage,
            Fifo => Fifo,
            StandardCost => StandardCost,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "valuationMethod must be moving_average, fifo, or standard_cost.",
                new Dictionary<string, string> { ["valuationMethod"] = "Use moving_average, fifo, or standard_cost." })
        };
    }

    internal static string DefaultOr(string? value) =>
        string.IsNullOrWhiteSpace(value) ? MovingAverage : Normalize(value);

    internal static bool IsFifo(string? value) =>
        string.Equals(value, Fifo, StringComparison.OrdinalIgnoreCase);

    internal static bool IsStandardCost(string? value) =>
        string.Equals(value, StandardCost, StringComparison.OrdinalIgnoreCase);

    internal static bool IsValuedStockStatus(string stockStatus) =>
        !string.Equals(stockStatus, StockStatuses.InTransit, StringComparison.Ordinal)
        && !string.Equals(stockStatus, StockStatuses.Scrap, StringComparison.Ordinal);
}

internal static class InventoryCostLayers
{
    internal static async Task<List<InventoryCostLayer>> LoadAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        CancellationToken cancellationToken) =>
        await database.InventoryCostLayers
            .AsTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.ItemId == key.ItemId
                && x.WarehouseId == key.WarehouseId
                && x.StorageLocationId == key.StorageLocationId
                && x.LotId == key.LotId
                && x.SerialId == key.SerialId
                && x.StockStatus == key.StockStatus
                && x.Ownership == key.Ownership
                && x.OwnerPartyId == key.OwnerPartyId
                && x.RemainingQuantity > 0)
            .OrderBy(x => x.ReceivedAt)
            .ThenBy(x => x.CreatedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

    internal static IReadOnlyList<FifoAllocation> Consume(
        InventoryDbContext database,
        List<InventoryCostLayer> layers,
        decimal quantity,
        Guid tenantId,
        Guid issueLedgerEntryId,
        int? issueLineNumber,
        DateTimeOffset now)
    {
        var allocations = ValuationFifo.Allocate(layers, quantity);

        foreach (var allocation in allocations)
        {
            var index = layers.FindIndex(x => x.Id == allocation.LayerId);

            if (index < 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_INSUFFICIENT_ON_HAND,
                    "The FIFO cost layer no longer covers the issue.");
            }

            var current = layers[index];
            var updated = current with
            {
                RemainingQuantity = allocation.RemainingQuantity,
                RemainingValue = allocation.RemainingValue,
                Version = current.Version + 1
            };

            database.Entry(current).CurrentValues.SetValues(updated);
            layers[index] = updated;
            database.InventoryCostLayerAllocations.Add(new InventoryCostLayerAllocation
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LayerId = allocation.LayerId,
                IssueLedgerEntryId = issueLedgerEntryId,
                IssueLineNumber = issueLineNumber,
                Quantity = allocation.Quantity,
                UnitCost = allocation.UnitCost,
                Value = allocation.Value,
                CreatedAt = now
            });
        }

        return allocations;
    }

    internal static InventoryCostLayer? AddReceipt(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        StockKey key,
        decimal quantity,
        decimal value,
        Guid sourceLedgerEntryId,
        int? sourceLineNumber,
        DateTimeOffset receivedAt,
        DateTimeOffset createdAt)
    {
        if (!InventoryValuationMethods.IsValuedStockStatus(key.StockStatus))
        {
            return null;
        }

        var layer = new InventoryCostLayer
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            ItemId = key.ItemId,
            WarehouseId = key.WarehouseId,
            StorageLocationId = key.StorageLocationId,
            LotId = key.LotId,
            SerialId = key.SerialId,
            StockStatus = key.StockStatus,
            Ownership = key.Ownership,
            OwnerPartyId = key.OwnerPartyId,
            SourceLedgerEntryId = sourceLedgerEntryId,
            SourceLineNumber = sourceLineNumber,
            OriginalQuantity = Amounts.RoundQuantity(quantity),
            RemainingQuantity = Amounts.RoundQuantity(quantity),
            UnitCost = ValuationFifo.UnitCost(quantity, value),
            OriginalValue = Valuation.RoundValue(value),
            RemainingValue = Valuation.RoundValue(value),
            ReceivedAt = receivedAt,
            CreatedAt = createdAt,
            Version = 1
        };

        database.InventoryCostLayers.Add(layer);

        return layer;
    }
}

internal static class InventoryStandardCosts
{
    internal static async Task<Dictionary<Guid, decimal>> LoadAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var distinct = itemIds.Distinct().ToArray();

        if (distinct.Length == 0)
        {
            return [];
        }

        return await database.StandardCosts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && distinct.Contains(x.ItemId))
            .ToDictionaryAsync(x => x.ItemId, x => x.UnitCost, cancellationToken);
    }

    internal static async Task<Dictionary<Guid, decimal>> RequireAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var requested = itemIds.Distinct().ToArray();
        var found = await LoadAsync(database, tenantId, legalEntityId, requested, cancellationToken);
        var missing = requested.Where(id => !found.ContainsKey(id)).OrderBy(id => id).FirstOrDefault();

        if (missing != Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_STANDARD_COST_MISSING,
                "A standard cost is required for every item valued under standard cost.",
                new Dictionary<string, string> { ["itemId"] = missing.ToString() });
        }

        return found;
    }
}

internal static class InventorySettingLookup
{
    internal static async Task<string> ValuationMethodAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var valuationMethod = await database.InventorySettings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId)
            .Select(x => x.ValuationMethod)
            .FirstOrDefaultAsync(cancellationToken);

        return InventoryValuationMethods.DefaultOr(valuationMethod);
    }
}

internal static class InventorySettingDefaults
{
    internal const int TransitTimeoutDays = 7;
    internal const int ReservationExpiryDays = 30;
    internal const int MinimumDays = 1;
    internal const int MaximumDays = 365;
    internal const string ValuationMethod = InventoryValuationMethods.MovingAverage;
}

internal static class InventoryOutbox
{
    internal static Guid Publish(
        InventoryDbContext database,
        Guid tenantId,
        string eventType,
        Func<Guid, object> payload,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                eventType,
                payload(eventId),
                now,
                correlationId));

        return eventId;
    }
}

internal static class InventoryScope
{
    internal static async Task DemandAsync(
        IScopeAuthorizer scopeAuthorizer,
        SessionIdentity session,
        string permission,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is { } entityId)
        {
            await scopeAuthorizer.Demand(permission, entityId, cancellationToken);
            return;
        }

        session.Demand(permission);
    }
}
