using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class ManufacturingReports
{
    internal static async Task<IResult> ProductionScrap(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        string? kpi,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden)
        {
            var fallbackKpi = await KpiCatalog.ResolveAsync(database, null, "scrap_rate", cancellationToken);
            return ReportFailures.ScopeForbidden(
                new ProductionScrapReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Manufacturing",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    fallbackKpi,
                    []),
                scope.RequestedEntityIds);
        }

        (fromDate, toDate) = ReportScope.Period(from, to);
        var kpiDefinition = await KpiCatalog.ResolveAsync(database, kpi, "scrap_rate", cancellationToken);

        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var entries = new List<ScrapEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
            entries.AddRange(await ScrapAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken));
        }

        var rows = entries
            .OrderBy(entry => entry.OrderNumber, StringComparer.Ordinal)
            .ThenBy(entry => entry.OperationSequence)
            .ThenBy(entry => entry.ReasonCode, StringComparer.Ordinal)
            .ThenBy(entry => entry.ItemCode, StringComparer.Ordinal)
            .Select(entry => new ProductionScrapRow(
                entry.LegalEntityId,
                entry.ProductionOrderId,
                entry.OrderNumber,
                entry.OperationSequence,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
                entry.Uom,
                entry.Kind,
                entry.ReasonCode,
                entry.RecordCount,
                ReportFormat.Quantity(entry.Quantity, entry.Uom),
                entry.PlannedQuantity > 0m
                    ? ReportFormat.RoundPercent(entry.Quantity / entry.PlannedQuantity * 100m)
                    : 0m,
                entry.LastRecordedAt))
            .ToList();

        return Results.Ok(new ProductionScrapReport(
            ReportScope.Envelope(tenantId, entities, "Manufacturing", toDate, rows.Count),
            fromDate,
            toDate,
            kpiDefinition,
            rows));
    }

    private static async Task<List<ScrapEntry>> ScrapAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT po.legal_entity_id, po.id, po.order_number, sr.operation_sequence,
                   sr.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(sr.uom, ''), i.base_uom_code, ''),
                   sr.kind, sr.reason_code, COUNT(*)::int, SUM(sr.quantity),
                   po.planned_quantity, MAX(sr.created_at)
            FROM manufacturing.scrap_records sr
            JOIN manufacturing.production_reports pr
                ON pr.id = sr.report_id AND pr.tenant_id = sr.tenant_id
            JOIN manufacturing.production_orders po
                ON po.id = sr.production_order_id AND po.tenant_id = sr.tenant_id
            LEFT JOIN masterdata.items i
                ON i.id = sr.item_id AND i.tenant_id = sr.tenant_id
            WHERE sr.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND pr.reported_at >= @fromInstant
              AND pr.reported_at < @toInstant
            GROUP BY po.legal_entity_id, po.id, po.order_number, po.planned_quantity, sr.operation_sequence,
                     sr.item_id, i.code, i.name, COALESCE(NULLIF(sr.uom, ''), i.base_uom_code, ''),
                     sr.kind, sr.reason_code
            ORDER BY po.order_number, sr.operation_sequence, sr.reason_code, i.code
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@fromInstant", fromInstant),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new ScrapEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Integer(3),
                reader.Identifier(4),
                reader.Text(5),
                reader.Text(6),
                reader.Text(7),
                reader.Text(8),
                reader.Text(9),
                reader.Integer(10),
                Amounts.RoundQuantity(reader.Number(11)),
                reader.Number(12),
                reader.Timestamp(13)),
            cancellationToken);
    }

    private sealed record ScrapEntry(
        Guid LegalEntityId,
        Guid ProductionOrderId,
        string OrderNumber,
        int OperationSequence,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        string Kind,
        string ReasonCode,
        int RecordCount,
        decimal Quantity,
        decimal PlannedQuantity,
        DateTimeOffset LastRecordedAt);
}
