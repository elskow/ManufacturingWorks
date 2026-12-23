using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> CountVariance(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        Guid? itemId,
        Guid? warehouseId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        CountVarianceReport Build(IReadOnlyList<CountVarianceRow> rows) =>
            new(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
                    "Inventory",
                    toDate,
                    rows.Count),
                fromDate,
                toDate,
                rows);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([]), [scope.RequestedEntityId]);
        }

        var entity = scope.Entity;
        (fromDate, toDate) = ReportScope.Period(from, to);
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
        var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
        var entries = await CountVarianceEntriesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            fromInstant,
            toInstant,
            warehouseId,
            itemId,
            cancellationToken);
        var rows = entries
            .Select(entry => new CountVarianceRow(
                entity.LegalEntityId,
                entry.CycleCountId,
                entry.CountNumber,
                entry.WarehouseId,
                entry.WarehouseCode,
                entry.WarehouseName,
                entry.StorageLocationId,
                entry.StorageLocationCode,
                entry.StorageLocationName,
                entry.CountedAt,
                entry.PostedAt,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
                entry.Uom,
                entry.LotId,
                entry.LotCode,
                entry.SerialId,
                entry.SerialCode,
                entry.StockStatus,
                entry.Ownership,
                entry.OwnerPartyId,
                ReportFormat.Quantity(entry.ProjectedQuantity, entry.Uom),
                ReportFormat.Quantity(entry.CountedQuantity, entry.Uom),
                ReportFormat.Quantity(entry.DifferenceQuantity, entry.Uom),
                entry.AdjustmentId))
            .ToList();

        return Results.Ok(Build(rows));
    }

    private static async Task<List<CountVarianceEntry>> CountVarianceEntriesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        Guid? warehouseId,
        Guid? itemId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT cc.id, cc.number, cc.warehouse_id, COALESCE(w.code, ''), COALESCE(w.name, ''),
                   cc.storage_location_id, COALESCE(sl.code, ''), COALESCE(sl.name, ''),
                   cc.counted_at, cc.posted_at,
                   cl.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(cl.uom, ''), i.base_uom_code, ''),
                   cl.lot_id, l.code, cl.serial_id, sn.code,
                   cl.stock_status, cl.projected_quantity, cl.counted_quantity,
                   cl.difference_quantity, cl.adjustment_id, cl.ownership, cl.owner_party_id
            FROM inventory.cycle_counts cc
            JOIN inventory.cycle_count_lines cl
                ON cl.cycle_count_id = cc.id AND cl.tenant_id = cc.tenant_id
            JOIN inventory.stock_adjustments sa
                ON sa.id = cl.adjustment_id
                AND sa.tenant_id = cl.tenant_id
                AND sa.legal_entity_id = cc.legal_entity_id
                AND sa.status = 'posted'
            LEFT JOIN masterdata.items i ON i.id = cl.item_id AND i.tenant_id = cc.tenant_id
            LEFT JOIN platform.warehouses w ON w.id = cc.warehouse_id AND w.tenant_id = cc.tenant_id
            LEFT JOIN platform.storage_locations sl
                ON sl.id = cc.storage_location_id AND sl.tenant_id = cc.tenant_id
            LEFT JOIN inventory.lots l ON l.id = cl.lot_id AND l.tenant_id = cc.tenant_id
            LEFT JOIN inventory.serial_numbers sn ON sn.id = cl.serial_id AND sn.tenant_id = cc.tenant_id
            WHERE cc.tenant_id = @tenantId
              AND cc.legal_entity_id = @legalEntityId
              AND cc.status = 'posted'
              AND cc.counted_at >= @fromInstant
              AND cc.counted_at < @toInstant
              AND cl.difference_quantity <> 0
              AND NOT EXISTS (
                  SELECT 1
                  FROM inventory.stock_adjustment_lines rev
                  JOIN inventory.stock_adjustments rev_a
                    ON rev_a.id = rev.adjustment_id AND rev_a.tenant_id = rev.tenant_id
                  JOIN inventory.stock_ledger_entries orig
                    ON orig.id = rev.reversal_of_entry_id AND orig.tenant_id = rev.tenant_id
                  WHERE rev.tenant_id = cl.tenant_id
                    AND rev_a.status = 'posted'
                    AND orig.posting_id = cl.adjustment_id
                    AND orig.item_id = cl.item_id
                    AND orig.warehouse_id = cc.warehouse_id
                    AND orig.storage_location_id = cc.storage_location_id
                    AND orig.stock_status = cl.stock_status
                    AND orig.lot_id IS NOT DISTINCT FROM cl.lot_id
                    AND orig.serial_id IS NOT DISTINCT FROM cl.serial_id
                    AND orig.ownership = cl.ownership
                    AND orig.owner_party_id IS NOT DISTINCT FROM cl.owner_party_id)
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };

        if (warehouseId is { } warehouse)
        {
            sql.AppendLine("              AND cc.warehouse_id = @warehouseId");
            parameters.Add(new ReportParameter("@warehouseId", warehouse));
        }

        if (itemId is { } item)
        {
            sql.AppendLine("              AND cl.item_id = @itemId");
            parameters.Add(new ReportParameter("@itemId", item));
        }

        sql.AppendLine("            ORDER BY cc.counted_at, cc.number, i.code, cl.id");

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new CountVarianceEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Identifier(5),
                reader.Text(6),
                reader.Text(7),
                reader.Timestamp(8),
                reader.OptionalTimestamp(9),
                reader.Identifier(10),
                reader.Text(11),
                reader.Text(12),
                reader.Text(13),
                reader.OptionalIdentifier(14),
                reader.OptionalText(15),
                reader.OptionalIdentifier(16),
                reader.OptionalText(17),
                reader.Text(18),
                reader.Number(19),
                reader.Number(20),
                reader.Number(21),
                reader.OptionalIdentifier(22),
                reader.Text(23),
                reader.OptionalIdentifier(24)),
            cancellationToken);
    }

    private sealed record CountVarianceEntry(
        Guid CycleCountId,
        string CountNumber,
        Guid WarehouseId,
        string WarehouseCode,
        string WarehouseName,
        Guid StorageLocationId,
        string StorageLocationCode,
        string StorageLocationName,
        DateTimeOffset CountedAt,
        DateTimeOffset? PostedAt,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        Guid? LotId,
        string? LotCode,
        Guid? SerialId,
        string? SerialCode,
        string StockStatus,
        decimal ProjectedQuantity,
        decimal CountedQuantity,
        decimal DifferenceQuantity,
        Guid? AdjustmentId,
        string Ownership,
        Guid? OwnerPartyId);
}
