using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    private static readonly string[] BucketOrder = ["0_30", "31_60", "61_90", "91_180", "over_180"];

    private static string? NormalizeStockStatusFilter(string? stockStatus) =>
        ReportScope.StockStatusFilter(stockStatus);

    private static void AppendActiveLedgerFilter(StringBuilder sql)
    {
        sql.AppendLine("                  AND e.reversal_of_entry_id IS NULL");
        sql.AppendLine("                  AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)");
    }

    private static void AppendOwnershipFilter(
        StringBuilder sql,
        List<ReportParameter> parameters,
        string? ownership,
        Guid? ownerPartyId)
    {
        if (ownership is { } ownershipValue)
        {
            sql.AppendLine("                  AND e.ownership = @ownership");
            if (!parameters.Any(parameter => parameter.Name == "@ownership"))
            {
                parameters.Add(new ReportParameter("@ownership", ownershipValue));
            }
        }

        if (ownerPartyId is { } owner)
        {
            sql.AppendLine("                  AND e.owner_party_id = @ownerPartyId");
            if (!parameters.Any(parameter => parameter.Name == "@ownerPartyId"))
            {
                parameters.Add(new ReportParameter("@ownerPartyId", owner));
            }
        }
    }

    private static string AggregateUom(IEnumerable<string> uoms)
    {
        var distinct = uoms
            .Where(uom => !string.IsNullOrWhiteSpace(uom))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return distinct.Count == 1 ? distinct[0] : "mixed";
    }

    private static async Task<List<BalanceEntry>> BalancesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset asOfExclusive,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH scoped_ledger AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id, e.stock_status, e.quantity, e.value
                FROM inventory.stock_ledger_entries e
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @asOfExclusive
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@asOfExclusive", asOfExclusive),
        };

        if (warehouseId is { } warehouse)
        {
            sql.AppendLine("                  AND e.warehouse_id = @warehouseId");
            parameters.Add(new ReportParameter("@warehouseId", warehouse));
        }

        if (itemId is { } item)
        {
            sql.AppendLine("                  AND e.item_id = @itemId");
            parameters.Add(new ReportParameter("@itemId", item));
        }

        AppendOwnershipFilter(sql, parameters, ownership, ownerPartyId);
        AppendActiveLedgerFilter(sql);

        sql.AppendLine(
            """
            ),
            keyed AS (
                SELECT item_id, warehouse_id, storage_location_id, lot_id, serial_id,
                       ownership, owner_party_id,
                       SUM(CASE WHEN stock_status = 'available' THEN quantity ELSE 0 END) AS available_qty,
                       SUM(CASE WHEN stock_status = 'quality_hold' THEN quantity ELSE 0 END) AS quality_hold_qty,
                       SUM(CASE WHEN stock_status = 'blocked' THEN quantity ELSE 0 END) AS blocked_qty,
                       SUM(CASE WHEN stock_status = 'in_transit' THEN quantity ELSE 0 END) AS in_transit_qty,
                       SUM(CASE WHEN stock_status = 'scrap' THEN quantity ELSE 0 END) AS scrap_qty,
                       SUM(CASE WHEN stock_status = 'available' THEN value ELSE 0 END) AS available_value,
                       SUM(CASE WHEN stock_status = 'quality_hold' THEN value ELSE 0 END) AS quality_hold_value,
                       SUM(CASE WHEN stock_status = 'blocked' THEN value ELSE 0 END) AS blocked_value,
                       SUM(CASE WHEN stock_status = 'in_transit' THEN value ELSE 0 END) AS in_transit_value
                FROM scoped_ledger
                GROUP BY item_id, warehouse_id, storage_location_id, lot_id, serial_id,
                         ownership, owner_party_id
                HAVING SUM(quantity) > 0
            ),
            item_value AS (
                SELECT e.item_id, e.ownership, e.owner_party_id,
                       SUM(CASE WHEN e.stock_status IN ('available', 'quality_hold', 'blocked', 'in_transit') THEN e.value ELSE 0 END) AS value,
                       SUM(CASE WHEN e.stock_status IN ('available', 'quality_hold', 'blocked', 'in_transit') THEN e.quantity ELSE 0 END) AS quantity
                FROM inventory.stock_ledger_entries e
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @asOfExclusive
            """);

        if (itemId is { } valuationItem)
        {
            sql.AppendLine("                  AND e.item_id = @itemId");
        }

        AppendOwnershipFilter(sql, parameters, ownership, ownerPartyId);
        AppendActiveLedgerFilter(sql);

        sql.AppendLine(
            """
                GROUP BY e.item_id, e.ownership, e.owner_party_id
            ),
            reserved AS (
                SELECT r.item_id, r.warehouse_id, r.storage_location_id, r.lot_id, r.serial_id,
                       r.ownership, r.owner_party_id,
                       SUM(GREATEST(0, r.quantity - COALESCE(c.quantity, 0) - COALESCE(rel.quantity, 0))) AS reserved
                FROM inventory.reservations r
                LEFT JOIN (
                    SELECT reservation_id, SUM(quantity) AS quantity
                    FROM inventory.reservation_consumptions
                    WHERE tenant_id = @tenantId AND created_at < @asOfExclusive
                    GROUP BY reservation_id
                ) c ON c.reservation_id = r.id
                LEFT JOIN (
                    SELECT reservation_id, SUM(quantity) AS quantity
                    FROM inventory.reservation_releases
                    WHERE tenant_id = @tenantId AND created_at < @asOfExclusive
                    GROUP BY reservation_id
                ) rel ON rel.reservation_id = r.id
                WHERE r.tenant_id = @tenantId
                  AND r.legal_entity_id = @legalEntityId
                  AND r.created_at < @asOfExclusive
            """);

        if (warehouseId is { } reservedWarehouse)
        {
            sql.AppendLine("                  AND r.warehouse_id = @warehouseId");
        }

        if (itemId is { } reservedItem)
        {
            sql.AppendLine("                  AND r.item_id = @itemId");
        }

        if (ownership is { } reservedOwnership)
        {
            sql.AppendLine("                  AND r.ownership = @ownership");
        }

        if (ownerPartyId is { } reservedOwner)
        {
            sql.AppendLine("                  AND r.owner_party_id = @ownerPartyId");
        }

        sql.AppendLine(
            """
                GROUP BY r.item_id, r.warehouse_id, r.storage_location_id, r.lot_id, r.serial_id,
                         r.ownership, r.owner_party_id
            ),
            receipts AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id,
                       MAX(e.posted_at) AS last_receipt_at
                FROM inventory.stock_ledger_entries e
                JOIN inventory.stock_postings sp
                    ON sp.id = e.posting_id AND sp.tenant_id = e.tenant_id
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.quantity > 0
                  AND sp.kind IN ('goods_receipt', 'production_output', 'sales_return_receipt')
                  AND e.posted_at < @asOfExclusive
            """);

        if (warehouseId is { } receiptWarehouse)
        {
            sql.AppendLine("                  AND e.warehouse_id = @warehouseId");
        }

        if (itemId is { } receiptItem)
        {
            sql.AppendLine("                  AND e.item_id = @itemId");
        }

        AppendOwnershipFilter(sql, parameters, ownership, ownerPartyId);
        AppendActiveLedgerFilter(sql);

        sql.AppendLine(
            """
                GROUP BY e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                         e.ownership, e.owner_party_id
            )
            SELECT k.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), i.category_id,
                   COALESCE(i.base_uom_code, ''), k.warehouse_id, COALESCE(w.code, ''),
                   COALESCE(w.name, ''), k.storage_location_id, COALESCE(sl.code, ''),
                   COALESCE(sl.name, ''), k.lot_id, l.code, k.serial_id,
                   CASE
                       WHEN k.available_qty > 0 THEN 'available'
                       WHEN k.quality_hold_qty > 0 THEN 'quality_hold'
                       WHEN k.blocked_qty > 0 THEN 'blocked'
                       WHEN k.in_transit_qty > 0 THEN 'in_transit'
                       ELSE 'scrap'
                   END AS stock_status,
                   (k.available_qty + k.quality_hold_qty + k.blocked_qty) AS on_hand,
                   COALESCE(res.reserved, 0) AS reserved,
                   k.quality_hold_qty, k.blocked_qty, k.in_transit_qty, k.scrap_qty,
                   k.available_value, k.quality_hold_value, k.blocked_value, k.in_transit_value,
                   CASE WHEN iv.quantity > 0 THEN iv.value / iv.quantity ELSE 0 END AS unit_cost,
                   (k.available_value + k.quality_hold_value + k.blocked_value + k.in_transit_value) AS value,
                   lr.last_receipt_at, k.ownership, k.owner_party_id
            FROM keyed k
            LEFT JOIN masterdata.items i ON i.id = k.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = k.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl ON sl.id = k.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.lots l ON l.id = k.lot_id AND l.tenant_id = @tenantId
            LEFT JOIN reserved res ON res.item_id = k.item_id
                AND res.warehouse_id = k.warehouse_id
                AND res.storage_location_id = k.storage_location_id
                AND res.lot_id IS NOT DISTINCT FROM k.lot_id
                AND res.serial_id IS NOT DISTINCT FROM k.serial_id
                AND res.ownership = k.ownership
                AND res.owner_party_id IS NOT DISTINCT FROM k.owner_party_id
            LEFT JOIN item_value iv ON iv.item_id = k.item_id
                AND iv.ownership = k.ownership
                AND iv.owner_party_id IS NOT DISTINCT FROM k.owner_party_id
            LEFT JOIN receipts lr ON lr.item_id = k.item_id
                AND lr.warehouse_id = k.warehouse_id
                AND lr.storage_location_id = k.storage_location_id
                AND lr.lot_id IS NOT DISTINCT FROM k.lot_id
                AND lr.serial_id IS NOT DISTINCT FROM k.serial_id
                AND lr.ownership = k.ownership
                AND lr.owner_party_id IS NOT DISTINCT FROM k.owner_party_id
            ORDER BY i.code, k.warehouse_id, k.storage_location_id, k.lot_id, k.serial_id
            """);

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new BalanceEntry(
                legalEntityId,
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.OptionalIdentifier(3),
                reader.Text(4),
                reader.Identifier(5),
                reader.Text(6),
                reader.Text(7),
                reader.Identifier(8),
                reader.Text(9),
                reader.Text(10),
                reader.OptionalIdentifier(11),
                reader.OptionalText(12),
                reader.OptionalIdentifier(13),
                reader.Text(14),
                reader.Number(15),
                reader.Number(16),
                reader.Number(17),
                reader.Number(18),
                reader.Number(19),
                reader.Number(20),
                reader.Number(21),
                reader.Number(22),
                reader.Number(23),
                reader.Number(24),
                reader.Number(25),
                reader.Number(26),
                reader.OptionalTimestamp(27),
                reader.Text(28),
                reader.OptionalIdentifier(29)),
            cancellationToken);
    }

    private static async Task<List<MovementEntry>> MovementsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        Guid? itemId,
        Guid? warehouseId,
        Guid? lotId,
        Guid? serialId,
        string? stockStatus,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH scoped AS (
                SELECT e.id, e.legal_entity_id, e.item_id, e.warehouse_id, e.storage_location_id,
                       e.lot_id, e.serial_id, e.ownership, e.owner_party_id, e.stock_status,
                       e.quantity, e.value, e.currency,
                       e.source_module, e.source_type, e.source_id, e.document_number, e.posted_at,
                       COALESCE(sp.kind, e.source_type) AS movement_type,
                       SUM(e.quantity) OVER (
                           PARTITION BY e.item_id, e.warehouse_id, e.storage_location_id,
                                        e.lot_id, e.serial_id, e.ownership, e.owner_party_id,
                                        e.stock_status
                           ORDER BY e.posted_at, e.id
                           ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
                       ) AS running_quantity
                FROM inventory.stock_ledger_entries e
                LEFT JOIN inventory.stock_postings sp
                    ON sp.id = e.posting_id AND sp.tenant_id = e.tenant_id
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @toInstant
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@toInstant", toInstant),
            new("@fromInstant", fromInstant),
        };

        if (itemId is { } item)
        {
            sql.AppendLine("                  AND e.item_id = @itemId");
            parameters.Add(new ReportParameter("@itemId", item));
        }

        if (warehouseId is { } warehouse)
        {
            sql.AppendLine("                  AND e.warehouse_id = @warehouseId");
            parameters.Add(new ReportParameter("@warehouseId", warehouse));
        }

        if (lotId is { } lot)
        {
            sql.AppendLine("                  AND e.lot_id = @lotId");
            parameters.Add(new ReportParameter("@lotId", lot));
        }

        if (serialId is { } serial)
        {
            sql.AppendLine("                  AND e.serial_id = @serialId");
            parameters.Add(new ReportParameter("@serialId", serial));
        }

        if (stockStatus is { } status)
        {
            sql.AppendLine("                  AND e.stock_status = @stockStatus");
            parameters.Add(new ReportParameter("@stockStatus", status));
        }

        AppendOwnershipFilter(sql, parameters, ownership, ownerPartyId);
        AppendActiveLedgerFilter(sql);

        sql.AppendLine(
            """
            )
            SELECT s.id, s.legal_entity_id, s.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(i.base_uom_code, ''), s.warehouse_id, COALESCE(w.code, ''),
                   COALESCE(w.name, ''), s.storage_location_id, COALESCE(sl.code, ''),
                   COALESCE(sl.name, ''), s.lot_id, l.code, s.serial_id, s.stock_status,
                   s.movement_type, s.source_module, s.source_type, s.source_id, s.document_number,
                   s.quantity, s.value, s.currency, s.running_quantity, s.posted_at,
                   s.ownership, s.owner_party_id
            FROM scoped s
            LEFT JOIN masterdata.items i ON i.id = s.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = s.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl
                ON sl.id = s.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.lots l ON l.id = s.lot_id AND l.tenant_id = @tenantId
            WHERE s.posted_at >= @fromInstant
            ORDER BY s.posted_at, s.id
            """);

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new MovementEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Text(5),
                reader.Identifier(6),
                reader.Text(7),
                reader.Text(8),
                reader.Identifier(9),
                reader.Text(10),
                reader.Text(11),
                reader.OptionalIdentifier(12),
                reader.OptionalText(13),
                reader.OptionalIdentifier(14),
                reader.Text(15),
                reader.Text(16),
                reader.Text(17),
                reader.Text(18),
                reader.Identifier(19),
                reader.Text(20),
                reader.Number(21),
                reader.Number(22),
                reader.Text(23),
                reader.Number(24),
                reader.Timestamp(25),
                reader.Text(26),
                reader.OptionalIdentifier(27)),
            cancellationToken);
    }

    private static async Task<List<AgingEntry>> AgingAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly asOf,
        DateTimeOffset asOfExclusive,
        string timeZone,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH scoped_ledger AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id, e.stock_status, e.quantity, e.value
                FROM inventory.stock_ledger_entries e
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @asOfExclusive
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@asOfExclusive", asOfExclusive),
        };

        if (warehouseId is { } warehouse)
        {
            sql.AppendLine("                  AND e.warehouse_id = @warehouseId");
            parameters.Add(new ReportParameter("@warehouseId", warehouse));
        }

        if (itemId is { } item)
        {
            sql.AppendLine("                  AND e.item_id = @itemId");
            parameters.Add(new ReportParameter("@itemId", item));
        }

        AppendOwnershipFilter(sql, parameters, ownership, ownerPartyId);
        AppendActiveLedgerFilter(sql);

        sql.AppendLine(
            """
            ),
            on_hand AS (
                SELECT item_id, warehouse_id, storage_location_id, lot_id, serial_id,
                       ownership, owner_party_id, stock_status,
                       SUM(quantity) AS quantity,
                       SUM(CASE WHEN stock_status = 'scrap' THEN 0::numeric ELSE value END) AS value
                FROM scoped_ledger
                WHERE stock_status <> 'in_transit'
                GROUP BY item_id, warehouse_id, storage_location_id, lot_id, serial_id,
                         ownership, owner_party_id, stock_status
                HAVING SUM(quantity) > 0
            ),
            receipts AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id, e.stock_status, MAX(e.posted_at) AS last_receipt_at
                FROM inventory.stock_ledger_entries e
                JOIN inventory.stock_postings sp
                    ON sp.id = e.posting_id AND sp.tenant_id = e.tenant_id
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.quantity > 0
                  AND sp.kind IN ('goods_receipt', 'production_output', 'sales_return_receipt')
                  AND e.posted_at < @asOfExclusive
            """);

        if (warehouseId is { } receiptWarehouse)
        {
            sql.AppendLine("                  AND e.warehouse_id = @warehouseId");
        }

        if (itemId is { } receiptItem)
        {
            sql.AppendLine("                  AND e.item_id = @itemId");
        }

        AppendOwnershipFilter(sql, parameters, ownership, ownerPartyId);
        AppendActiveLedgerFilter(sql);

        sql.AppendLine(
            """
                GROUP BY e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                         e.ownership, e.owner_party_id, e.stock_status
            )
            SELECT b.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), i.category_id,
                   COALESCE(i.base_uom_code, ''), b.warehouse_id, COALESCE(w.code, ''),
                   COALESCE(w.name, ''), b.storage_location_id, COALESCE(sl.code, ''),
                   COALESCE(sl.name, ''), b.lot_id, l.code, b.serial_id,
                   b.stock_status, b.quantity, b.value, r.last_receipt_at,
                   b.ownership, b.owner_party_id
            FROM on_hand b
            LEFT JOIN receipts r ON r.item_id = b.item_id
                AND r.warehouse_id = b.warehouse_id
                AND r.storage_location_id = b.storage_location_id
                AND r.lot_id IS NOT DISTINCT FROM b.lot_id
                AND r.serial_id IS NOT DISTINCT FROM b.serial_id
                AND r.stock_status = b.stock_status
                AND r.ownership = b.ownership
                AND r.owner_party_id IS NOT DISTINCT FROM b.owner_party_id
            LEFT JOIN masterdata.items i ON i.id = b.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = b.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl
                ON sl.id = b.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.lots l ON l.id = b.lot_id AND l.tenant_id = @tenantId
            ORDER BY i.code, b.warehouse_id, b.storage_location_id, b.lot_id, b.serial_id, b.stock_status
            """);

        var rows = await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new AgingRawEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.OptionalIdentifier(3),
                reader.Text(4),
                reader.Identifier(5),
                reader.Text(6),
                reader.Text(7),
                reader.Identifier(8),
                reader.Text(9),
                reader.Text(10),
                reader.OptionalIdentifier(11),
                reader.OptionalText(12),
                reader.OptionalIdentifier(13),
                reader.Text(14),
                reader.Number(15),
                reader.Number(16),
                reader.OptionalTimestamp(17),
                reader.Text(18),
                reader.OptionalIdentifier(19)),
            cancellationToken);

        return rows.Select(row =>
        {
            var lastReceiptDate = row.LastReceiptAt is { } timestamp
                ? ReportTime.LocalDate(timestamp, timeZone)
                : (DateOnly?)null;
            var daysSinceReceipt = lastReceiptDate is { } receiptDate
                ? Math.Max(0, asOf.DayNumber - receiptDate.DayNumber)
                : 0;
            var value = row.StockStatus == "scrap" ? 0m : Amounts.RoundMoney(row.Value);

            return new AgingEntry(
                legalEntityId,
                row.ItemId,
                row.ItemCode,
                row.ItemName,
                row.ItemCategoryId,
                row.Uom,
                row.WarehouseId,
                row.WarehouseCode,
                row.WarehouseName,
                row.StorageLocationId,
                row.StorageLocationCode,
                row.StorageLocationName,
                row.LotId,
                row.LotCode,
                row.SerialId,
                row.StockStatus,
                Amounts.RoundQuantity(row.Quantity),
                value,
                lastReceiptDate,
                daysSinceReceipt,
                BucketFor(daysSinceReceipt),
                row.Ownership,
                row.OwnerPartyId);
        }).ToList();
    }

    private static async Task<LotEntry?> LotAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid lotId,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT l.id, l.code, l.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   l.created_at, l.expires_at,
                   COALESCE((SELECT SUM(e.quantity) FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)), 0),
                   COALESCE(i.base_uom_code, ''),
                   COALESCE((SELECT e.stock_status FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at DESC, e.id DESC LIMIT 1), ''),
                   COALESCE((SELECT e.source_module FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at, e.id LIMIT 1), ''),
                   COALESCE((SELECT e.source_type FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at, e.id LIMIT 1), ''),
                   COALESCE((SELECT e.source_id FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at, e.id LIMIT 1), '00000000-0000-0000-0000-000000000000'::uuid)
            FROM inventory.lots l
            LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = l.tenant_id
            WHERE l.tenant_id = @tenantId
              AND l.id = @lotId
              AND (
                  EXISTS (SELECT 1 FROM inventory.stock_ledger_entries e
                          WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                            AND e.lot_id = l.id AND e.posted_at < @toInstant)
                  OR EXISTS (SELECT 1 FROM inventory.lot_genealogy g
                             WHERE g.tenant_id = l.tenant_id AND g.legal_entity_id = @legalEntityId
                               AND (g.input_lot_id = l.id OR g.output_lot_id = l.id)
                               AND g.created_at < @toInstant))
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@lotId", lotId),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new LotEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Timestamp(5),
                reader.OptionalTimestamp(6),
                reader.Number(7),
                reader.Text(8),
                reader.Text(9),
                reader.Text(10),
                reader.Text(11),
                reader.Identifier(12)),
            cancellationToken);

        return rows.Count == 0 ? null : rows[0];
    }

    private static async Task<List<LotGenealogyLink>> GenealogyAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid lotId,
        bool backward,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        var sql = backward
            ? """
              WITH RECURSIVE walk AS (
                  SELECT g.input_lot_id AS lot_id, 1 AS depth, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, ARRAY[g.output_lot_id, g.input_lot_id] AS path
                  FROM inventory.lot_genealogy g
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.output_lot_id = @lotId
                    AND g.created_at < @toInstant
                  UNION ALL
                  SELECT g.input_lot_id, w.depth + 1, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, w.path || g.input_lot_id
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.output_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.created_at < @toInstant
                    AND w.depth < 20
                    AND NOT (g.input_lot_id = ANY(w.path))
              )
              SELECT DISTINCT ON (w.lot_id)
                     w.lot_id, COALESCE(l.code, ''), COALESCE(l.item_id, '00000000-0000-0000-0000-000000000000'::uuid),
                     COALESCE(i.code, ''), COALESCE(i.name, ''), w.depth, w.quantity, w.uom,
                     w.source_module, w.source_type, w.source_id, w.production_order_id, w.created_at
              FROM walk w
              JOIN inventory.lots l ON l.id = w.lot_id AND l.tenant_id = @tenantId
              LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = @tenantId
              ORDER BY w.lot_id, w.depth
              """
            : """
              WITH RECURSIVE walk AS (
                  SELECT g.output_lot_id AS lot_id, 1 AS depth, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, ARRAY[g.input_lot_id, g.output_lot_id] AS path
                  FROM inventory.lot_genealogy g
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.input_lot_id = @lotId
                    AND g.created_at < @toInstant
                  UNION ALL
                  SELECT g.output_lot_id, w.depth + 1, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, w.path || g.output_lot_id
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.input_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.created_at < @toInstant
                    AND w.depth < 20
                    AND NOT (g.output_lot_id = ANY(w.path))
              )
              SELECT DISTINCT ON (w.lot_id)
                     w.lot_id, COALESCE(l.code, ''), COALESCE(l.item_id, '00000000-0000-0000-0000-000000000000'::uuid),
                     COALESCE(i.code, ''), COALESCE(i.name, ''), w.depth, w.quantity, w.uom,
                     w.source_module, w.source_type, w.source_id, w.production_order_id, w.created_at
              FROM walk w
              JOIN inventory.lots l ON l.id = w.lot_id AND l.tenant_id = @tenantId
              LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = @tenantId
              ORDER BY w.lot_id, w.depth
              """;

        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@lotId", lotId),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new GenealogyEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Integer(5),
                reader.Number(6),
                reader.Text(7),
                reader.Text(8),
                reader.Text(9),
                reader.Identifier(10),
                reader.OptionalIdentifier(11),
                reader.Timestamp(12)),
            cancellationToken);

        return rows
            .OrderBy(row => row.Depth)
            .ThenBy(row => row.LotCode, StringComparer.Ordinal)
            .Select(row => new LotGenealogyLink(
                backward ? "parent" : "child",
                row.Depth,
                row.LotId,
                row.LotCode,
                row.ItemId,
                row.ItemCode,
                row.ItemName,
                ReportFormat.Quantity(row.Quantity, row.Uom),
                row.SourceModule,
                row.SourceType,
                row.SourceId,
                row.ProductionOrderId,
                row.CreatedAt))
            .ToList();
    }

    private static string BucketFor(int days) => days switch
    {
        <= 30 => "0_30",
        <= 60 => "31_60",
        <= 90 => "61_90",
        <= 180 => "91_180",
        _ => "over_180",
    };

    private sealed record BalanceEntry(
        Guid LegalEntityId,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        Guid? ItemCategoryId,
        string Uom,
        Guid WarehouseId,
        string WarehouseCode,
        string WarehouseName,
        Guid StorageLocationId,
        string StorageLocationCode,
        string StorageLocationName,
        Guid? LotId,
        string? LotCode,
        Guid? SerialId,
        string StockStatus,
        decimal OnHand,
        decimal Reserved,
        decimal QualityHold,
        decimal Blocked,
        decimal InTransit,
        decimal Scrap,
        decimal AvailableValue,
        decimal QualityHoldValue,
        decimal BlockedValue,
        decimal InTransitValue,
        decimal UnitCost,
        decimal Value,
        DateTimeOffset? LastReceiptAt,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record MovementEntry(
        Guid MovementId,
        Guid LegalEntityId,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        Guid WarehouseId,
        string WarehouseCode,
        string WarehouseName,
        Guid StorageLocationId,
        string StorageLocationCode,
        string StorageLocationName,
        Guid? LotId,
        string? LotCode,
        Guid? SerialId,
        string StockStatus,
        string MovementType,
        string SourceModule,
        string SourceType,
        Guid SourceId,
        string DocumentNumber,
        decimal Quantity,
        decimal Value,
        string Currency,
        decimal RunningQuantity,
        DateTimeOffset PostedAt,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record AgingRawEntry(
        Guid ItemId,
        string ItemCode,
        string ItemName,
        Guid? ItemCategoryId,
        string Uom,
        Guid WarehouseId,
        string WarehouseCode,
        string WarehouseName,
        Guid StorageLocationId,
        string StorageLocationCode,
        string StorageLocationName,
        Guid? LotId,
        string? LotCode,
        Guid? SerialId,
        string StockStatus,
        decimal Quantity,
        decimal Value,
        DateTimeOffset? LastReceiptAt,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record AgingEntry(
        Guid LegalEntityId,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        Guid? ItemCategoryId,
        string Uom,
        Guid WarehouseId,
        string WarehouseCode,
        string WarehouseName,
        Guid StorageLocationId,
        string StorageLocationCode,
        string StorageLocationName,
        Guid? LotId,
        string? LotCode,
        Guid? SerialId,
        string StockStatus,
        decimal Quantity,
        decimal Value,
        DateOnly? LastReceiptDate,
        int DaysSinceReceipt,
        string Bucket,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record LotEntry(
        Guid LotId,
        string Code,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        DateTimeOffset CreatedAt,
        DateTimeOffset? ExpiresAt,
        decimal Quantity,
        string Uom,
        string StockStatus,
        string SourceModule,
        string SourceType,
        Guid SourceId);

    private sealed record GenealogyEntry(
        Guid LotId,
        string LotCode,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        int Depth,
        decimal Quantity,
        string Uom,
        string SourceModule,
        string SourceType,
        Guid SourceId,
        Guid? ProductionOrderId,
        DateTimeOffset CreatedAt);
}
