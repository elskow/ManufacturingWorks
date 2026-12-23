using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class ProcurementReports
{
    internal static async Task<IResult> ProcurementSpend(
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
                new ProcurementSpendReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Procurement",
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
        var spend = new Dictionary<(Guid SupplierId, string Currency), SpendEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await OrderedAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         entity.BaseCurrency,
                         fromInstant,
                         toInstant,
                         supplierId,
                         cancellationToken))
            {
                Accumulate(spend, row, true);
            }

            foreach (var row in await ReceivedAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         entity.BaseCurrency,
                         fromInstant,
                         toInstant,
                         supplierId,
                         cancellationToken))
            {
                Accumulate(spend, row, false);
            }
        }

        var rows = spend.Values
            .OrderBy(row => row.SupplierCode, StringComparer.Ordinal)
            .ThenBy(row => row.Currency, StringComparer.Ordinal)
            .Select(row => new ProcurementSpendRow(
                row.SupplierId,
                row.SupplierCode,
                row.SupplierName,
                row.Currency,
                ReportFormat.Money(row.OrderedValue, row.Currency),
                ReportFormat.Money(row.ReceivedValue, row.Currency)))
            .ToList();

        return Results.Ok(new ProcurementSpendReport(
            ReportScope.Envelope(tenantId, entities, "Procurement", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    internal static async Task<IResult> SupplierPerformance(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? from,
        DateOnly? to,
        Guid? supplierId,
        string? kpi,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden)
        {
            var fallbackKpi = await KpiCatalog.ResolveAsync(
                database,
                null,
                "supplier_on_time_delivery",
                cancellationToken);
            return ReportFailures.ScopeForbidden(
                new SupplierPerformanceReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Procurement",
                        toDate,
                        0),
                    fromDate,
                    toDate,
                    fallbackKpi,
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
        var kpiDefinition = await KpiCatalog.ResolveAsync(
            database,
            kpi,
            "supplier_on_time_delivery",
            cancellationToken);

        var performance = new Dictionary<Guid, PerformanceEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await PerformanceAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         entity.TimeZone,
                         supplierId,
                         cancellationToken))
            {
                if (performance.TryGetValue(row.SupplierId, out var existing))
                {
                    performance[row.SupplierId] = existing with
                    {
                        ReceiptCount = existing.ReceiptCount + row.ReceiptCount,
                        OnTimeCount = existing.OnTimeCount + row.OnTimeCount,
                        DaysLateTotal = existing.DaysLateTotal + row.DaysLateTotal,
                    };
                }
                else
                {
                    performance[row.SupplierId] = row;
                }
            }
        }

        var rows = performance.Values
            .OrderBy(row => row.SupplierCode, StringComparer.Ordinal)
            .Select(row =>
            {
                var percentage = row.ReceiptCount == 0
                    ? (decimal?)null
                    : ReportFormat.RoundPercent(row.OnTimeCount * 100m / row.ReceiptCount);
                var averageDaysLate = row.ReceiptCount == 0
                    ? (decimal?)null
                    : Math.Round(row.DaysLateTotal / row.ReceiptCount, 2, MidpointRounding.AwayFromZero);

                return new SupplierPerformanceRow(
                    row.SupplierId,
                    row.SupplierCode,
                    row.SupplierName,
                    row.ReceiptCount,
                    row.OnTimeCount,
                    percentage,
                    averageDaysLate,
                    row.ReceiptCount == 0 ? "no_receipts" : null);
            })
            .ToList();

        return Results.Ok(new SupplierPerformanceReport(
            ReportScope.Envelope(tenantId, entities, "Procurement", toDate, rows.Count),
            fromDate,
            toDate,
            kpiDefinition,
            rows));
    }

    private static async Task<List<SpendEntry>> OrderedAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string entityCurrency,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT po.supplier_id, COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   COALESCE(NULLIF(BTRIM(po.currency), ''), @entityCurrency),
                   COALESCE(SUM(po.ordered_total), 0)
            FROM procurement.purchase_orders po
            LEFT JOIN masterdata.business_partners bp
                ON bp.id = po.supplier_id AND bp.tenant_id = po.tenant_id
            WHERE po.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND po.status IN ('approved', 'issued', 'partially_received', 'fully_received', 'closed')
              AND COALESCE(po.issued_at, po.created_at) >= @fromInstant
              AND COALESCE(po.issued_at, po.created_at) < @toInstant
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@entityCurrency", entityCurrency),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };

        if (supplierId is { } supplier)
        {
            sql.AppendLine("  AND po.supplier_id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine().AppendLine("GROUP BY po.supplier_id, bp.code, bp.name, COALESCE(NULLIF(BTRIM(po.currency), ''), @entityCurrency)");

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new SpendEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Number(4),
                0m),
            cancellationToken);
    }

    private static async Task<List<SpendEntry>> ReceivedAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string entityCurrency,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT po.supplier_id, COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   COALESCE(NULLIF(BTRIM(grl.currency), ''), NULLIF(BTRIM(po.currency), ''), @entityCurrency),
                   COALESCE(SUM(GREATEST(grl.quantity - grl.rejected_quantity, 0) * grl.unit_cost), 0)
            FROM procurement.goods_receipts gr
            JOIN procurement.goods_receipt_lines grl
                ON grl.goods_receipt_id = gr.id AND grl.tenant_id = gr.tenant_id
            JOIN procurement.purchase_orders po
                ON po.id = gr.purchase_order_id AND po.tenant_id = gr.tenant_id
            LEFT JOIN masterdata.business_partners bp
                ON bp.id = po.supplier_id AND bp.tenant_id = po.tenant_id
            WHERE gr.tenant_id = @tenantId
              AND gr.legal_entity_id = @legalEntityId
              AND gr.status = 'posted'
              AND COALESCE(gr.posted_at, gr.received_at) >= @fromInstant
              AND COALESCE(gr.posted_at, gr.received_at) < @toInstant
              AND grl.quantity > grl.rejected_quantity
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@entityCurrency", entityCurrency),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };

        if (supplierId is { } supplier)
        {
            sql.AppendLine("  AND po.supplier_id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine().AppendLine("GROUP BY po.supplier_id, bp.code, bp.name, COALESCE(NULLIF(BTRIM(grl.currency), ''), NULLIF(BTRIM(po.currency), ''), @entityCurrency)");

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new SpendEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                0m,
                reader.Number(4)),
            cancellationToken);
    }

    private static async Task<List<PerformanceEntry>> PerformanceAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        string timeZone,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH receipt_lines AS (
                SELECT grl.id AS receipt_line_id, grl.purchase_order_line_id, po.supplier_id,
                       pol.ordered_quantity, pol.promised_date,
                       COALESCE(gr.posted_at, gr.received_at) AS posted_at,
                       GREATEST(grl.quantity - grl.rejected_quantity, 0) AS accepted
                FROM procurement.goods_receipt_lines grl
                JOIN procurement.goods_receipts gr
                    ON gr.id = grl.goods_receipt_id AND gr.tenant_id = grl.tenant_id
                JOIN procurement.purchase_orders po
                    ON po.id = gr.purchase_order_id AND po.tenant_id = gr.tenant_id
                JOIN procurement.purchase_order_lines pol
                    ON pol.id = grl.purchase_order_line_id AND pol.tenant_id = grl.tenant_id
                WHERE grl.tenant_id = @tenantId
                  AND gr.legal_entity_id = @legalEntityId
                  AND gr.status = 'posted'
                  AND grl.quantity > grl.rejected_quantity
                  AND COALESCE(gr.posted_at, gr.received_at) < @toInstant
            ),
            cumulative AS (
                SELECT receipt_line_id, purchase_order_line_id, supplier_id, ordered_quantity,
                       promised_date, posted_at,
                       SUM(accepted) OVER (
                           PARTITION BY purchase_order_line_id
                           ORDER BY posted_at, receipt_line_id
                           ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
                       ) AS cumulative_accepted
                FROM receipt_lines
            ),
            completed AS (
                SELECT supplier_id, posted_at, promised_date
                FROM (
                    SELECT supplier_id, posted_at, promised_date,
                           ROW_NUMBER() OVER (
                               PARTITION BY purchase_order_line_id
                               ORDER BY posted_at, receipt_line_id
                           ) AS completion_rank
                    FROM cumulative
                    WHERE cumulative_accepted >= ordered_quantity
                      AND ordered_quantity > 0
                ) ranked
                WHERE completion_rank = 1
                  AND posted_at >= @fromInstant
            ),
            timed AS (
                SELECT supplier_id, promised_date,
                       (posted_at AT TIME ZONE @timeZone)::date AS received_date
                FROM completed
            ),
            supplier_stats AS (
                SELECT supplier_id,
                       COUNT(*)::int AS receipt_count,
                       (COUNT(*) FILTER (WHERE received_date <= promised_date))::int AS on_time_count,
                       COALESCE(SUM(GREATEST(0, received_date - promised_date)), 0)::numeric AS days_late
                FROM timed
                GROUP BY supplier_id
            )
            SELECT bp.id, COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   COALESCE(ss.receipt_count, 0), COALESCE(ss.on_time_count, 0),
                   COALESCE(ss.days_late, 0)
            FROM masterdata.business_partners bp
            LEFT JOIN supplier_stats ss ON ss.supplier_id = bp.id
            WHERE bp.tenant_id = @tenantId
              AND bp.is_supplier
              AND (bp.is_active OR ss.supplier_id IS NOT NULL)
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
            new("@timeZone", timeZone),
        };

        if (supplierId is { } supplier)
        {
            sql.AppendLine("  AND bp.id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine("ORDER BY bp.code");

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new PerformanceEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Integer(3),
                reader.Integer(4),
                reader.Number(5)),
            cancellationToken);
    }

    private static void Accumulate(
        Dictionary<(Guid SupplierId, string Currency), SpendEntry> spend,
        SpendEntry row,
        bool ordered)
    {
        var currency = row.Currency.Trim().ToUpperInvariant();
        var key = (row.SupplierId, currency);

        if (spend.TryGetValue(key, out var existing))
        {
            spend[key] = ordered
                ? existing with { OrderedValue = existing.OrderedValue + row.OrderedValue }
                : existing with { ReceivedValue = existing.ReceivedValue + row.ReceivedValue };
            return;
        }

        spend[key] = row with
        {
            Currency = currency,
            OrderedValue = ordered ? row.OrderedValue : 0m,
            ReceivedValue = ordered ? 0m : row.ReceivedValue,
        };
    }

    private sealed record SpendEntry(
        Guid SupplierId,
        string SupplierCode,
        string SupplierName,
        string Currency,
        decimal OrderedValue,
        decimal ReceivedValue);

    private sealed record PerformanceEntry(
        Guid SupplierId,
        string SupplierCode,
        string SupplierName,
        int ReceiptCount,
        int OnTimeCount,
        decimal DaysLateTotal);
}
