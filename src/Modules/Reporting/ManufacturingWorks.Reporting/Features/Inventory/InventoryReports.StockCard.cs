using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> StockCard(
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

        StockCardReport Build(IReadOnlyList<StockCardRow> rows) =>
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
            lotId,
            serialId,
            null,
            null,
            cancellationToken);
        var normalizedStatus = NormalizeStockStatusFilter(stockStatus);
        var normalizedOwnership = ReportScope.Ownership(ownership);
        var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
        var entries = await StockCardRowsAsync(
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
        var documentEntries = await StockCardDocumentsAsync(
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
        var documentsByKey = documentEntries
            .GroupBy(entry => entry.Key)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ReportDocumentRef>)group
                    .Select(entry => entry.Document)
                    .OrderBy(document => document.DocumentNumber ?? "", StringComparer.Ordinal)
                    .ThenBy(document => document.Module, StringComparer.Ordinal)
                    .ThenBy(document => document.DocumentType, StringComparer.Ordinal)
                    .ThenBy(document => document.DocumentId)
                    .ToList());
        var currency = entity.BaseCurrency;

        var rows = entries
            .Select(entry =>
            {
                IReadOnlyList<ReportDocumentRef> documents = documentsByKey.TryGetValue(entry.Key, out var foundDocuments)
                    ? foundDocuments
                    : Array.Empty<ReportDocumentRef>();

                return new StockCardRow(
                    entity.LegalEntityId,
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
                    entry.SerialCode,
                    entry.StockStatus,
                    entry.Key.Ownership,
                    entry.Key.OwnerPartyId,
                    ReportFormat.Quantity(entry.OpeningQuantity, entry.Uom),
                    ReportFormat.Money(entry.OpeningValue, currency),
                    ReportFormat.Quantity(entry.InQuantity, entry.Uom),
                    ReportFormat.Money(entry.InValue, currency),
                    ReportFormat.Quantity(entry.OutQuantity, entry.Uom),
                    ReportFormat.Money(entry.OutValue, currency),
                    ReportFormat.Quantity(entry.ClosingQuantity, entry.Uom),
                    ReportFormat.Money(entry.ClosingValue, currency),
                    documents.Count,
                    documents);
            })
            .ToList();

        return Results.Ok(Build(rows));
    }

    private static async Task<List<StockCardEntry>> StockCardRowsAsync(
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
                SELECT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                       e.ownership, e.owner_party_id, e.stock_status, e.quantity, e.value, e.posted_at
                FROM inventory.stock_ledger_entries e
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.posted_at < @toInstant
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };
        AppendStockCardFilters(sql, parameters, itemId, warehouseId, lotId, serialId, stockStatus, ownership, ownerPartyId);
        sql.AppendLine(
            """
            ),
            keyed AS (
                SELECT item_id, warehouse_id, storage_location_id, lot_id, serial_id, ownership, owner_party_id,
                       stock_status,
                       COALESCE(SUM(quantity) FILTER (WHERE posted_at < @fromInstant), 0) AS opening_quantity,
                       COALESCE(SUM(value) FILTER (WHERE posted_at < @fromInstant), 0) AS opening_value,
                       COALESCE(SUM(quantity) FILTER (WHERE posted_at >= @fromInstant AND quantity > 0), 0) AS in_quantity,
                       COALESCE(SUM(value) FILTER (WHERE posted_at >= @fromInstant AND quantity > 0), 0) AS in_value,
                       COALESCE(SUM(-quantity) FILTER (WHERE posted_at >= @fromInstant AND quantity < 0), 0) AS out_quantity,
                       COALESCE(SUM(-value) FILTER (WHERE posted_at >= @fromInstant AND quantity < 0), 0) AS out_value,
                       COALESCE(SUM(quantity), 0) AS closing_quantity,
                       COALESCE(SUM(value), 0) AS closing_value
                FROM scoped
                GROUP BY item_id, warehouse_id, storage_location_id, lot_id, serial_id, ownership,
                         owner_party_id, stock_status
                HAVING COALESCE(SUM(quantity) FILTER (WHERE posted_at < @fromInstant), 0) <> 0
                    OR COUNT(*) FILTER (WHERE posted_at >= @fromInstant) > 0
            )
            SELECT k.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), COALESCE(i.base_uom_code, ''),
                   k.warehouse_id, COALESCE(w.code, ''), COALESCE(w.name, ''),
                   k.storage_location_id, COALESCE(sl.code, ''), COALESCE(sl.name, ''),
                   k.lot_id, l.code, k.serial_id, sn.code, k.stock_status,
                   k.opening_quantity, k.opening_value, k.in_quantity, k.in_value,
                   k.out_quantity, k.out_value, k.closing_quantity, k.closing_value,
                   k.ownership, k.owner_party_id
            FROM keyed k
            LEFT JOIN masterdata.items i ON i.id = k.item_id AND i.tenant_id = @tenantId
            LEFT JOIN platform.warehouses w ON w.id = k.warehouse_id AND w.tenant_id = @tenantId
            LEFT JOIN platform.storage_locations sl
                ON sl.id = k.storage_location_id AND sl.tenant_id = @tenantId
            LEFT JOIN inventory.lots l ON l.id = k.lot_id AND l.tenant_id = @tenantId
            LEFT JOIN inventory.serial_numbers sn ON sn.id = k.serial_id AND sn.tenant_id = @tenantId
            ORDER BY i.code, k.item_id, k.warehouse_id, k.storage_location_id, k.lot_id, k.serial_id,
                     k.stock_status
            """);

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader =>
            {
                var key = new StockCardKey(
                    reader.Identifier(0),
                    reader.Identifier(4),
                    reader.Identifier(7),
                    reader.OptionalIdentifier(10),
                    reader.OptionalIdentifier(12),
                    reader.Text(14),
                    reader.Text(23),
                    reader.OptionalIdentifier(24));

                return new StockCardEntry(
                    key,
                    reader.Text(1),
                    reader.Text(2),
                    reader.Text(3),
                    reader.Text(5),
                    reader.Text(6),
                    reader.Text(8),
                    reader.Text(9),
                    reader.OptionalText(11),
                    reader.OptionalText(13),
                    reader.Number(15),
                    reader.Number(16),
                    reader.Number(17),
                    reader.Number(18),
                    reader.Number(19),
                    reader.Number(20),
                    reader.Number(21),
                    reader.Number(22));
            },
            cancellationToken);
    }

    private static async Task<List<StockCardDocumentEntry>> StockCardDocumentsAsync(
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
            SELECT DISTINCT e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                   e.ownership, e.owner_party_id, e.stock_status, e.source_module, e.source_type,
                   e.source_id, e.document_number
            FROM inventory.stock_ledger_entries e
            WHERE e.tenant_id = @tenantId
              AND e.legal_entity_id = @legalEntityId
              AND e.posted_at >= @fromInstant
              AND e.posted_at < @toInstant
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };
        AppendStockCardFilters(sql, parameters, itemId, warehouseId, lotId, serialId, stockStatus, ownership, ownerPartyId);
        sql.AppendLine();
        sql.AppendLine(
            """
            ORDER BY e.item_id, e.warehouse_id, e.storage_location_id, e.lot_id, e.serial_id,
                     e.ownership, e.owner_party_id,
                     e.stock_status, e.source_module, e.source_type, e.source_id, e.document_number
            """);

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new StockCardDocumentEntry(
                new StockCardKey(
                    reader.Identifier(0),
                    reader.Identifier(1),
                    reader.Identifier(2),
                    reader.OptionalIdentifier(3),
                    reader.OptionalIdentifier(4),
                    reader.Text(7),
                    reader.Text(5),
                    reader.OptionalIdentifier(6)),
                new ReportDocumentRef(
                    reader.Text(8),
                    reader.Text(9),
                    reader.Identifier(10),
                    reader.OptionalText(11))),
            cancellationToken);
    }

    private static void AppendStockCardFilters(
        StringBuilder sql,
        List<ReportParameter> parameters,
        Guid? itemId,
        Guid? warehouseId,
        Guid? lotId,
        Guid? serialId,
        string? stockStatus,
        string? ownership,
        Guid? ownerPartyId)
    {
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
    }

    private readonly record struct StockCardKey(
        Guid ItemId,
        Guid WarehouseId,
        Guid StorageLocationId,
        Guid? LotId,
        Guid? SerialId,
        string StockStatus,
        string Ownership,
        Guid? OwnerPartyId);

    private sealed record StockCardEntry(
        StockCardKey Key,
        string ItemCode,
        string ItemName,
        string Uom,
        string WarehouseCode,
        string WarehouseName,
        string StorageLocationCode,
        string StorageLocationName,
        string? LotCode,
        string? SerialCode,
        decimal OpeningQuantity,
        decimal OpeningValue,
        decimal InQuantity,
        decimal InValue,
        decimal OutQuantity,
        decimal OutValue,
        decimal ClosingQuantity,
        decimal ClosingValue)
    {
        public Guid ItemId => Key.ItemId;
        public Guid WarehouseId => Key.WarehouseId;
        public Guid StorageLocationId => Key.StorageLocationId;
        public Guid? LotId => Key.LotId;
        public Guid? SerialId => Key.SerialId;
        public string StockStatus => Key.StockStatus;
    }

    private sealed record StockCardDocumentEntry(StockCardKey Key, ReportDocumentRef Document);
}
