using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> DeadStock(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        DateOnly? asOf,
        int? minDays,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var reportDate = ReportScope.AsOfOrFallback(asOf);
        var days = minDays ?? 90;

        DeadStockReport Build(IReadOnlyList<DeadStockRow> rows) =>
            new(
                ReportScope.Envelope(
                    session.RequiredTenantId,
                    entities,
                    "Inventory",
                    reportDate,
                    rows.Count),
                reportDate,
                days,
                rows);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(Build([]), [scope.RequestedEntityId]);
        }

        if (days is < 0 or > 36500)
        {
            throw ReportScope.InvalidFilter("minDays", "minDays must be between 0 and 36500.");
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
        var movementCutoffExclusive = ReportTime.UtcDay(reportDate.AddDays(1 - days), entity.TimeZone).Start;
        var entries = await DeadStockEntriesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            asOfExclusive,
            movementCutoffExclusive,
            warehouseId,
            itemId,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);
        var currency = entity.BaseCurrency;
        var rows = entries
            .Select(entry =>
            {
                var lastMovementDate = ReportTime.LocalDate(entry.LastMovementAt, entity.TimeZone);
                var idleDays = Math.Max(0, reportDate.DayNumber - lastMovementDate.DayNumber);

                return new DeadStockRow(
                    entity.LegalEntityId,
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
                    entry.SerialCode,
                    entry.StockStatus,
                    entry.Ownership,
                    entry.OwnerPartyId,
                    ReportFormat.Quantity(entry.Quantity, entry.Uom),
                    ReportFormat.Money(entry.Value, currency),
                    entry.LastMovementAt,
                    lastMovementDate,
                    idleDays);
            })
            .OrderByDescending(row => row.DaysSinceLastMovement)
            .ThenBy(row => row.ItemCode, StringComparer.Ordinal)
            .ThenBy(row => row.WarehouseId)
            .ThenBy(row => row.StorageLocationId)
            .ThenBy(row => row.LotId)
            .ThenBy(row => row.SerialId)
            .ThenBy(row => row.StockStatus, StringComparer.Ordinal)
            .ToList();

        return Results.Ok(Build(rows));
    }

    private static async Task<List<DeadStockEntry>> DeadStockEntriesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset asOfExclusive,
        DateTimeOffset movementCutoffExclusive,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH ledger AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id, e.stock_status,
                       SUM(e.quantity) AS quantity, SUM(e.value) AS value,
                       MAX(e.posted_at) AS last_movement_at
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
            new("@movementCutoffExclusive", movementCutoffExclusive),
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
                GROUP BY e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                         e.ownership, e.owner_party_id, e.stock_status
            )
            SELECT l.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), i.category_id,
                   COALESCE(i.base_uom_code, ''), l.warehouse_id, COALESCE(w.code, ''),
                   COALESCE(w.name, ''), l.storage_location_id, COALESCE(sl.code, ''),
                   COALESCE(sl.name, ''), l.lot_id, lc.code, l.serial_id, sn.code,
                   l.stock_status, l.quantity, l.value, l.last_movement_at,
                   l.ownership, l.owner_party_id
            FROM ledger l
            LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = l.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl
                ON sl.id = l.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.lots lc ON lc.id = l.lot_id AND lc.tenant_id = @tenantId
            LEFT JOIN inventory.serial_numbers sn ON sn.id = l.serial_id AND sn.tenant_id = @tenantId
            WHERE l.quantity > 0
              AND l.stock_status NOT IN ('in_transit', 'scrap')
              AND l.last_movement_at < @movementCutoffExclusive
            ORDER BY l.last_movement_at, i.code, l.item_id, l.warehouse_id, l.storage_location_id,
                     l.lot_id, l.serial_id, l.ownership, l.owner_party_id, l.stock_status
            """);

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new DeadStockEntry(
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
                reader.OptionalText(14),
                reader.Text(15),
                reader.Number(16),
                reader.Number(17),
                reader.Timestamp(18),
                reader.Text(19),
                reader.OptionalIdentifier(20)),
            cancellationToken);
    }

    private sealed record DeadStockEntry(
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
        string? SerialCode,
        string StockStatus,
        decimal Quantity,
        decimal Value,
        DateTimeOffset LastMovementAt,
        string Ownership,
        Guid? OwnerPartyId);
}
