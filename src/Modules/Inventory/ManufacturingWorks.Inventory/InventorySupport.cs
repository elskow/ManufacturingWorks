using System.Globalization;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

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
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The inventory module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static Guid ActorUserId(IHttpContextAccessor accessor) => Session(accessor).UserId;

    internal static string CorrelationId(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class InventoryRequest
{
    internal static string IdempotencyKey(HttpRequest request)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();

        if (key.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "Idempotency-Key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Required, at most 200 characters." });
        }

        return key;
    }

    internal static int Limit(HttpRequest request)
    {
        var raw = request.Query["limit"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, out var limit) || limit is < 1 or > 200)
        {
            throw new Rejection("PLATFORM_PAGE_SIZE_EXCEEDED", "limit must be between 1 and 200.");
        }

        return limit;
    }

    internal static Guid? Cursor(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var bytes = Decode(raw);

        if (bytes.Length != 16)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }

        return new Guid(bytes);
    }

    internal static string EncodeCursor(Guid id) => Encode(id.ToByteArray());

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
            var text = Encoding.UTF8.GetString(Decode(raw));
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
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }
    }

    internal static string EncodeLedgerCursor(DateTimeOffset postedAt, Guid id) =>
        Encode(Encoding.UTF8.GetBytes($"{postedAt.UtcTicks}:{id:N}"));

    internal static int RequireVersion(HttpRequest request, int currentVersion)
    {
        var raw = request.Headers.IfMatch.ToString().Trim().Trim('"');

        if (!int.TryParse(raw, out var version))
        {
            throw new Rejection("PLATFORM_PRECONDITION_REQUIRED", "If-Match is required and must carry the current version.");
        }

        if (version != currentVersion)
        {
            throw new Rejection(
                "PLATFORM_CONCURRENCY_CONFLICT",
                $"The record is at version {currentVersion}.",
                new Dictionary<string, string> { ["version"] = currentVersion.ToString(CultureInfo.InvariantCulture) });
        }

        return currentVersion;
    }

    private static byte[] Decode(string raw)
    {
        var normalized = raw.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');

        try
        {
            return Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

internal static class InventoryFormat
{
    internal static QuantityView Quantity(decimal value, string uom) =>
        new(value.ToString("0.000000", CultureInfo.InvariantCulture), uom);

    internal static MoneyView Money(decimal value, string currency) =>
        new(value.ToString("0.0000", CultureInfo.InvariantCulture), currency);

    internal static void EnsureIdentifier(Guid value, string field)
    {
        if (value == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }
    }

    internal static (decimal Value, string Uom) ParseQuantity(QuantityPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Value)
            || !decimal.TryParse(payload.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A quantity value is required.",
                new Dictionary<string, string> { [$"{field}.value"] = "A decimal quantity is required." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (Valuation.RoundQuantity(value), uom);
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
                "PLATFORM_SETTING_VALUE_INVALID",
                "A source document reference is required.",
                new Dictionary<string, string> { [field] = "module, documentType, and documentId are required." });
        }

        return new DocumentReference(
            payload.Module.Trim(),
            payload.DocumentType.Trim(),
            payload.DocumentId.Value)
        {
            DocumentNumber = string.IsNullOrWhiteSpace(payload.DocumentNumber) ? null : payload.DocumentNumber.Trim(),
            Version = payload.Version,
        };
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection("INVENTORY_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }
    }

    internal static DateOnly BusinessDate(string timeZone, DateTimeOffset instant) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime)
            : DateOnly.FromDateTime(instant.UtcDateTime);
}

internal static class InventoryItems
{
    internal static async Task<Dictionary<Guid, ItemSnapshot>> SnapshotsAsync(
        IItemCatalog catalog,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var distinct = itemIds.Distinct().ToList();

        if (distinct.Count == 0)
        {
            return [];
        }

        var snapshots = await catalog.GetMany(distinct, cancellationToken);
        var map = snapshots.ToDictionary(x => x.ItemId);

        foreach (var missing in distinct.Where(id => !map.ContainsKey(id)).ToList())
        {
            map[missing] = await catalog.Get(missing, cancellationToken);
        }

        return map;
    }

    internal static async Task<Dictionary<Guid, ItemCompanySettings>> SettingsAsync(
        IItemCatalog catalog,
        IEnumerable<Guid> itemIds,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var settings = new Dictionary<Guid, ItemCompanySettings>();

        foreach (var itemId in itemIds.Distinct())
        {
            settings[itemId] = await catalog.GetCompanySettings(itemId, legalEntityId, cancellationToken);
        }

        return settings;
    }

    internal static void EnsureStockManaged(ItemSnapshot item, ItemCompanySettings settings)
    {
        if (!item.IsActive)
        {
            throw new Rejection(
                "INVENTORY_ITEM_INACTIVE",
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = item.ItemId.ToString() });
        }

        if (!settings.StockManaged)
        {
            throw new Rejection(
                "INVENTORY_ITEM_NOT_STOCK_MANAGED",
                $"The item {item.Code} is not stock-managed for this legal entity.",
                new Dictionary<string, string> { ["itemId"] = item.ItemId.ToString() });
        }
    }

    internal static async Task<decimal> BaseQuantityAsync(
        IUomConverter? converter,
        ItemSnapshot item,
        decimal quantity,
        string? uom,
        CancellationToken cancellationToken)
    {
        var requested = string.IsNullOrWhiteSpace(uom) ? item.BaseUom : uom.Trim();

        if (string.Equals(requested, item.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            return Valuation.RoundQuantity(quantity);
        }

        if (converter is null)
        {
            throw new Rejection(
                "INVENTORY_UOM_MISMATCH",
                $"The quantity is expressed in {requested} but the item base unit is {item.BaseUom}.",
                new Dictionary<string, string> { ["uom"] = requested });
        }

        return Valuation.RoundQuantity(
            await converter.Convert(quantity, requested, item.BaseUom, item.ItemId, cancellationToken));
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
                "INVENTORY_LOT_REQUIRED",
                $"The item {item.Code} requires a lot.",
                new Dictionary<string, string> { ["lotId"] = "Required for a lot-tracked item." });
        }

        if (item.Tracking.SerialTracked && serialId is null)
        {
            throw new Rejection(
                "INVENTORY_SERIAL_REQUIRED",
                $"The item {item.Code} requires a serial number.",
                new Dictionary<string, string> { ["serialId"] = "Required for a serial-tracked item." });
        }

        if (item.Tracking.SerialTracked && quantity != 1m)
        {
            throw new Rejection(
                "INVENTORY_SERIAL_QUANTITY_INVALID",
                "A serial-tracked line carries a quantity of exactly one.",
                new Dictionary<string, string> { ["quantity"] = Valuation.RoundQuantity(quantity).ToString(CultureInfo.InvariantCulture) });
        }

        if (lotId is not null && lot is null)
        {
            throw new Rejection(
                "INVENTORY_LOT_NOT_FOUND",
                "No lot matches the identifier.",
                new Dictionary<string, string> { ["lotId"] = lotId.Value.ToString() });
        }

        if (serialId is not null && serial is null)
        {
            throw new Rejection(
                "INVENTORY_SERIAL_NOT_FOUND",
                "No serial number matches the identifier.",
                new Dictionary<string, string> { ["serialId"] = serialId.Value.ToString() });
        }

        if (lot is not null && lot.ItemId != item.ItemId)
        {
            throw new Rejection(
                "INVENTORY_LOT_ITEM_MISMATCH",
                "The lot belongs to another item.",
                new Dictionary<string, string> { ["lotId"] = lot.Id.ToString() });
        }

        if (serial is not null && serial.ItemId != item.ItemId)
        {
            throw new Rejection(
                "INVENTORY_SERIAL_ITEM_MISMATCH",
                "The serial number belongs to another item.",
                new Dictionary<string, string> { ["serialId"] = serial.Id.ToString() });
        }

        if (serial is not null && lotId is not null && serial.LotId is not null && serial.LotId != lotId)
        {
            throw new Rejection(
                "INVENTORY_SERIAL_LOT_MISMATCH",
                "The serial number belongs to another lot.",
                new Dictionary<string, string> { ["serialId"] = serial.Id.ToString() });
        }

        if (item.Tracking.ExpiryRequired && lot is not null && (lot.ExpiresAt is null || lot.ExpiresAt < now))
        {
            throw new Rejection(
                "INVENTORY_LOT_EXPIRED",
                "The lot carries no valid expiry for an expiry-controlled item.",
                new Dictionary<string, string> { ["lotId"] = lot.Id.ToString() });
        }
    }
}

internal readonly record struct StockKey(
    Guid ItemId,
    Guid WarehouseId,
    Guid StorageLocationId,
    Guid? LotId,
    Guid? SerialId,
    string StockStatus)
{
    internal string Order =>
        $"{ItemId:N}|{WarehouseId:N}|{StorageLocationId:N}|{LotId?.ToString("N") ?? ""}|{SerialId?.ToString("N") ?? ""}|{StockStatus}";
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
                (id, tenant_id, legal_entity_id, item_id, warehouse_id, storage_location_id, lot_id, serial_id, stock_status, quantity, reserved, value, average_cost, version)
            VALUES
                ({Guid.NewGuid()}, {tenantId}, {legalEntityId}, {key.ItemId}, {key.WarehouseId}, {key.StorageLocationId}, {key.LotId}, {key.SerialId}, {key.StockStatus}, 0, 0, 0, 0, 1)
            ON CONFLICT (tenant_id, legal_entity_id, item_id, warehouse_id, storage_location_id, lot_id, serial_id, stock_status)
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
                FOR UPDATE
                """)
            .AsTracking()
            .SingleAsync(cancellationToken);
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
                FOR UPDATE
                """)
            .AsTracking()
            .FirstOrDefaultAsync(cancellationToken);
    }

    internal static async Task<List<StockBalance>> LockGroupAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid itemId,
        Guid warehouseId,
        Guid? lotId,
        CancellationToken cancellationToken)
    {
        return await database.StockBalances
            .FromSqlInterpolated(
                $"""
                SELECT * FROM inventory.stock_balances
                WHERE tenant_id = {tenantId}
                  AND legal_entity_id = {legalEntityId}
                  AND item_id = {itemId}
                  AND warehouse_id = {warehouseId}
                  AND lot_id IS NOT DISTINCT FROM {lotId}::uuid
                ORDER BY id
                FOR UPDATE
                """)
            .AsTracking()
            .ToListAsync(cancellationToken);
    }

    internal static void Set(InventoryDbContext database, StockBalance current, StockBalance updated)
    {
        database.Entry(current).CurrentValues.SetValues(updated);
    }

    internal static StockBalance Find(List<StockBalance> rows, StockKey key) =>
        rows.Single(x =>
            x.ItemId == key.ItemId
            && x.WarehouseId == key.WarehouseId
            && x.StorageLocationId == key.StorageLocationId
            && x.LotId == key.LotId
            && x.SerialId == key.SerialId
            && x.StockStatus == key.StockStatus);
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
        catch (DbUpdateException exception) when (InventoryErrors.IsUniqueViolation(exception))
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
}

internal static class InventoryAudit
{
    internal static async Task AppendAsync(
        IServiceProvider services,
        AuditEntry entry,
        CancellationToken cancellationToken)
    {
        if (services.GetService<IAuditTrail>() is { } trail)
        {
            await trail.Append(entry, cancellationToken);
        }
    }
}

internal static class InventoryErrors
{
    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };
}

internal static class InventoryPaging
{
    internal static async Task<(List<T> Items, bool HasMore)> PageAsync<T>(
        IQueryable<T> query,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = await query.Take(limit + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(limit);
        }

        return (rows, hasMore);
    }
}

internal static class InventorySettings
{
    internal const string AdjustmentApprovalThresholdKey = "Inventory:AdjustmentApprovalThreshold";
    internal const string TransitTimeoutDaysKey = "Inventory:TransitTimeoutDays";
    internal const string ReservationExpiryDaysKey = "Inventory:ReservationExpiryDays";

    internal static decimal AdjustmentApprovalThreshold(IConfiguration configuration) =>
        configuration.GetValue<decimal?>(AdjustmentApprovalThresholdKey) ?? 1000m;

    internal static int TransitTimeoutDays(IConfiguration configuration) =>
        configuration.GetValue<int?>(TransitTimeoutDaysKey) ?? 7;

    internal static int ReservationExpiryDays(IConfiguration configuration) =>
        configuration.GetValue<int?>(ReservationExpiryDaysKey) ?? 30;
}
