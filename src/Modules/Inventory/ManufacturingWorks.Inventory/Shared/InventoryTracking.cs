using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

internal static class InventoryTracking
{
    internal static async Task<(Guid? LotId, Guid? SerialId)> ResolveAsync(
        ITrackingDirectory tracking,
        ItemSnapshot snapshot,
        Guid? lotId,
        string? lotCode,
        DateTimeOffset? lotExpiresAt,
        Guid? serialId,
        string? serialCode,
        CancellationToken cancellationToken)
    {
        if (lotId is not null && !string.IsNullOrWhiteSpace(lotCode))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_TRACKING_INVALID,
                "Provide either a lot identifier or a lot code, not both.",
                new Dictionary<string, string> { ["lotCode"] = "Provide either lotId or lotCode." });
        }

        if (serialId is not null && !string.IsNullOrWhiteSpace(serialCode))
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_TRACKING_INVALID,
                "Provide either a serial identifier or a serial code, not both.",
                new Dictionary<string, string> { ["serialCode"] = "Provide either serialId or serialCode." });
        }

        var resolvedLotId = lotId;

        if (!string.IsNullOrWhiteSpace(lotCode))
        {
            if (!snapshot.Tracking.LotTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                    $"The item {snapshot.Code} is not lot-tracked.",
                    new Dictionary<string, string> { ["lotCode"] = "The item is not lot-tracked." });
            }

            var lot = await tracking.ResolveLot(snapshot.ItemId, lotCode, lotExpiresAt, false, cancellationToken);
            resolvedLotId = lot.Id;
        }

        var resolvedSerialId = serialId;

        if (!string.IsNullOrWhiteSpace(serialCode))
        {
            if (!snapshot.Tracking.SerialTracked)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                    $"The item {snapshot.Code} is not serial-tracked.",
                    new Dictionary<string, string> { ["serialCode"] = "The item is not serial-tracked." });
            }

            var serial = await tracking.ResolveSerial(snapshot.ItemId, serialCode, resolvedLotId, false, cancellationToken);
            resolvedSerialId = serial.Id;
        }

        return (resolvedLotId, resolvedSerialId);
    }

    internal static async Task<Lot> ResolveLotAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid itemId,
        string code,
        DateTimeOffset? expiresAt,
        bool create,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (create)
        {
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO inventory.lots (id, tenant_id, item_id, code, expires_at, created_at)
                 VALUES ({Guid.NewGuid()}, {tenantId}, {itemId}, {code}, {expiresAt}::timestamptz, {now})
                 ON CONFLICT (tenant_id, item_id, code)
                 DO UPDATE SET expires_at = COALESCE(lots.expires_at, EXCLUDED.expires_at)
                 """,
                cancellationToken);
        }

        return await database.Lots
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.Code == code,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                "No lot matches the code.",
                new Dictionary<string, string> { ["lotCode"] = code });
    }

    internal static async Task<SerialNumber> ResolveSerialAsync(
        InventoryDbContext database,
        Guid tenantId,
        Guid itemId,
        string code,
        Guid? lotId,
        bool create,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (create)
        {
            var inserted = await database.Database.ExecuteSqlInterpolatedAsync(
                $"""
                 INSERT INTO inventory.serial_numbers (id, tenant_id, item_id, code, lot_id, created_at)
                 VALUES ({Guid.NewGuid()}, {tenantId}, {itemId}, {code}, {lotId}::uuid, {now})
                 ON CONFLICT (tenant_id, item_id, code) DO NOTHING
                 """,
                cancellationToken);

            if (inserted == 0)
            {
                throw new Rejection(
                    RejectionCodes.INVENTORY_SERIAL_DUPLICATE,
                    "A serial number with this code already exists for the item.",
                    new Dictionary<string, string> { ["serialCode"] = code });
            }
        }

        return await database.SerialNumbers
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.TenantId == tenantId && x.ItemId == itemId && x.Code == code,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                "No serial number matches the code.",
                new Dictionary<string, string> { ["serialCode"] = code });
    }
}
