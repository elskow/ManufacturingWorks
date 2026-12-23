using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class SalesReports
{
    internal static async Task<IResult> SalesFulfillment(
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
                new SalesFulfillmentReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Sales",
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
        var entries = new List<FulfillmentEntry>();

        foreach (var entity in entities)
        {
            var (_, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);
            entries.AddRange(await FulfillmentAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromDate,
                toDate,
                toInstant,
                cancellationToken));
        }

        var rows = entries
            .OrderBy(entry => entry.SalesOrderNumber, StringComparer.Ordinal)
            .ThenBy(entry => entry.LineNumber)
            .Select(entry => new SalesFulfillmentRow(
                entry.LegalEntityId,
                entry.SalesOrderId,
                entry.SalesOrderNumber,
                entry.SalesOrderLineId,
                entry.LineNumber,
                entry.ItemId,
                entry.ItemCode,
                entry.ItemName,
                entry.Status,
                ReportFormat.Quantity(entry.OrderedQuantity, entry.Uom),
                ReportFormat.Quantity(entry.ReservedQuantity, entry.Uom),
                ReportFormat.Quantity(entry.DeliveredQuantity, entry.Uom),
                ReportFormat.Quantity(entry.InvoicedQuantity, entry.Uom),
                entry.LeadTimeDays))
            .ToList();

        return Results.Ok(new SalesFulfillmentReport(
            ReportScope.Envelope(tenantId, entities, "Sales", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    internal static async Task<IResult> OutstandingInvoices(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.AsOfOrFallback(asOf);

        OutstandingInvoiceReport Build(IReadOnlyList<OutstandingInvoiceRow> rows) =>
            new(
                ReportScope.Envelope(tenantId, entities, "Accounting", reportDate, rows.Count),
                reportDate,
                rows);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(Build([]), scope.RequestedEntityIds);
        }

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
        }

        var entries = new List<ArOpenItem>();

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            var read = await AccountingSource.ReadAsync(
                token => accounting.GetArOpenItems(
                    new ArOpenItemsQuery(
                        tenantId,
                        entity.LegalEntityId,
                        entityDate,
                        entityDate,
                        entity.BaseCurrency),
                    token),
                cancellationToken);

            if (!read.Available)
            {
                return ReportFailures.SourceUnavailable(Build([]));
            }

            var result = read.Value;
            if (result is null)
            {
                return ReportFailures.SourceUnavailable(Build([]));
            }

            entries.AddRange(result.Items);
        }

        var partners = await PartnersAsync(
            database,
            tenantId,
            entries.Select(entry => entry.CustomerId).Distinct().ToList(),
            cancellationToken);
        var rows = entries
            .Where(entry => entry.OpenAmount > 0m
                && !string.Equals(entry.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(entry.Status, "paid", StringComparison.OrdinalIgnoreCase))
            .OrderBy(entry => entry.DueDate)
            .ThenBy(entry => entry.DocumentNumber, StringComparer.Ordinal)
            .Select(entry =>
            {
                var partner = partners.GetValueOrDefault(entry.CustomerId);

                return new OutstandingInvoiceRow(
                    entry.LegalEntityId,
                    entry.CustomerInvoiceId,
                    entry.CustomerId,
                    partner?.Code ?? "",
                    partner?.Name ?? "",
                    entry.DocumentNumber,
                    entry.InvoiceDate,
                    entry.DueDate,
                    entry.Currency,
                    entry.Status,
                    entry.DaysOverdue,
                    ReportFormat.Money(entry.GrossAmount, entry.Currency),
                    ReportFormat.Money(entry.OpenAmount, entry.Currency));
            })
            .ToList();

        return Results.Ok(Build(rows));
    }

    private static async Task<List<FulfillmentEntry>> FulfillmentAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly from,
        DateOnly to,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT so.legal_entity_id, so.id, so.document_number, so.status, sol.id, sol.line_number,
                   sol.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(sol.uom, ''), i.base_uom_code, ''),
                   sol.ordered_quantity,
                   COALESCE((
                       SELECT SUM(GREATEST(0,
                           r.quantity
                           - COALESCE((SELECT SUM(rc.quantity) FROM inventory.reservation_consumptions rc
                                       WHERE rc.tenant_id = r.tenant_id AND rc.reservation_id = r.id
                                         AND rc.created_at < @toInstant), 0)
                           - COALESCE((SELECT SUM(rr.quantity) FROM inventory.reservation_releases rr
                                       WHERE rr.tenant_id = r.tenant_id AND rr.reservation_id = r.id
                                         AND rr.created_at < @toInstant), 0)))
                       FROM sales.sales_order_line_reservations slr
                       JOIN inventory.reservations r
                         ON r.id = slr.reservation_id AND r.tenant_id = slr.tenant_id
                       WHERE slr.tenant_id = @tenantId
                         AND slr.sales_order_line_id = sol.id
                         AND r.created_at < @toInstant
                         AND (r.expires_at IS NULL OR r.expires_at > @toInstant)), 0) AS reserved_quantity,
                   COALESCE((
                       SELECT SUM(drl.delivered_quantity)
                       FROM sales.delivery_requests dr2
                       JOIN sales.delivery_request_lines drl
                         ON drl.delivery_request_id = dr2.id AND drl.tenant_id = dr2.tenant_id
                       WHERE dr2.tenant_id = @tenantId
                         AND dr2.sales_order_id = so.id
                         AND drl.sales_order_line_id = sol.id
                         AND dr2.status IN ('confirmed', 'delivered')
                         AND dr2.stock_posting_id IS NOT NULL
                         AND drl.delivered_quantity > 0
                         AND dr2.confirmed_at < @toInstant), 0) AS delivered_quantity,
                   COALESCE((
                       SELECT SUM(cirl.quantity)
                       FROM sales.customer_invoice_requests cir
                       JOIN sales.customer_invoice_request_lines cirl
                         ON cirl.customer_invoice_request_id = cir.id AND cirl.tenant_id = cir.tenant_id
                       JOIN accounting.customer_invoices ci
                         ON ci.id = cir.invoice_id AND ci.tenant_id = cir.tenant_id
                       WHERE cir.tenant_id = @tenantId
                         AND cir.sales_order_id = so.id
                         AND cirl.sales_order_line_id = sol.id
                         AND cir.status = 'posted'
                         AND ci.posted_at IS NOT NULL
                         AND ci.posted_at < @toInstant), 0) AS invoiced_quantity,
                   CASE
                       WHEN so.confirmed_at IS NULL OR MIN(dr.confirmed_at) IS NULL THEN NULL
                       ELSE GREATEST(0, FLOOR(EXTRACT(EPOCH FROM (MIN(dr.confirmed_at) - so.confirmed_at)) / 86400))::int
                   END AS lead_time_days
            FROM sales.sales_orders so
            JOIN sales.sales_order_lines sol
                ON sol.sales_order_id = so.id AND sol.tenant_id = so.tenant_id
            LEFT JOIN sales.delivery_requests dr
                ON dr.sales_order_id = so.id
                AND dr.tenant_id = so.tenant_id
                AND dr.status IN ('confirmed', 'delivered')
                AND dr.stock_posting_id IS NOT NULL
                AND dr.confirmed_at < @toInstant
            LEFT JOIN masterdata.items i ON i.id = sol.item_id AND i.tenant_id = sol.tenant_id
            WHERE so.tenant_id = @tenantId
              AND so.legal_entity_id = @legalEntityId
              AND so.order_date >= @from
              AND so.order_date <= @to
            GROUP BY so.legal_entity_id, so.id, so.document_number, so.status, so.confirmed_at,
                     sol.id, sol.line_number, sol.item_id, i.code, i.name, sol.uom,
                     i.base_uom_code, sol.ordered_quantity
            ORDER BY so.document_number, sol.line_number
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@from", from),
                new ReportParameter("@to", to),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new FulfillmentEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Text(3),
                reader.Identifier(4),
                reader.Integer(5),
                reader.Identifier(6),
                reader.Text(7),
                reader.Text(8),
                reader.Text(9),
                reader.Number(10),
                reader.Number(11),
                reader.Number(12),
                reader.Number(13),
                reader.OptionalInteger(14)),
            cancellationToken);
    }

    private static async Task<Dictionary<Guid, PartnerLabel>> PartnersAsync(
        ReportingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> customerIds,
        CancellationToken cancellationToken)
    {
        if (customerIds.Count == 0)
        {
            return [];
        }

        const string sql =
            """
            SELECT id, COALESCE(code, ''), COALESCE(name, '')
            FROM masterdata.business_partners
            WHERE tenant_id = @tenantId
              AND id = ANY(@customerIds)
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@customerIds", customerIds.ToArray()),
            ],
            reader => new PartnerLabel(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2)),
            cancellationToken);

        return rows.ToDictionary(row => row.PartnerId);
    }

    private sealed record FulfillmentEntry(
        Guid LegalEntityId,
        Guid SalesOrderId,
        string SalesOrderNumber,
        string Status,
        Guid SalesOrderLineId,
        int LineNumber,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        decimal OrderedQuantity,
        decimal ReservedQuantity,
        decimal DeliveredQuantity,
        decimal InvoicedQuantity,
        int? LeadTimeDays);

    private sealed record PartnerLabel(Guid PartnerId, string Code, string Name);
}
