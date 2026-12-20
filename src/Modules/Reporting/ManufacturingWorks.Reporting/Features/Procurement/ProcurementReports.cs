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
                scope.Entities.Select(entity => entity.LegalEntityId).ToList());
        }

        (fromDate, toDate) = ReportScope.Period(from, to);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var spend = new Dictionary<(Guid SupplierId, string Currency), SpendEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await OrderedAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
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
                         fromDate,
                         toDate,
                         entity.TimeZone,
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
                scope.Entities.Select(entity => entity.LegalEntityId).ToList());
        }

        (fromDate, toDate) = ReportScope.Period(from, to);
        var kpiDefinition = await KpiCatalog.ResolveAsync(
            database,
            kpi,
            "supplier_on_time_delivery",
            cancellationToken);

        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var performance = new Dictionary<Guid, PerformanceEntry>();

        foreach (var entity in entities)
        {
            foreach (var row in await PerformanceAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromDate,
                         toDate,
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
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT po.supplier_id, COALESCE(bp.code, ''), COALESCE(bp.name, ''), po.currency,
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
            new("@fromInstant", fromInstant),
            new("@toInstant", toInstant),
        };

        if (supplierId is { } supplier)
        {
            sql.AppendLine("  AND po.supplier_id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine().AppendLine("GROUP BY po.supplier_id, bp.code, bp.name, po.currency");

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
        DateOnly fromDate,
        DateOnly toDate,
        string timeZone,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT po.supplier_id, COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   COALESCE(NULLIF(grl.currency, ''), po.currency),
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
              AND (COALESCE(gr.posted_at, gr.received_at) AT TIME ZONE @timeZone)::date >= @fromDate
              AND (COALESCE(gr.posted_at, gr.received_at) AT TIME ZONE @timeZone)::date <= @toDate
              AND grl.quantity > grl.rejected_quantity
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromDate", fromDate),
            new("@toDate", toDate),
            new("@timeZone", timeZone),
        };

        if (supplierId is { } supplier)
        {
            sql.AppendLine("  AND po.supplier_id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine().AppendLine("GROUP BY po.supplier_id, bp.code, bp.name, COALESCE(NULLIF(grl.currency, ''), po.currency)");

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
        DateOnly fromDate,
        DateOnly toDate,
        string timeZone,
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            SELECT bp.id, COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   COUNT(r.id)::int AS receipt_count,
                   (COUNT(*) FILTER (WHERE r.id IS NOT NULL AND r.received_date <= r.promised_date))::int AS on_time_count,
                   (COALESCE(SUM(GREATEST(0, r.received_date - r.promised_date)) FILTER (WHERE r.id IS NOT NULL), 0))::numeric AS days_late
            FROM masterdata.business_partners bp
            LEFT JOIN (
                SELECT grl.id, po.supplier_id, pol.promised_date,
                       (COALESCE(gr.posted_at, gr.received_at) AT TIME ZONE @timeZone)::date AS received_date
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
                  AND (COALESCE(gr.posted_at, gr.received_at) AT TIME ZONE @timeZone)::date >= @fromDate
                  AND (COALESCE(gr.posted_at, gr.received_at) AT TIME ZONE @timeZone)::date <= @toDate
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@fromDate", fromDate),
            new("@toDate", toDate),
            new("@timeZone", timeZone),
        };

        if (supplierId is { } supplier)
        {
            sql.AppendLine("                  AND po.supplier_id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine(
            """
            ) r ON r.supplier_id = bp.id
            WHERE bp.tenant_id = @tenantId
              AND bp.is_supplier
              AND (bp.is_active OR r.id IS NOT NULL)
            """);

        if (supplierId is { } partner)
        {
            sql.AppendLine("              AND bp.id = @supplierId");
        }

        sql.AppendLine().AppendLine("GROUP BY bp.id, bp.code, bp.name").AppendLine("ORDER BY bp.code");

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
