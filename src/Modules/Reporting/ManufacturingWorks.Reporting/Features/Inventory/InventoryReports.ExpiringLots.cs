using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> ExpiringLots(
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
        int? withinDays,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var reportDate = ReportScope.AsOfOrFallback(asOf);
        var days = withinDays ?? 30;

        ExpiringLotReport Build(IReadOnlyList<ExpiringLotRow> rows) =>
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

        if (days is < 0 or > 3650)
        {
            throw ReportScope.InvalidFilter("withinDays", "withinDays must be between 0 and 3650.");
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
        var (_, windowEndExclusive) = ReportTime.UtcRange(reportDate, reportDate.AddDays(days), entity.TimeZone);
        var entries = await ExpiringLotEntriesAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            asOfExclusive,
            windowEndExclusive,
            warehouseId,
            itemId,
            normalizedOwnership,
            ownerPartyId,
            cancellationToken);
        var currency = entity.BaseCurrency;
        var rows = entries
            .Select(entry =>
            {
                var expiryDate = ReportTime.LocalDate(entry.ExpiresAt, entity.TimeZone);
                var daysToExpiry = expiryDate.DayNumber - reportDate.DayNumber;

                return new ExpiringLotRow(
                    entity.LegalEntityId,
                    entry.LotId,
                    entry.LotCode,
                    entry.ExpiresAt,
                    expiryDate,
                    daysToExpiry,
                    daysToExpiry < 0,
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
                    entry.SerialId,
                    entry.SerialCode,
                    entry.StockStatus,
                    entry.Ownership,
                    entry.OwnerPartyId,
                    ReportFormat.Quantity(entry.Quantity, entry.Uom),
                    ReportFormat.Money(entry.Value, currency));
            })
            .ToList();

        return Results.Ok(Build(rows));
    }

    private static async Task<List<ExpiringLotEntry>> ExpiringLotEntriesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset asOfExclusive,
        DateTimeOffset windowEndExclusive,
        Guid? warehouseId,
        Guid? itemId,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH stock AS (
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id, e.stock_status,
                       SUM(e.quantity) AS quantity, SUM(e.value) AS value
                FROM inventory.stock_ledger_entries e
                JOIN inventory.lots l ON l.id = e.lot_id AND l.tenant_id = e.tenant_id
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @asOfExclusive
                  AND e.stock_status IN ('available', 'quality_hold', 'blocked')
                  AND l.expires_at IS NOT NULL
                  AND l.expires_at < @windowEndExclusive
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@asOfExclusive", asOfExclusive),
            new("@windowEndExclusive", windowEndExclusive),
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
                HAVING SUM(e.quantity) > 0
            )
            SELECT s.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), COALESCE(i.base_uom_code, ''),
                   s.warehouse_id, COALESCE(w.code, ''), COALESCE(w.name, ''),
                   s.storage_location_id, COALESCE(sl.code, ''), COALESCE(sl.name, ''),
                   s.serial_id, sn.code, s.stock_status, s.quantity, s.value,
                   s.lot_id, l.code, l.expires_at, s.ownership, s.owner_party_id
            FROM stock s
            JOIN inventory.lots l ON l.id = s.lot_id AND l.tenant_id = @tenantId
            LEFT JOIN masterdata.items i ON i.id = s.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = s.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl
                ON sl.id = s.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.serial_numbers sn ON sn.id = s.serial_id AND sn.tenant_id = @tenantId
            ORDER BY l.expires_at, i.code, s.item_id, s.warehouse_id, s.storage_location_id, l.code,
                     s.lot_id, s.serial_id, s.ownership, s.owner_party_id, s.stock_status
            """);

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new ExpiringLotEntry(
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
                reader.Text(12),
                reader.Number(13),
                reader.Number(14),
                reader.Identifier(15),
                reader.Text(16),
                reader.Timestamp(17),
                reader.Text(18),
                reader.OptionalIdentifier(19)),
            cancellationToken);
    }

    private sealed record ExpiringLotEntry(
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
        Guid? SerialId,
        string? SerialCode,
        string StockStatus,
        decimal Quantity,
        decimal Value,
        Guid LotId,
        string LotCode,
        DateTimeOffset ExpiresAt,
        string Ownership,
        Guid? OwnerPartyId);
}
