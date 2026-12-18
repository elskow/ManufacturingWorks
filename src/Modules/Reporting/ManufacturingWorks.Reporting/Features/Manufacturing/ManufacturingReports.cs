using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class ManufacturingReports
{
    internal static async Task<IResult> ProductionOutput(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.Period(from, to);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new ProductionOutputReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Manufacturing",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    []),
                scope.Entities.Select(entity => entity.LegalEntityId).ToList());
        }

        var entities = scope.Entities;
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
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.Period(from, to);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new ProductionVarianceReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Manufacturing",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    "Residual WIP posts to the variance account on order close.",
                    []),
                scope.Entities.Select(entity => entity.LegalEntityId).ToList());
        }

        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var orders = new List<VarianceOrderEntry>();
        var entityCurrencies = entities.ToDictionary(entity => entity.LegalEntityId, entity => entity.BaseCurrency);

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
        var reports = await ProductionReportsAsync(
            database,
            tenantId,
            orders
                .Where(order => !string.Equals(order.Status, "closed", StringComparison.Ordinal) || order.VarianceValue is null)
                .Select(order => order.ProductionOrderId)
                .ToList(),
            cancellationToken);
        var materialsByOrder = materials
            .GroupBy(material => material.ProductionOrderId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var reportsByOrder = reports
            .GroupBy(report => report.ProductionOrderId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var rows = orders
            .OrderBy(order => order.OrderNumber, StringComparer.Ordinal)
            .Select(order =>
            {
                var orderMaterials = materialsByOrder.GetValueOrDefault(order.ProductionOrderId, [])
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
                var closed = string.Equals(order.Status, "closed", StringComparison.Ordinal) && order.VarianceValue is not null;
                var orderReports = reportsByOrder.GetValueOrDefault(order.ProductionOrderId, []);
                var materialCost = closed
                    ? order.MaterialValue
                    : Amounts.RoundMoney(orderReports
                        .Where(report => string.Equals(report.ReportType, "material_issue", StringComparison.Ordinal))
                        .Sum(report => report.MovementValue ?? 0m));
                var laborCost = 0m;
                var machineCost = 0m;
                var overheadCost = 0m;
                var outputValue = closed
                    ? Amounts.RoundMoney(order.WipValue - order.VarianceValue!.Value)
                    : 0m;

                if (closed)
                {
                    laborCost = order.LaborValue;
                    machineCost = order.MachineValue;
                    overheadCost = order.OverheadValue;
                }
                else
                {
                    foreach (var report in orderReports.Where(report =>
                                 string.Equals(report.ReportType, "production", StringComparison.Ordinal)))
                    {
                        var labor = (report.LaborMinutes ?? 0m) / 60m * (report.LaborRatePerHour ?? 0m);
                        var machine = (report.MachineMinutes ?? 0m) / 60m * (report.MachineRatePerHour ?? 0m);
                        var overhead = (report.OverheadPercentage ?? 0m) / 100m * (labor + machine);
                        laborCost += labor;
                        machineCost += machine;
                        overheadCost += overhead;
                        outputValue += report.MovementValue ?? 0m;
                    }

                    laborCost = Amounts.RoundMoney(laborCost);
                    machineCost = Amounts.RoundMoney(machineCost);
                    overheadCost = Amounts.RoundMoney(overheadCost);
                    outputValue = Amounts.RoundMoney(outputValue);
                }

                var wipValue = closed
                    ? order.WipValue
                    : Amounts.RoundMoney(materialCost + laborCost + machineCost + overheadCost);
                var varianceValue = closed
                    ? Amounts.RoundMoney(order.VarianceValue!.Value)
                    : (decimal?)null;
                var currency = string.IsNullOrWhiteSpace(order.Currency)
                    ? entityCurrencies.GetValueOrDefault(order.LegalEntityId, "")
                    : order.Currency;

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
                    ReportFormat.Money(materialCost, currency),
                    ReportFormat.Money(laborCost, currency),
                    ReportFormat.Money(machineCost, currency),
                    ReportFormat.Money(overheadCost, currency),
                    ReportFormat.Money(wipValue, currency),
                    ReportFormat.Money(outputValue, currency),
                    varianceValue is { } variance ? ReportFormat.Money(variance, currency) : null,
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
            "Residual WIP posts to the variance account on order close.",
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
                   po.planned_quantity, po.output_quantity, po.scrap_quantity,
                   po.material_value, po.labor_value, po.machine_value, po.overhead_value,
                   po.wip_value, po.variance_value, COALESCE(po.currency, '')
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
                reader.Number(10),
                reader.Number(11),
                reader.Number(12),
                reader.Number(13),
                reader.Number(14),
                reader.Number(15),
                reader.OptionalNumber(16),
                reader.Text(17)),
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

    private static async Task<List<ProductionReportEntry>> ProductionReportsAsync(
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
            SELECT pr.production_order_id, pr.report_type, pr.movement_value,
                   pr.labor_minutes, pr.labor_rate_per_hour, pr.machine_minutes,
                   pr.machine_rate_per_hour, pr.overhead_percentage
            FROM manufacturing.production_reports pr
            WHERE pr.tenant_id = @tenantId
              AND pr.production_order_id = ANY(@orderIds)
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@orderIds", orderIds.ToArray()),
            ],
            reader => new ProductionReportEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.OptionalNumber(2),
                reader.OptionalNumber(3),
                reader.OptionalNumber(4),
                reader.OptionalNumber(5),
                reader.OptionalNumber(6),
                reader.OptionalNumber(7)),
            cancellationToken);
    }

    private sealed record ProductionReportEntry(
        Guid ProductionOrderId,
        string ReportType,
        decimal? MovementValue,
        decimal? LaborMinutes,
        decimal? LaborRatePerHour,
        decimal? MachineMinutes,
        decimal? MachineRatePerHour,
        decimal? OverheadPercentage);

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
        decimal ScrapQuantity,
        decimal MaterialValue,
        decimal LaborValue,
        decimal MachineValue,
        decimal OverheadValue,
        decimal WipValue,
        decimal? VarianceValue,
        string Currency);

    private sealed record VarianceMaterialEntry(
        Guid ProductionOrderId,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        decimal PlannedQuantity,
        decimal ConsumedQuantity);
}
