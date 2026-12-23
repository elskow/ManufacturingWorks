using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class QualityReports
{
    internal static async Task<IResult> SupplierQuality(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new SupplierQualityReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Quality",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    []),
                scope.RequestedEntityIds);
        }

        (fromDate, toDate) = ReportScope.Period(from, to);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        await ReportScope.ValidateFiltersAsync(
            database,
            tenantId,
            entities.Select(entity => entity.LegalEntityId).ToList(),
            null,
            null,
            null,
            null,
            supplierId,
            null,
            cancellationToken);
        var aggregates = new Dictionary<(Guid SupplierId, Guid ItemId, string UomKey), SupplierQualityAggregate>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await SupplierNonconformancesAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         supplierId,
                         cancellationToken))
            {
                var key = (row.SupplierId, row.ItemId, row.Uom.ToUpperInvariant());

                if (aggregates.TryGetValue(key, out var existing))
                {
                    aggregates[key] = existing with
                    {
                        NonconformanceCount = existing.NonconformanceCount + row.NonconformanceCount,
                        OpenNonconformanceCount = existing.OpenNonconformanceCount + row.OpenNonconformanceCount,
                        CriticalCount = existing.CriticalCount + row.CriticalCount,
                        MajorCount = existing.MajorCount + row.MajorCount,
                        MinorCount = existing.MinorCount + row.MinorCount,
                        AffectedQuantity = Amounts.RoundQuantity(existing.AffectedQuantity + row.AffectedQuantity),
                        RemainingQuantity = Amounts.RoundQuantity(existing.RemainingQuantity + row.RemainingQuantity),
                    };
                }
                else
                {
                    aggregates[key] = new SupplierQualityAggregate(
                        row.SupplierId,
                        row.SupplierCode,
                        row.SupplierName,
                        row.ItemId,
                        row.ItemCode,
                        row.ItemName,
                        row.Uom,
                        row.NonconformanceCount,
                        row.OpenNonconformanceCount,
                        row.CriticalCount,
                        row.MajorCount,
                        row.MinorCount,
                        row.AffectedQuantity,
                        row.RemainingQuantity);
                }
            }
        }

        var rows = aggregates.Values
            .OrderBy(row => row.SupplierCode, StringComparer.Ordinal)
            .ThenBy(row => row.ItemCode, StringComparer.Ordinal)
            .ThenBy(row => row.Uom, StringComparer.Ordinal)
            .Select(row => new SupplierQualityRow(
                row.SupplierId,
                row.SupplierCode,
                row.SupplierName,
                row.ItemId,
                row.ItemCode,
                row.ItemName,
                row.Uom,
                row.NonconformanceCount,
                row.OpenNonconformanceCount,
                row.CriticalCount,
                row.MajorCount,
                row.MinorCount,
                ReportFormat.Quantity(row.AffectedQuantity, row.Uom),
                ReportFormat.Quantity(row.RemainingQuantity, row.Uom)))
            .ToList();

        return Results.Ok(new SupplierQualityReport(
            ReportScope.Envelope(tenantId, entities, "Quality", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    private static async Task<List<SupplierQualityEntry>> SupplierNonconformancesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql =
            """
            WITH prepared AS (
                SELECT po.supplier_id, COALESCE(bp.code, '') AS supplier_code,
                       COALESCE(bp.name, '') AS supplier_name,
                       nc.item_id, COALESCE(i.code, '') AS item_code, COALESCE(i.name, '') AS item_name,
                       COALESCE(NULLIF(BTRIM(nc.uom), ''), BTRIM(COALESCE(i.base_uom_code, ''))) AS uom,
                       nc.severity, nc.quantity_affected, nc.remaining_quantity, nc.closed_at
                FROM quality.nonconformances nc
                LEFT JOIN quality.inspections ins
                    ON ins.id = nc.inspection_id AND ins.tenant_id = nc.tenant_id
                LEFT JOIN procurement.goods_receipts gr
                    ON gr.id = ins.source_document_id
                    AND gr.tenant_id = ins.tenant_id
                    AND gr.legal_entity_id = nc.legal_entity_id
                LEFT JOIN procurement.purchase_orders po
                    ON po.id = gr.purchase_order_id
                    AND po.tenant_id = gr.tenant_id
                    AND po.legal_entity_id = gr.legal_entity_id
                LEFT JOIN masterdata.business_partners bp
                    ON bp.id = po.supplier_id AND bp.tenant_id = po.tenant_id
                LEFT JOIN masterdata.items i
                    ON i.id = nc.item_id AND i.tenant_id = nc.tenant_id
                WHERE nc.tenant_id = @tenantId
                  AND nc.legal_entity_id = @legalEntityId
                  AND nc.voided_at IS NULL
                  AND nc.detected_at >= @fromInstant
                  AND nc.detected_at < @toInstant
                  AND po.supplier_id IS NOT NULL
            """;
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };

        if (supplierId is { } supplier)
        {
            sql += Environment.NewLine + "  AND po.supplier_id = @supplierId";
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql += Environment.NewLine +
            """
            )
            SELECT supplier_id, supplier_code, supplier_name, item_id, item_code, item_name, uom,
                   COUNT(*)::int,
                   COUNT(*) FILTER (WHERE closed_at IS NULL OR closed_at >= @toInstant)::int,
                   COUNT(*) FILTER (WHERE LOWER(severity) = 'critical')::int,
                   COUNT(*) FILTER (WHERE LOWER(severity) = 'major')::int,
                   COUNT(*) FILTER (WHERE LOWER(severity) = 'minor')::int,
                   ROUND(COALESCE(SUM(quantity_affected), 0), 6),
                   ROUND(COALESCE(SUM(remaining_quantity), 0), 6)
            FROM prepared
            GROUP BY supplier_id, supplier_code, supplier_name, item_id, item_code, item_name, uom
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            parameters,
            reader => new SupplierQualityEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Text(5),
                reader.Text(6),
                reader.Integer(7),
                reader.Integer(8),
                reader.Integer(9),
                reader.Integer(10),
                reader.Integer(11),
                reader.Number(12),
                reader.Number(13)),
            cancellationToken);
    }

    private sealed record SupplierQualityEntry(
        Guid SupplierId,
        string SupplierCode,
        string SupplierName,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        int NonconformanceCount,
        int OpenNonconformanceCount,
        int CriticalCount,
        int MajorCount,
        int MinorCount,
        decimal AffectedQuantity,
        decimal RemainingQuantity);

    private sealed record SupplierQualityAggregate(
        Guid SupplierId,
        string SupplierCode,
        string SupplierName,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        int NonconformanceCount,
        int OpenNonconformanceCount,
        int CriticalCount,
        int MajorCount,
        int MinorCount,
        decimal AffectedQuantity,
        decimal RemainingQuantity);
}
