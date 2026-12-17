using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class SalesReports
{
    internal static async Task<IResult> SalesFulfillment(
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
        var entries = new List<FulfillmentEntry>();

        foreach (var entity in entities)
        {
            entries.AddRange(await FulfillmentAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                fromDate,
                toDate,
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
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entities = await ReportScope.Entities(legalEntities, request, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var entries = new List<InvoiceEntry>();
        var reportDate = ReportScope.RetainedFrom;
        var explicitAsOf = asOf is not null;

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
            entries.AddRange(await InvoicesAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                explicitAsOf ? entityDate : null,
                entityDate,
                entity.BaseCurrency,
                cancellationToken));
        }

        var rows = entries
            .OrderBy(entry => entry.DueDate)
            .ThenBy(entry => entry.DocumentNumber, StringComparer.Ordinal)
            .Select(entry => new OutstandingInvoiceRow(
                entry.LegalEntityId,
                entry.CustomerInvoiceId,
                entry.CustomerId,
                entry.CustomerCode,
                entry.CustomerName,
                entry.DocumentNumber,
                entry.InvoiceDate,
                entry.DueDate,
                entry.Currency,
                entry.Status,
                entry.DaysOverdue,
                ReportFormat.Money(entry.GrossAmount, entry.Currency),
                ReportFormat.Money(entry.OpenAmount, entry.Currency)))
            .ToList();

        return Results.Ok(new OutstandingInvoiceReport(
            ReportScope.Envelope(tenantId, entities, "Accounting", reportDate, rows.Count),
            reportDate,
            rows));
    }

    private static async Task<List<FulfillmentEntry>> FulfillmentAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT so.legal_entity_id, so.id, so.document_number, so.status, sol.id, sol.line_number,
                   sol.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(sol.uom, ''), i.base_uom_code, ''),
                   sol.ordered_quantity, sol.reserved_quantity, sol.delivered_quantity,
                   sol.invoiced_quantity,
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
                AND dr.status = 'confirmed'
                AND dr.stock_posting_id IS NOT NULL
            LEFT JOIN masterdata.items i ON i.id = sol.item_id AND i.tenant_id = sol.tenant_id
            WHERE so.tenant_id = @tenantId
              AND so.legal_entity_id = @legalEntityId
              AND so.order_date >= @from
              AND so.order_date <= @to
            GROUP BY so.legal_entity_id, so.id, so.document_number, so.status, so.confirmed_at,
                     sol.id, sol.line_number, sol.item_id, i.code, i.name, sol.uom,
                     i.base_uom_code, sol.ordered_quantity, sol.reserved_quantity,
                     sol.delivered_quantity, sol.invoiced_quantity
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

    private static async Task<List<InvoiceEntry>> InvoicesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly? cutoff,
        DateOnly asOf,
        string currency,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT ci.legal_entity_id, ci.id, ci.customer_id, COALESCE(bp.code, ''),
                   COALESCE(bp.name, ''), ci.number, ci.invoice_date, ci.due_date, ci.currency,
                   ci.status, GREATEST(0, @asOf::date - ci.due_date)::int,
                   ci.gross_amount,
                   GREATEST(0, ci.open_amount - COALESCE(cn.credited, 0)) AS open_amount
            FROM accounting.customer_invoices ci
            LEFT JOIN masterdata.business_partners bp
                ON bp.id = ci.customer_id AND bp.tenant_id = ci.tenant_id
            LEFT JOIN (
                SELECT tenant_id, corrects_invoice_id, SUM(gross_amount) AS credited
                FROM accounting.customer_credit_notes
                WHERE status = 'posted'
                GROUP BY tenant_id, corrects_invoice_id
            ) cn ON cn.tenant_id = ci.tenant_id AND cn.corrects_invoice_id = ci.id
            WHERE ci.tenant_id = @tenantId
              AND ci.legal_entity_id = @legalEntityId
              AND ci.status IN ('posted', 'partially_paid')
              AND ci.open_amount - COALESCE(cn.credited, 0) > 0
              AND (@cutoff::date IS NULL OR ci.invoice_date <= @cutoff::date)
            ORDER BY ci.due_date, ci.number
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@asOf", asOf),
                new ReportParameter("@cutoff", cutoff),
            ],
            reader => new InvoiceEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Text(5),
                reader.Date(6),
                reader.Date(7),
                string.IsNullOrWhiteSpace(reader.Text(8)) ? currency : reader.Text(8),
                reader.Text(9),
                reader.Integer(10),
                reader.Number(11),
                reader.Number(12)),
            cancellationToken);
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

    private sealed record InvoiceEntry(
        Guid LegalEntityId,
        Guid CustomerInvoiceId,
        Guid CustomerId,
        string CustomerCode,
        string CustomerName,
        string DocumentNumber,
        DateOnly InvoiceDate,
        DateOnly DueDate,
        string Currency,
        string Status,
        int DaysOverdue,
        decimal GrossAmount,
        decimal OpenAmount);
}
