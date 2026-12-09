using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static class InventoryReports
{
    private static readonly string[] BucketOrder = ["0_30", "31_60", "61_90", "91_180", "over_180"];

    internal static async Task<IResult> InventoryBalances(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? warehouseId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entity = await ReportScope.Entity(legalEntities, legalEntityId, cancellationToken);
        var reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        var entries = await BalancesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            warehouseId,
            cancellationToken);

        var currency = entity.BaseCurrency;
        var rows = entries
            .Select(entry => new InventoryBalanceRow(
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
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
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                ReportFormat.Money(entry.AverageCost, currency),
                ReportFormat.Money(entry.Value, currency)))
            .ToList();

        var totals = entries
            .GroupBy(entry => entry.StockStatus)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new StockStatusTotal(
                group.Key,
                group.Count(),
                ReportFormat.Quantity(group.Sum(entry => entry.Quantity), ""),
                ReportFormat.Money(group.Sum(entry => entry.Value), currency)))
            .ToList();

        return Results.Ok(new InventoryBalanceReport(
            ReportScope.Envelope(
                session.RequiredTenantId,
                [entity],
                "Inventory",
                reportDate,
                rows.Count),
            rows,
            totals,
            ReportFormat.Money(entries.Sum(entry => entry.Value), currency)));
    }

    internal static async Task<IResult> InventoryMovements(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        Guid? itemId,
        Guid? warehouseId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entity = await ReportScope.Entity(legalEntities, legalEntityId, cancellationToken);
        var (fromDate, toDate) = ReportScope.Period(from, to);
        var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
        var entries = await MovementsAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            fromInstant,
            toInstant,
            itemId,
            warehouseId,
            cancellationToken);

        var rows = entries
            .Select(entry => new InventoryMovementRow(
                entry.MovementId,
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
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
                entry.MovementType,
                entry.SourceModule,
                entry.SourceType,
                entry.SourceId,
                entry.DocumentNumber,
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                ReportFormat.Money(entry.Value, entry.Currency),
                ReportFormat.Quantity(entry.RunningQuantity, entry.Uom),
                entry.PostedAt))
            .ToList();

        return Results.Ok(new InventoryMovementReport(
            ReportScope.Envelope(
                session.RequiredTenantId,
                [entity],
                "Inventory",
                toDate,
                rows.Count),
            fromDate,
            toDate,
            rows));
    }

    internal static async Task<IResult> StockAging(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entity = await ReportScope.Entity(legalEntities, legalEntityId, cancellationToken);
        var reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        var (_, asOfExclusive) = ReportTime.UtcDay(reportDate, entity.TimeZone);
        var entries = await AgingAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            reportDate,
            asOfExclusive,
            entity.TimeZone,
            cancellationToken);

        var currency = entity.BaseCurrency;
        var rows = entries
            .Select(entry => new StockAgingRow(
                entry.LegalEntityId,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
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
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                ReportFormat.Money(entry.Value, currency),
                entry.LastReceiptDate,
                entry.DaysSinceReceipt,
                entry.Bucket))
            .ToList();

        var buckets = BucketOrder
            .Select(bucket =>
            {
                var bucketEntries = entries.Where(entry => entry.Bucket == bucket).ToList();

                return new StockAgingBucket(
                    bucket,
                    bucketEntries.Count,
                    ReportFormat.Quantity(bucketEntries.Sum(entry => entry.Quantity), ""),
                    ReportFormat.Money(bucketEntries.Sum(entry => entry.Value), currency));
            })
            .ToList();

        var valuationTotal = ReportFormat.RoundMoney(entries.Sum(entry => entry.Value));
        var controlBalance = ReportFormat.RoundMoney(await InventoryControlBalanceAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            reportDate,
            cancellationToken));
        var difference = ReportFormat.RoundMoney(valuationTotal - controlBalance);
        var reconciled = difference == 0m;

        return Results.Ok(new StockAgingReport(
            ReportScope.Envelope(
                session.RequiredTenantId,
                [entity],
                "Inventory",
                reportDate,
                rows.Count),
            reportDate,
            rows,
            buckets,
            new StockAgingReconciliation(
                ReportFormat.Money(valuationTotal, currency),
                ReportFormat.Money(controlBalance, currency),
                ReportFormat.Money(difference, currency),
                reconciled,
                reconciled ? null : "REPORTING_RECONCILIATION_MISMATCH",
                "Accounting")));
    }

    internal static async Task<IResult> LotGenealogy(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? lotId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entity = await ReportScope.Entity(legalEntities, legalEntityId, cancellationToken);

        if (lotId is null || lotId.Value == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "lotId is required.",
                new Dictionary<string, string> { ["lotId"] = "Required." });
        }

        var tenantId = session.RequiredTenantId;
        var lot = await LotAsync(database, tenantId, lotId.Value, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The lot is outside the session tenant.");

        var parents = await GenealogyAsync(
            database,
            tenantId,
            entity.LegalEntityId,
            lotId.Value,
            true,
            cancellationToken);
        var children = await GenealogyAsync(
            database,
            tenantId,
            entity.LegalEntityId,
            lotId.Value,
            false,
            cancellationToken);
        var maxDepth = parents.Concat(children).Select(link => link.Depth).DefaultIfEmpty(0).Max();
        var truncated = maxDepth >= 20;

        return Results.Ok(new LotGenealogyReport(
            ReportScope.Envelope(
                tenantId,
                [entity],
                "Inventory",
                ReportTime.Today(entity.TimeZone),
                parents.Count + children.Count),
            new LotGenealogyLot(
                lot.LotId,
                lot.Code,
                lot.ItemId,
                lot.ItemCode,
                lot.ItemName,
                lot.CreatedAt,
                lot.ExpiresAt),
            parents,
            children,
            truncated,
            maxDepth));
    }

    private static async Task<List<BalanceEntry>> BalancesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid? warehouseId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT b.legal_entity_id, b.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(i.base_uom_code, ''), b.warehouse_id, COALESCE(w.code, ''),
                   COALESCE(w.name, ''), b.storage_location_id, COALESCE(sl.code, ''),
                   COALESCE(sl.name, ''), b.lot_id, l.code, b.serial_id, b.stock_status,
                   b.quantity, b.average_cost, b.value
            FROM inventory.stock_balances b
            LEFT JOIN masterdata.items i ON i.id = b.item_id AND i.tenant_id = b.tenant_id
            LEFT JOIN platform.warehouses w ON w.id = b.warehouse_id AND w.tenant_id = b.tenant_id
            LEFT JOIN platform.storage_locations sl ON sl.id = b.storage_location_id AND sl.tenant_id = b.tenant_id
            LEFT JOIN inventory.lots l ON l.id = b.lot_id AND l.tenant_id = b.tenant_id
            WHERE b.tenant_id = @tenantId
              AND b.legal_entity_id = @legalEntityId
              AND b.quantity > 0
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
        };

        if (warehouseId is { } warehouse)
        {
            sql.AppendLine("  AND b.warehouse_id = @warehouseId");
            parameters.Add(new ReportParameter("@warehouseId", warehouse));
        }

        sql.AppendLine().AppendLine("ORDER BY i.code, b.warehouse_id, b.storage_location_id, b.stock_status, b.lot_id");

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new BalanceEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Text(3),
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
                reader.Number(17)),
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
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH scoped AS (
                SELECT e.id, e.legal_entity_id, e.item_id, e.warehouse_id, e.storage_location_id,
                       e.lot_id, e.serial_id, e.stock_status, e.quantity, e.value, e.currency,
                       e.source_module, e.source_type, e.source_id, e.document_number, e.posted_at,
                       COALESCE(sp.kind, e.source_type) AS movement_type,
                       SUM(e.quantity) OVER (
                           PARTITION BY e.item_id, e.warehouse_id, e.storage_location_id,
                                        e.lot_id, e.serial_id, e.stock_status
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
            sql.AppendLine("  AND e.item_id = @itemId");
            parameters.Add(new ReportParameter("@itemId", item));
        }

        if (warehouseId is { } warehouse)
        {
            sql.AppendLine("  AND e.warehouse_id = @warehouseId");
            parameters.Add(new ReportParameter("@warehouseId", warehouse));
        }

        sql.AppendLine(
            """
            )
            SELECT s.id, s.legal_entity_id, s.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(i.base_uom_code, ''), s.warehouse_id, COALESCE(w.code, ''),
                   COALESCE(w.name, ''), s.storage_location_id, COALESCE(sl.code, ''),
                   COALESCE(sl.name, ''), s.lot_id, l.code, s.serial_id, s.stock_status,
                   s.movement_type, s.source_module, s.source_type, s.source_id, s.document_number,
                   s.quantity, s.value, s.currency, s.running_quantity, s.posted_at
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
                reader.Timestamp(25)),
            cancellationToken);
    }

    private static async Task<List<AgingEntry>> AgingAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly asOf,
        DateTimeOffset asOfExclusive,
        string timeZone,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            WITH on_hand AS (
                SELECT b.item_id, b.warehouse_id, b.storage_location_id, b.lot_id, b.serial_id,
                       b.stock_status, b.quantity, b.average_cost
                FROM inventory.stock_balances b
                WHERE b.tenant_id = @tenantId
                  AND b.legal_entity_id = @legalEntityId
                  AND b.quantity > 0
                  AND b.stock_status <> 'in_transit'
            ),
            receipts AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.stock_status, MAX(e.posted_at) AS last_receipt_at
                FROM inventory.stock_ledger_entries e
                JOIN inventory.stock_postings sp
                    ON sp.id = e.posting_id AND sp.tenant_id = e.tenant_id
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.quantity > 0
                  AND sp.kind IN ('goods_receipt', 'production_output', 'sales_return_receipt')
                  AND e.posted_at < @asOfExclusive
                GROUP BY e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                         e.stock_status
            )
            SELECT b.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), COALESCE(i.base_uom_code, ''),
                   b.warehouse_id, COALESCE(w.code, ''), COALESCE(w.name, ''), b.storage_location_id,
                   COALESCE(sl.code, ''), COALESCE(sl.name, ''), b.lot_id, l.code, b.serial_id,
                   b.stock_status, b.quantity, b.average_cost, r.last_receipt_at
            FROM on_hand b
            LEFT JOIN receipts r ON r.item_id = b.item_id
                AND r.warehouse_id = b.warehouse_id
                AND r.storage_location_id = b.storage_location_id
                AND r.lot_id IS NOT DISTINCT FROM b.lot_id
                AND r.serial_id IS NOT DISTINCT FROM b.serial_id
                AND r.stock_status = b.stock_status
            LEFT JOIN masterdata.items i ON i.id = b.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = b.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl
                ON sl.id = b.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.lots l ON l.id = b.lot_id AND l.tenant_id = @tenantId
            ORDER BY i.code, b.warehouse_id, b.storage_location_id, b.lot_id, b.serial_id, b.stock_status
            """;
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@asOfExclusive", asOfExclusive),
        };
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            parameters,
            reader => new AgingRawEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Identifier(4),
                reader.Text(5),
                reader.Text(6),
                reader.Identifier(7),
                reader.Text(8),
                reader.Text(9),
                reader.OptionalIdentifier(10),
                reader.OptionalText(11),
                reader.OptionalIdentifier(12),
                reader.Text(13),
                reader.Number(14),
                reader.Number(15),
                reader.OptionalTimestamp(16)),
            cancellationToken);

        return rows.Select(row =>
        {
            var lastReceiptDate = row.LastReceiptAt is { } timestamp
                ? ReportTime.LocalDate(timestamp, timeZone)
                : (DateOnly?)null;
            var daysSinceReceipt = lastReceiptDate is { } receiptDate
                ? Math.Max(0, asOf.DayNumber - receiptDate.DayNumber)
                : 0;
            var value = ReportFormat.RoundQuantity(row.Quantity * row.AverageCost);

            return new AgingEntry(
                legalEntityId,
                row.ItemId,
                row.ItemCode,
                row.ItemName,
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
                row.Quantity,
                value,
                lastReceiptDate,
                daysSinceReceipt,
                BucketFor(daysSinceReceipt));
        }).ToList();
    }

    private static async Task<decimal> InventoryControlBalanceAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT COALESCE(SUM(jl.debit - jl.credit), 0)
            FROM accounting.journal_lines jl
            JOIN accounting.journal_entries je
                ON je.id = jl.journal_entry_id AND je.tenant_id = jl.tenant_id
            JOIN accounting.accounts a ON a.id = jl.account_id AND a.tenant_id = jl.tenant_id
            WHERE jl.tenant_id = @tenantId
              AND je.legal_entity_id = @legalEntityId
              AND je.status = 'posted'
              AND je.entry_date <= @asOf
              AND a.is_control
              AND lower(COALESCE(a.control_kind, '')) = 'inventory'
            """;

        return await ReportingQuery.ScalarAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@asOf", asOf),
            ],
            cancellationToken);
    }

    private static async Task<LotEntry?> LotAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid lotId,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT l.id, l.code, l.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   l.created_at, l.expires_at
            FROM inventory.lots l
            LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = l.tenant_id
            WHERE l.tenant_id = @tenantId AND l.id = @lotId
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@lotId", lotId),
            ],
            reader => new LotEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Timestamp(5),
                reader.OptionalTimestamp(6)),
            cancellationToken);

        return rows.Count == 0 ? null : rows[0];
    }

    private static async Task<List<LotGenealogyLink>> GenealogyAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid lotId,
        bool backward,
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
                  UNION ALL
                  SELECT g.input_lot_id, w.depth + 1, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, w.path || g.input_lot_id
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.output_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND w.depth < 20
                    AND NOT (g.input_lot_id = ANY(w.path))
              )
              SELECT DISTINCT ON (w.lot_id)
                     w.lot_id, COALESCE(l.code, ''), COALESCE(l.item_id, '00000000-0000-0000-0000-000000000000'::uuid),
                     COALESCE(i.code, ''), COALESCE(i.name, ''), w.depth, w.quantity, w.uom,
                     w.source_module, w.source_type, w.source_id, w.production_order_id, w.created_at
              FROM walk w
              LEFT JOIN inventory.lots l ON l.id = w.lot_id AND l.tenant_id = @tenantId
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
                  UNION ALL
                  SELECT g.output_lot_id, w.depth + 1, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, w.path || g.output_lot_id
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.input_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND w.depth < 20
                    AND NOT (g.output_lot_id = ANY(w.path))
              )
              SELECT DISTINCT ON (w.lot_id)
                     w.lot_id, COALESCE(l.code, ''), COALESCE(l.item_id, '00000000-0000-0000-0000-000000000000'::uuid),
                     COALESCE(i.code, ''), COALESCE(i.name, ''), w.depth, w.quantity, w.uom,
                     w.source_module, w.source_type, w.source_id, w.production_order_id, w.created_at
              FROM walk w
              LEFT JOIN inventory.lots l ON l.id = w.lot_id AND l.tenant_id = @tenantId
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
        decimal AverageCost,
        decimal Value);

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
        DateTimeOffset PostedAt);

    private sealed record AgingRawEntry(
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
        decimal Quantity,
        decimal AverageCost,
        DateTimeOffset? LastReceiptAt);

    private sealed record AgingEntry(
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
        decimal Quantity,
        decimal Value,
        DateOnly? LastReceiptDate,
        int DaysSinceReceipt,
        string Bucket);

    private sealed record LotEntry(
        Guid LotId,
        string Code,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        DateTimeOffset CreatedAt,
        DateTimeOffset? ExpiresAt);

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
