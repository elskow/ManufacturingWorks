using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static class ManufacturingReports
{
    internal static async Task<IResult> ProductionOutput(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entities = await ReportScope.Entities(legalEntities, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.Period(from, to);
        var tenantId = session.RequiredTenantId;
        var entries = new List<OutputEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
            entries.AddRange(await OutputAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken));
        }

        var rows = entries
            .OrderBy(entry => entry.OrderNumber, StringComparer.Ordinal)
            .Select(entry =>
            {
                var yieldPercentage = entry.Yield is { } yield
                    ? yield * 100m
                    : entry.PlannedQuantity > 0m
                        ? entry.OutputQuantity / entry.PlannedQuantity * 100m
                        : (decimal?)null;

                return new ProductionOutputRow(
                    entry.LegalEntityId,
                    entry.ProductionOrderId,
                    entry.OrderNumber,
                    entry.ItemId,
                    entry.ItemCode,
                    entry.ItemName,
                    entry.Status,
                    ReportFormat.Quantity(entry.PlannedQuantity, entry.Uom),
                    ReportFormat.Quantity(entry.OutputQuantity, entry.Uom),
                    ReportFormat.Quantity(entry.ScrapQuantity, entry.Uom),
                    yieldPercentage is { } value ? ReportFormat.RoundPercent(value) : null,
                    entry.PlannedStart,
                    entry.PlannedFinish,
                    entry.CompletedAt);
            })
            .ToList();

        return Results.Ok(new ProductionOutputReport(
            ReportScope.Envelope(tenantId, entities, "Manufacturing", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    internal static async Task<IResult> ProductionVariance(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entities = await ReportScope.Entities(legalEntities, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.Period(from, to);
        var tenantId = session.RequiredTenantId;
        var orders = new List<VarianceOrderEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
            orders.AddRange(await VarianceOrdersAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken));
        }

        var materials = await VarianceMaterialsAsync(
            database,
            tenantId,
            orders.Select(order => order.ProductionOrderId).ToList(),
            cancellationToken);
        var rows = orders
            .OrderBy(order => order.OrderNumber, StringComparer.Ordinal)
            .Select(order =>
            {
                var orderMaterials = materials
                    .Where(material => material.ProductionOrderId == order.ProductionOrderId)
                    .OrderBy(material => material.ItemCode, StringComparer.Ordinal)
                    .ThenBy(material => material.Uom, StringComparer.Ordinal)
                    .ToList();
                var materialUoms = orderMaterials
                    .Select(material => material.Uom)
                    .Where(uom => !string.IsNullOrWhiteSpace(uom))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                var materialUom = orderMaterials.Count == 0
                    ? order.Uom
                    : materialUoms.Count == 1
                        ? materialUoms[0]
                        : "mixed";
                var plannedMaterial = orderMaterials.Sum(material => material.PlannedQuantity);
                var consumedMaterial = orderMaterials.Sum(material => material.ConsumedQuantity);
                var outputVariance = Amounts.RoundQuantity(order.OutputQuantity - order.PlannedQuantity);
                var materialVariance = Amounts.RoundQuantity(consumedMaterial - plannedMaterial);

                return new ProductionVarianceRow(
                    order.LegalEntityId,
                    order.ProductionOrderId,
                    order.OrderNumber,
                    order.ItemId,
                    order.ItemCode,
                    order.ItemName,
                    order.Status,
                    materialUom,
                    ReportFormat.Quantity(plannedMaterial, materialUom),
                    ReportFormat.Quantity(consumedMaterial, materialUom),
                    ReportFormat.Quantity(materialVariance, materialUom),
                    ReportFormat.Quantity(order.PlannedQuantity, order.Uom),
                    ReportFormat.Quantity(order.OutputQuantity, order.Uom),
                    ReportFormat.Quantity(outputVariance, order.Uom),
                    ReportFormat.Quantity(order.ScrapQuantity, order.Uom),
                    orderMaterials
                        .Select(material => new ProductionVarianceMaterialRow(
                            material.ItemId,
                            material.ItemCode,
                            material.ItemName,
                            material.Uom,
                            ReportFormat.Quantity(material.PlannedQuantity, material.Uom),
                            ReportFormat.Quantity(material.ConsumedQuantity, material.Uom),
                            ReportFormat.Quantity(
                                Amounts.RoundQuantity(material.ConsumedQuantity - material.PlannedQuantity),
                                material.Uom)))
                        .ToList());
            })
            .ToList();

        return Results.Ok(new ProductionVarianceReport(
            ReportScope.Envelope(tenantId, entities, "Manufacturing", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    private static async Task<List<OutputEntry>> OutputAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT po.legal_entity_id, po.id, po.order_number, po.output_item_id,
                   COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(po.uom, ''), i.base_uom_code, ''), po.status,
                   po.planned_quantity, po.output_quantity, po.scrap_quantity, po.yield,
                   po.planned_start, po.planned_finish, po.completed_at
            FROM manufacturing.production_orders po
            LEFT JOIN masterdata.items i
                ON i.id = po.output_item_id AND i.tenant_id = po.tenant_id
            WHERE po.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND (
                  (po.created_at >= @fromInstant AND po.created_at < @toInstant)
                  OR EXISTS (
                      SELECT 1
                      FROM manufacturing.production_reports pr
                      WHERE pr.tenant_id = po.tenant_id
                        AND pr.production_order_id = po.id
                        AND pr.reported_at >= @fromInstant
                        AND pr.reported_at < @toInstant
                  )
              )
            ORDER BY po.order_number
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
            reader => new OutputEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Text(5),
                reader.Text(6),
                reader.Text(7),
                reader.Number(8),
                reader.Number(9),
                reader.Number(10),
                reader.OptionalNumber(11),
                reader.Date(12),
                reader.Date(13),
                reader.OptionalTimestamp(14)),
            cancellationToken);
    }

    private static async Task<List<VarianceOrderEntry>> VarianceOrdersAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT po.legal_entity_id, po.id, po.order_number, po.output_item_id,
                   COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(po.uom, ''), i.base_uom_code, ''), po.status,
                   po.planned_quantity, po.output_quantity, po.scrap_quantity
            FROM manufacturing.production_orders po
            LEFT JOIN masterdata.items i
                ON i.id = po.output_item_id AND i.tenant_id = po.tenant_id
            WHERE po.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND (
                  (po.created_at >= @fromInstant AND po.created_at < @toInstant)
                  OR EXISTS (
                      SELECT 1
                      FROM manufacturing.production_reports pr
                      WHERE pr.tenant_id = po.tenant_id
                        AND pr.production_order_id = po.id
                        AND pr.reported_at >= @fromInstant
                        AND pr.reported_at < @toInstant
                  )
              )
            ORDER BY po.order_number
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
            reader => new VarianceOrderEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Text(5),
                reader.Text(6),
                reader.Text(7),
                reader.Number(8),
                reader.Number(9),
                reader.Number(10)),
            cancellationToken);
    }

    private static async Task<List<VarianceMaterialEntry>> VarianceMaterialsAsync(
        ReportingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken cancellationToken)
    {
        if (orderIds.Count == 0)
        {
            return [];
        }

        const string sql =
            """
            SELECT m.production_order_id, m.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   m.uom, SUM(m.required_quantity), SUM(m.consumed_quantity)
            FROM manufacturing.production_order_materials m
            LEFT JOIN masterdata.items i ON i.id = m.item_id AND i.tenant_id = m.tenant_id
            WHERE m.tenant_id = @tenantId
              AND m.production_order_id = ANY(@orderIds)
            GROUP BY m.production_order_id, m.item_id, i.code, i.name, m.uom
            ORDER BY m.production_order_id, i.code, m.uom
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@orderIds", orderIds.ToArray()),
            ],
            reader => new VarianceMaterialEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Text(3),
                reader.Text(4),
                reader.Number(5),
                reader.Number(6)),
            cancellationToken);
    }

    private sealed record OutputEntry(
        Guid LegalEntityId,
        Guid ProductionOrderId,
        string OrderNumber,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        string Status,
        decimal PlannedQuantity,
        decimal OutputQuantity,
        decimal ScrapQuantity,
        decimal? Yield,
        DateOnly PlannedStart,
        DateOnly PlannedFinish,
        DateTimeOffset? CompletedAt);

    private sealed record VarianceOrderEntry(
        Guid LegalEntityId,
        Guid ProductionOrderId,
        string OrderNumber,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        string Status,
        decimal PlannedQuantity,
        decimal OutputQuantity,
        decimal ScrapQuantity);

    private sealed record VarianceMaterialEntry(
        Guid ProductionOrderId,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        decimal PlannedQuantity,
        decimal ConsumedQuantity);
}
