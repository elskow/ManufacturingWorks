using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class SalesReports
{
    internal static async Task<IResult> SalesMargin(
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
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new SalesMarginReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Sales",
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
        var entries = new List<MarginEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
            entries.AddRange(await MarginAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                entity.BaseCurrency,
                entity.TimeZone,
                fromInstant,
                toInstant,
                cancellationToken));
        }

        var rows = entries
            .OrderBy(entry => entry.DeliveryDate)
            .ThenBy(entry => entry.DeliveryNumber, StringComparer.Ordinal)
            .ThenBy(entry => entry.ItemCode, StringComparer.Ordinal)
            .Select(entry =>
            {
                var revenue = Amounts.RoundMoney(entry.Revenue);
                var cost = Amounts.RoundMoney(entry.Cost);
                var margin = Amounts.RoundMoney(revenue - cost);
                var percentage = revenue > 0m
                    ? (decimal?)ReportFormat.RoundPercent(margin * 100m / revenue)
                    : null;

                return new SalesMarginRow(
                    entry.LegalEntityId,
                    entry.SalesOrderId,
                    entry.OrderNumber,
                    entry.DeliveryRequestId,
                    entry.DeliveryNumber,
                    entry.CustomerId,
                    entry.CustomerCode,
                    entry.CustomerName,
                    entry.ItemId,
                    entry.ItemCode,
                    entry.ItemName,
                    entry.Uom,
                    entry.DeliveryDate,
                    ReportFormat.Quantity(entry.Quantity, entry.Uom),
                    ReportFormat.Money(revenue, entry.Currency),
                    ReportFormat.Money(cost, entry.Currency),
                    ReportFormat.Money(margin, entry.Currency),
                    percentage);
            })
            .ToList();

        return Results.Ok(new SalesMarginReport(
            ReportScope.Envelope(tenantId, entities, "Sales", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    private static async Task<List<MarginEntry>> MarginAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string currency,
        string timeZone,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            WITH deliveries AS (
                SELECT dr.id, dr.document_number, dr.sales_order_id, dr.legal_entity_id, dr.confirmed_at
                FROM sales.delivery_requests dr
                WHERE dr.tenant_id = @tenantId
                  AND dr.legal_entity_id = @legalEntityId
                  AND dr.status = 'confirmed'
                  AND dr.confirmed_at >= @fromInstant
                  AND dr.confirmed_at < @toInstant
            ),
            delivery_items AS (
                SELECT d.id AS delivery_request_id, d.legal_entity_id, d.sales_order_id, d.document_number,
                       d.confirmed_at, dl.item_id,
                       COALESCE(NULLIF(dl.uom, ''), i.base_uom_code, '') AS uom,
                       SUM(dl.requested_quantity) AS quantity,
                       SUM(dl.line_amount) AS revenue
                FROM deliveries d
                JOIN sales.delivery_request_lines dl
                    ON dl.delivery_request_id = d.id AND dl.tenant_id = @tenantId
                LEFT JOIN masterdata.items i
                    ON i.id = dl.item_id AND i.tenant_id = dl.tenant_id
                GROUP BY d.id, d.legal_entity_id, d.sales_order_id, d.document_number, d.confirmed_at,
                         dl.item_id, COALESCE(NULLIF(dl.uom, ''), i.base_uom_code, '')
            ),
            costs AS (
                SELECT e.source_id AS delivery_request_id, e.item_id, SUM(-e.value) AS cost
                FROM inventory.stock_ledger_entries e
                JOIN deliveries d ON d.id = e.source_id AND d.legal_entity_id = e.legal_entity_id
                WHERE e.tenant_id = @tenantId
                  AND e.legal_entity_id = @legalEntityId
                  AND e.source_module = 'Sales'
                  AND e.source_type = 'delivery'
                GROUP BY e.source_id, e.item_id
            )
            SELECT di.legal_entity_id, di.sales_order_id, so.document_number, di.delivery_request_id,
                   di.document_number, so.customer_id, COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   di.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''), di.uom,
                   di.quantity, di.revenue, COALESCE(c.cost, 0), di.confirmed_at
            FROM delivery_items di
            JOIN sales.sales_orders so
                ON so.id = di.sales_order_id AND so.tenant_id = @tenantId
            LEFT JOIN masterdata.business_partners bp
                ON bp.id = so.customer_id AND bp.tenant_id = so.tenant_id
            LEFT JOIN masterdata.items i
                ON i.id = di.item_id AND i.tenant_id = @tenantId
            LEFT JOIN costs c
                ON c.delivery_request_id = di.delivery_request_id AND c.item_id = di.item_id
            ORDER BY di.document_number, i.code, di.item_id
            """;

        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@fromInstant", fromInstant),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new MarginRawEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Identifier(5),
                reader.Text(6),
                reader.Text(7),
                reader.Identifier(8),
                reader.Text(9),
                reader.Text(10),
                reader.Text(11),
                reader.Number(12),
                reader.Number(13),
                reader.Number(14),
                reader.Timestamp(15)),
            cancellationToken);

        return rows.Select(row => new MarginEntry(
            row.LegalEntityId,
            row.SalesOrderId,
            row.OrderNumber,
            row.DeliveryRequestId,
            row.DeliveryNumber,
            row.CustomerId,
            row.CustomerCode,
            row.CustomerName,
            row.ItemId,
            row.ItemCode,
            row.ItemName,
            row.Uom,
            ReportTime.LocalDate(row.ConfirmedAt, timeZone),
            row.Quantity,
            row.Revenue,
            row.Cost,
            currency)).ToList();
    }

    private sealed record MarginRawEntry(
        Guid LegalEntityId,
        Guid SalesOrderId,
        string OrderNumber,
        Guid DeliveryRequestId,
        string DeliveryNumber,
        Guid CustomerId,
        string CustomerCode,
        string CustomerName,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        decimal Quantity,
        decimal Revenue,
        decimal Cost,
        DateTimeOffset ConfirmedAt);

    private sealed record MarginEntry(
        Guid LegalEntityId,
        Guid SalesOrderId,
        string OrderNumber,
        Guid DeliveryRequestId,
        string DeliveryNumber,
        Guid CustomerId,
        string CustomerCode,
        string CustomerName,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        DateOnly DeliveryDate,
        decimal Quantity,
        decimal Revenue,
        decimal Cost,
        string Currency);
}
