using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    private static readonly string[] BucketOrder = ["0_30", "31_60", "61_90", "91_180", "over_180"];

    internal static async Task<IResult> StockAging(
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

        StockAgingReport Build(
            IReadOnlyList<StockAgingRow> rows,
            IReadOnlyList<StockAgingBucket> buckets,
            decimal valuationTotal,
            decimal controlBalance)
        {
            var difference = Amounts.RoundMoney(valuationTotal - controlBalance);
            var reconciled = difference == 0m;

            return new StockAgingReport(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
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
                    "Accounting"));
        }

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([], [], 0m, 0m), [scope.RequestedEntityId]);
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
        var entries = await AgingAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            reportDate,
            asOfExclusive,
            entity.TimeZone,
            warehouseId,
            itemId,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);
        var rows = entries
            .Select(entry => new StockAgingRow(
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
                    ReportFormat.Quantity(
                        bucketEntries.Sum(entry => entry.Quantity),
                        AggregateUom(bucketEntries.Select(entry => entry.Uom))),
                    ReportFormat.Money(bucketEntries.Sum(entry => entry.Value), currency));
            })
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
            return ReportFailures.SourceUnavailable(Build([], [], 0m, 0m));
        }

        var controlBalance = Amounts.RoundMoney(read.Value.Rows
            .Where(row => string.Equals(row.ControlKind, "inventory", StringComparison.OrdinalIgnoreCase))
            .Sum(row => row.Balance));

        return Results.Ok(Build(rows, buckets, valuationTotal, controlBalance));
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

    private static string BucketFor(int days) => days switch
    {
        <= 30 => "0_30",
        <= 60 => "31_60",
        <= 90 => "61_90",
        <= 180 => "91_180",
        _ => "over_180"
    };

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
}
