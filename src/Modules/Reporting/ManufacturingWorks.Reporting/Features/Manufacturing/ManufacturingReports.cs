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
        string? kpi,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden)
        {
            var fallbackKpi = await KpiCatalog.ResolveAsync(database, null, "production_yield", cancellationToken);
            var fallbackScrapKpi = await KpiCatalog.ResolveAsync(database, null, "scrap_rate", cancellationToken);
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
                    fallbackKpi,
                    fallbackScrapKpi,
                    0,
                    null,
                    []),
                scope.Entities.Select(entity => entity.LegalEntityId).ToList());
        }

        (fromDate, toDate) = ReportScope.Period(from, to);
        var kpiDefinition = await KpiCatalog.ResolveAsync(database, kpi, "production_yield", cancellationToken);
        var scrapKpi = await KpiCatalog.ResolveAsync(database, null, "scrap_rate", cancellationToken);

        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var rows = new List<ProductionOutputRow>();
        var openOrders = 0;
        var aggregateOutput = 0m;
        var aggregateInput = 0m;
        var hasYield = false;

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
            var orders = await OutputOrdersAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken);
            var outputRows = await OutputLinesAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken);
            var inputs = await OutputInputsAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken);
            var scraps = await OutputScrapAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromInstant,
                toInstant,
                cancellationToken);
            var outputsByOrder = outputRows
                .GroupBy(row => row.ProductionOrderId)
                .ToDictionary(group => group.Key, group => group.ToList());
            var inputByOrder = inputs.ToDictionary(row => row.ProductionOrderId);
            var scrapByKey = scraps
                .GroupBy(row => (row.ProductionOrderId, row.ItemId, row.Uom))
                .ToDictionary(group => group.Key, group => group.Sum(row => row.Quantity));

            foreach (var order in orders)
            {
                var orderOutputs = outputsByOrder.GetValueOrDefault(order.ProductionOrderId, []);
                var outputQuantity = orderOutputs.Sum(row => row.Quantity);

                if (orderOutputs.Count == 0 || outputQuantity <= 0m)
                {
                    if (order.Status is "closed" or "cancelled")
                    {
                        continue;
                    }

                    openOrders++;
                    var openScrap = scrapByKey.GetValueOrDefault((order.ProductionOrderId, order.ItemId, order.Uom));
                    rows.Add(new ProductionOutputRow(
                        order.LegalEntityId,
                        order.ProductionOrderId,
                        order.OrderNumber,
                        order.ItemId,
                        order.ItemCode,
                        order.ItemName,
                        null,
                        null,
                        null,
                        null,
                        order.Uom,
                        order.Status,
                        ReportFormat.Quantity(order.PlannedQuantity, order.Uom),
                        ReportFormat.Quantity(0m, order.Uom),
                        ReportFormat.Quantity(openScrap, order.Uom),
                        null,
                        order.PlannedStart,
                        order.PlannedFinish,
                        order.CompletedAt));
                    continue;
                }

                var outputUoms = orderOutputs
                    .Select(row => row.Uom)
                    .Where(uom => !string.IsNullOrWhiteSpace(uom))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                var mixedOutput = outputUoms.Count > 1;
                var mainOutputs = mixedOutput
                    ? orderOutputs.Where(row => row.ItemId == order.ItemId
                        && string.Equals(row.Uom, order.Uom, StringComparison.OrdinalIgnoreCase)).ToList()
                    : [];
                var basisOutputs = mixedOutput
                    ? mainOutputs.Count > 0 ? mainOutputs : orderOutputs.Where(row => string.Equals(row.Uom, order.Uom, StringComparison.OrdinalIgnoreCase)).ToList()
                    : orderOutputs;
                var outputBasis = Amounts.RoundQuantity(basisOutputs.Sum(row => row.Quantity));
                var outputBasisUom = mixedOutput
                    ? basisOutputs.Select(row => row.Uom).Where(uom => !string.IsNullOrWhiteSpace(uom)).Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? order.Uom
                    : outputUoms.FirstOrDefault() ?? order.Uom;
                var input = inputByOrder.GetValueOrDefault(order.ProductionOrderId);
                var inputBasis = input is not null
                    && input.UomCount == 1
                    && string.Equals(input.Uom, outputBasisUom, StringComparison.OrdinalIgnoreCase)
                        ? input.Quantity
                        : order.PlannedQuantity;
                var yieldPercentage = inputBasis > 0m && outputBasis > 0m
                    ? ReportFormat.RoundPercent(outputBasis / inputBasis * 100m)
                    : (decimal?)null;

                if (yieldPercentage is not null)
                {
                    hasYield = true;
                    aggregateOutput += outputBasis;
                    aggregateInput += inputBasis;
                }

                foreach (var output in orderOutputs)
                {
                    var percentage = output.PlannedOutputPercentage > 0m
                        ? output.PlannedOutputPercentage
                        : output.ItemId == order.ItemId ? 100m : 0m;
                    var planned = Amounts.RoundQuantity(order.PlannedQuantity * percentage / 100m);
                    var scrap = scrapByKey.GetValueOrDefault((order.ProductionOrderId, output.ItemId, output.Uom));

                    rows.Add(new ProductionOutputRow(
                        order.LegalEntityId,
                        order.ProductionOrderId,
                        order.OrderNumber,
                        output.ItemId,
                        output.ItemCode,
                        output.ItemName,
                        output.LotId,
                        output.LotCode,
                        output.SerialId,
                        output.SerialCode,
                        output.Uom,
                        order.Status,
                        ReportFormat.Quantity(planned, output.Uom),
                        ReportFormat.Quantity(output.Quantity, output.Uom),
                        ReportFormat.Quantity(scrap, output.Uom),
                        yieldPercentage,
                        order.PlannedStart,
                        order.PlannedFinish,
                        order.CompletedAt));
                }
            }
        }

        var ordered = rows
            .OrderBy(row => row.OrderNumber, StringComparer.Ordinal)
            .ThenBy(row => row.ItemCode, StringComparer.Ordinal)
            .ThenBy(row => row.LotCode, StringComparer.Ordinal)
            .ThenBy(row => row.SerialCode, StringComparer.Ordinal)
            .ToList();
        var yieldPercent = hasYield && aggregateInput > 0m
            ? ReportFormat.RoundPercent(aggregateOutput / aggregateInput * 100m)
            : (decimal?)null;

        return Results.Ok(new ProductionOutputReport(
            ReportScope.Envelope(tenantId, entities, "Manufacturing", toDate, ordered.Count),
            fromDate,
            toDate,
            kpiDefinition,
            scrapKpi,
            openOrders,
            yieldPercent,
            ordered));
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
                var productionReports = orderReports
                    .Where(report => string.Equals(report.ReportType, "production", StringComparison.Ordinal))
                    .ToList();
                var materialCost = closed
                    ? order.MaterialValue
                    : Amounts.RoundMoney(orderReports
                        .Where(report => string.Equals(report.ReportType, "material_issue", StringComparison.Ordinal))
                        .Sum(report => report.MovementValue ?? 0m)
                        + productionReports.Sum(report => report.ConsumptionValue ?? 0m));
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
                    foreach (var report in productionReports)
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

    private static async Task<List<OutputOrderEntry>> OutputOrdersAsync(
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
                   po.planned_quantity, po.planned_start, po.planned_finish, po.completed_at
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
            reader => new OutputOrderEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Text(5),
                reader.Text(6),
                reader.Text(7),
                reader.Number(8),
                reader.Date(9),
                reader.Date(10),
                reader.OptionalTimestamp(11)),
            cancellationToken);
    }

    private static async Task<List<OutputRowEntry>> OutputLinesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT po.legal_entity_id, po.id, po.order_number,
                   o.item_id, COALESCE(oi.code, ''), COALESCE(oi.name, ''),
                   o.lot_id, l.code, o.serial_id, sn.code,
                   COALESCE(NULLIF(o.uom, ''), po.uom, oi.base_uom_code, ''),
                   MAX(o.planned_output_percentage), SUM(o.quantity)
            FROM manufacturing.production_report_outputs o
            JOIN manufacturing.production_reports pr
                ON pr.id = o.report_id AND pr.tenant_id = o.tenant_id
            JOIN manufacturing.production_orders po
                ON po.id = o.production_order_id AND po.tenant_id = o.tenant_id
            LEFT JOIN masterdata.items oi
                ON oi.id = o.item_id AND oi.tenant_id = o.tenant_id
            LEFT JOIN inventory.lots l
                ON l.id = o.lot_id AND l.tenant_id = o.tenant_id
            LEFT JOIN inventory.serial_numbers sn
                ON sn.id = o.serial_id AND sn.tenant_id = o.tenant_id
            WHERE po.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND pr.reported_at >= @fromInstant
              AND pr.reported_at < @toInstant
            GROUP BY po.legal_entity_id, po.id, po.order_number, o.item_id, oi.code, oi.name,
                     o.lot_id, l.code, o.serial_id, sn.code,
                     COALESCE(NULLIF(o.uom, ''), po.uom, oi.base_uom_code, '')
            HAVING SUM(o.quantity) > 0
            ORDER BY po.order_number, oi.code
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
            reader => new OutputRowEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Text(5),
                reader.OptionalIdentifier(6),
                reader.OptionalText(7),
                reader.OptionalIdentifier(8),
                reader.OptionalText(9),
                reader.Text(10),
                reader.Number(11),
                reader.Number(12)),
            cancellationToken);
    }

    private static async Task<List<OutputInputEntry>> OutputInputsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT pr.production_order_id, COALESCE(SUM(c.quantity), 0),
                   COUNT(DISTINCT NULLIF(c.uom, ''))::int, MIN(NULLIF(c.uom, ''))
            FROM manufacturing.production_report_consumptions c
            JOIN manufacturing.production_reports pr
                ON pr.id = c.report_id AND pr.tenant_id = c.tenant_id
            JOIN manufacturing.production_orders po
                ON po.id = pr.production_order_id AND po.tenant_id = pr.tenant_id
            WHERE po.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND pr.reported_at >= @fromInstant
              AND pr.reported_at < @toInstant
            GROUP BY pr.production_order_id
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
            reader => new OutputInputEntry(
                reader.Identifier(0),
                Amounts.RoundQuantity(reader.Number(1)),
                reader.Integer(2),
                reader.OptionalText(3)),
            cancellationToken);
    }

    private static async Task<List<OutputScrapEntry>> OutputScrapAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT sr.production_order_id, sr.item_id,
                   COALESCE(NULLIF(sr.uom, ''), i.base_uom_code, ''), SUM(sr.quantity)
            FROM manufacturing.scrap_records sr
            JOIN manufacturing.production_orders po
                ON po.id = sr.production_order_id AND po.tenant_id = sr.tenant_id
            LEFT JOIN masterdata.items i
                ON i.id = sr.item_id AND i.tenant_id = sr.tenant_id
            WHERE sr.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND sr.created_at >= @fromInstant
              AND sr.created_at < @toInstant
            GROUP BY sr.production_order_id, sr.item_id, COALESCE(NULLIF(sr.uom, ''), i.base_uom_code, '')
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
            reader => new OutputScrapEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                Amounts.RoundQuantity(reader.Number(3))),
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
                   pr.machine_rate_per_hour, pr.overhead_percentage, pr.consumption_value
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
                reader.OptionalNumber(7),
                reader.OptionalNumber(8)),
            cancellationToken);
    }

    private sealed record OutputOrderEntry(
        Guid LegalEntityId,
        Guid ProductionOrderId,
        string OrderNumber,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        string Status,
        decimal PlannedQuantity,
        DateOnly PlannedStart,
        DateOnly PlannedFinish,
        DateTimeOffset? CompletedAt);

    private sealed record OutputRowEntry(
        Guid LegalEntityId,
        Guid ProductionOrderId,
        string OrderNumber,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        Guid? LotId,
        string? LotCode,
        Guid? SerialId,
        string? SerialCode,
        string Uom,
        decimal PlannedOutputPercentage,
        decimal Quantity);

    private sealed record OutputInputEntry(
        Guid ProductionOrderId,
        decimal Quantity,
        int UomCount,
        string? Uom);

    private sealed record OutputScrapEntry(
        Guid ProductionOrderId,
        Guid ItemId,
        string Uom,
        decimal Quantity);

    private sealed record ProductionReportEntry(
        Guid ProductionOrderId,
        string ReportType,
        decimal? MovementValue,
        decimal? LaborMinutes,
        decimal? LaborRatePerHour,
        decimal? MachineMinutes,
        decimal? MachineRatePerHour,
        decimal? OverheadPercentage,
        decimal? ConsumptionValue);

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
