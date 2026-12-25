using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> InventoryMovements(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        Guid? itemId,
        Guid? warehouseId,
        Guid? lotId,
        Guid? serialId,
        string? stockStatus,
        string? ownership,
        Guid? ownerPartyId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(
                new InventoryMovementReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        entities,
                        "Inventory",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    []),
                [scope.RequestedEntityId]);
        }

        var entity = scope.Entity;
        (fromDate, toDate) = ReportScope.Period(from, to);
        await ReportScope.ValidateFiltersAsync(
            database,
            session.RequiredTenantId,
            [entity.LegalEntityId],
            warehouseId,
            itemId,
            lotId,
            serialId,
            null,
            null,
            cancellationToken);
        var normalizedStatus = NormalizeStockStatusFilter(stockStatus);
        var normalizedOwnership = ReportScope.Ownership(ownership);
        var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
        var entries = await MovementsAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            fromInstant,
            toInstant,
            itemId,
            warehouseId,
            lotId,
            serialId,
            normalizedStatus,
            normalizedOwnership,
            ownerPartyId,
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
                entry.Ownership,
                entry.OwnerPartyId,
                entry.MovementType,
                entry.Quantity >= 0m ? "in" : "out",
                entry.SourceModule,
                entry.SourceType,
                entry.SourceId,
                entry.DocumentNumber,
                new ReportDocumentRef(
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    entry.DocumentNumber),
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                ReportFormat.Money(entry.Value, entry.Currency),
                ReportFormat.Quantity(entry.RunningQuantity, entry.Uom),
                entry.PostedAt,
                entry.PostedAt))
            .ToList();

        return Results.Ok(new InventoryMovementReport(
            ReportScope.Envelope(
                session.RequiredTenantId,
                entities,
                "Inventory",
                toDate,
                rows.Count),
            fromDate,
            toDate,
            rows));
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
            new("@fromInstant", fromInstant)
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
}
