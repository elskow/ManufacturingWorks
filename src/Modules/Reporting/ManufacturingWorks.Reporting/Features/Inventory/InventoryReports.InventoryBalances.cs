using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> InventoryBalances(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var reportDate = ReportScope.AsOfOrFallback(asOf);
        var currency = scope.Entity?.BaseCurrency ?? "";

        StockAgingReconciliation Reconciliation(decimal valuationTotal, decimal controlBalance)
        {
            var difference = Amounts.RoundMoney(valuationTotal - controlBalance);
            var reconciled = difference == 0m;

            return new StockAgingReconciliation(
                ReportFormat.Money(valuationTotal, currency),
                ReportFormat.Money(controlBalance, currency),
                ReportFormat.Money(difference, currency),
                reconciled,
                reconciled ? null : "REPORTING_RECONCILIATION_MISMATCH",
                "Accounting");
        }

        InventoryBalanceReport Build(
            IReadOnlyList<InventoryBalanceRow> rows,
            IReadOnlyList<StockStatusTotal> totals,
            decimal totalValue,
            StockAgingReconciliation reconciliation) =>
            new(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
                    "Inventory",
                    reportDate,
                    rows.Count),
                rows,
                totals,
                ReportFormat.Money(totalValue, currency),
                reconciliation);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([], [], 0m, Reconciliation(0m, 0m)), [scope.RequestedEntityId]);
        }

        var entity = scope.Entity;
        reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        await ReportScope.ValidateFiltersAsync(
            database,
            session.RequiredTenantId,
            [entity.LegalEntityId],
            warehouseId,
            itemId,
            null,
            null,
            null,
            null,
            cancellationToken);
        var normalizedOwnership = ReportScope.Ownership(ownership);
        var (_, asOfExclusive) = ReportTime.UtcDay(reportDate, entity.TimeZone);
        var entries = await BalancesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            asOfExclusive,
            warehouseId,
            itemId,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);
        var rows = entries
            .Select(entry => new InventoryBalanceRow(
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
                entry.ItemCategoryId,
                entry.Uom,
                entry.WarehouseId,
                entry.WarehouseCode,
                entry.WarehouseName,
                entry.StorageLocationId,
                entry.StorageLocationCode,
                entry.StorageLocationName,
                entry.LotId,
                entry.LotCode,
                entry.SerialId,
                entry.StockStatus,
                entry.Ownership,
                entry.OwnerPartyId,
                ReportFormat.Quantity(entry.OnHand, entry.Uom),
                ReportFormat.Quantity(entry.Reserved, entry.Uom),
                ReportFormat.Quantity(entry.QualityHold, entry.Uom),
                ReportFormat.Quantity(entry.Blocked, entry.Uom),
                ReportFormat.Quantity(entry.InTransit, entry.Uom),
                ReportFormat.Quantity(entry.Scrap, entry.Uom),
                ReportFormat.Money(entry.UnitCost, currency),
                ReportFormat.Money(entry.Value, currency),
                entry.LastReceiptAt is { } lastReceipt
                    ? ReportTime.LocalDate(lastReceipt, entity.TimeZone)
                    : null))
            .ToList();

        var statusValues = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["available"] = entries.Sum(entry => entry.AvailableValue),
            ["quality_hold"] = entries.Sum(entry => entry.QualityHoldValue),
            ["blocked"] = entries.Sum(entry => entry.BlockedValue),
            ["in_transit"] = entries.Sum(entry => entry.InTransitValue),
            ["scrap"] = 0m
        };
        var totals = new[]
            {
                ("available", entries.Where(entry => entry.OnHand - entry.QualityHold - entry.Blocked > 0).Sum(entry => entry.OnHand - entry.QualityHold - entry.Blocked)),
                ("quality_hold", entries.Sum(entry => entry.QualityHold)),
                ("blocked", entries.Sum(entry => entry.Blocked)),
                ("in_transit", entries.Sum(entry => entry.InTransit)),
                ("scrap", entries.Sum(entry => entry.Scrap))
            }
            .Where(status => status.Item2 > 0m)
            .Select(status => new StockStatusTotal(
                status.Item1,
                entries.Count(entry => StatusQuantity(entry, status.Item1) > 0m),
                ReportFormat.Quantity(
                    status.Item2,
                    AggregateUom(entries
                        .Where(entry => StatusQuantity(entry, status.Item1) > 0m)
                        .Select(entry => entry.Uom))),
                ReportFormat.Money(statusValues[status.Item1], currency)))
            .OrderBy(total => total.Status, StringComparer.Ordinal)
            .ToList();

        var valuationTotal = Amounts.RoundMoney(entries.Sum(entry => entry.Value));
        var read = await AccountingSource.ReadAsync(
            token => accounting.GetControlBalances(
                new ControlBalancesQuery(
                    session.RequiredTenantId,
                    entity.LegalEntityId,
                    reportDate,
                    currency,
                    ["inventory"]),
                token),
            cancellationToken);

        if (!read.Available || read.Value is null)
        {
            return ReportFailures.SourceUnavailable(Build([], [], 0m, Reconciliation(0m, 0m)));
        }

        var controlBalance = Amounts.RoundMoney(read.Value.Rows
            .Where(row => string.Equals(row.ControlKind, "inventory", StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Balance));

        return Results.Ok(Build(rows, totals, valuationTotal, Reconciliation(valuationTotal, controlBalance)));
    }

    private static decimal StatusQuantity(BalanceEntry entry, string status) => status switch
    {
        "available" => entry.OnHand - entry.QualityHold - entry.Blocked,
        "quality_hold" => entry.QualityHold,
        "blocked" => entry.Blocked,
        "in_transit" => entry.InTransit,
        "scrap" => entry.Scrap,
        _ => 0m
    };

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
            new("@asOfExclusive", asOfExclusive)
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
}
