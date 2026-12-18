using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class ProcurementReports
{
    internal static async Task<IResult> OpenPurchaseOrders(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.RetainedFrom;

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
        }

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new OpenPurchaseOrderReport(
                    ReportScope.Envelope(tenantId, entities, "Procurement", reportDate, 0),
                    reportDate,
                    []),
                entities.Select(entity => entity.LegalEntityId).ToList());
        }

        var entries = new List<OpenOrderEntry>();

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            var (_, asOfExclusive) = ReportTime.UtcDay(entityDate, entity.TimeZone);
            var rows = await OpenLinesAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                entity.BaseCurrency,
                entityDate,
                asOfExclusive,
                cancellationToken);

            entries.AddRange(rows.Select(row => row with { AsOfDate = entityDate }));
        }

        var orderedRows = entries
            .OrderBy(entry => entry.DocumentNumber, StringComparer.Ordinal)
            .ThenBy(entry => entry.LineNumber)
            .Select(entry =>
            {
                var openQuantity = Amounts.RoundQuantity(
                    entry.OrderedQuantity - entry.ReceivedQuantity - entry.CancelledQuantity - entry.WaivedQuantity);
                var openValue = Amounts.RoundMoney(openQuantity * entry.UnitPrice);
                var daysOverdue = entry.PromisedDate < entry.AsOfDate
                    ? entry.AsOfDate.DayNumber - entry.PromisedDate.DayNumber
                    : 0;
                var state = entry.PromisedDate < entry.AsOfDate
                    ? "overdue"
                    : entry.PromisedDate == entry.AsOfDate
                        ? "due_today"
                        : "open";

                return new OpenPurchaseOrderRow(
                    entry.LegalEntityId,
                    entry.PurchaseOrderId,
                    entry.DocumentNumber,
                    entry.Status,
                    entry.SupplierId,
                    entry.SupplierCode,
                    entry.SupplierName,
                    entry.PurchaseOrderLineId,
                    entry.LineNumber,
                    entry.ItemId,
                    entry.ItemCode,
                    entry.ItemName,
                    entry.Uom,
                    ReportFormat.Quantity(entry.OrderedQuantity, entry.Uom),
                    ReportFormat.Quantity(entry.ReceivedQuantity, entry.Uom),
                    ReportFormat.Quantity(entry.InvoicedQuantity, entry.Uom),
                    ReportFormat.Quantity(openQuantity, entry.Uom),
                    ReportFormat.Money(entry.UnitPrice, entry.Currency),
                    ReportFormat.Money(openValue, entry.Currency),
                    entry.PromisedDate,
                    daysOverdue,
                    state);
            })
            .ToList();

        return Results.Ok(new OpenPurchaseOrderReport(
            ReportScope.Envelope(tenantId, entities, "Procurement", reportDate, orderedRows.Count),
            reportDate,
            orderedRows));
    }

    private static async Task<List<OpenOrderEntry>> OpenLinesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string entityCurrency,
        DateOnly asOfDate,
        DateTimeOffset asOfExclusive,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT po.legal_entity_id, po.id, po.document_number, po.status, po.supplier_id,
                   COALESCE(bp.code, ''), COALESCE(bp.name, ''),
                   pol.id, pol.line_number, pol.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   COALESCE(NULLIF(pol.uom, ''), i.base_uom_code, ''),
                   pol.ordered_quantity, pol.received_quantity, pol.invoiced_quantity,
                   pol.cancelled_quantity, pol.waived_quantity, pol.unit_price, pol.promised_date,
                   COALESCE(NULLIF(po.currency, ''), @entityCurrency)
            FROM procurement.purchase_order_lines pol
            JOIN procurement.purchase_orders po
                ON po.id = pol.purchase_order_id AND po.tenant_id = pol.tenant_id
            LEFT JOIN masterdata.business_partners bp
                ON bp.id = po.supplier_id AND bp.tenant_id = po.tenant_id
            LEFT JOIN masterdata.items i
                ON i.id = pol.item_id AND i.tenant_id = pol.tenant_id
            WHERE pol.tenant_id = @tenantId
              AND po.legal_entity_id = @legalEntityId
              AND po.status IN ('approved', 'issued', 'partially_received', 'fully_received')
              AND COALESCE(po.issued_at, po.created_at) < @asOfExclusive
              AND pol.ordered_quantity - pol.received_quantity - pol.cancelled_quantity - pol.waived_quantity > 0
            ORDER BY po.document_number, pol.line_number
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@entityCurrency", entityCurrency),
                new ReportParameter("@asOfExclusive", asOfExclusive),
            ],
            reader => new OpenOrderEntry(
                reader.Identifier(0),
                reader.Identifier(1),
                reader.Text(2),
                reader.Text(3),
                reader.Identifier(4),
                reader.Text(5),
                reader.Text(6),
                reader.Identifier(7),
                reader.Integer(8),
                reader.Identifier(9),
                reader.Text(10),
                reader.Text(11),
                reader.Text(12),
                reader.Number(13),
                reader.Number(14),
                reader.Number(15),
                reader.Number(16),
                reader.Number(17),
                reader.Number(18),
                reader.Date(19),
                reader.Text(20),
                asOfDate),
            cancellationToken);
    }

    private sealed record OpenOrderEntry(
        Guid LegalEntityId,
        Guid PurchaseOrderId,
        string DocumentNumber,
        string Status,
        Guid SupplierId,
        string SupplierCode,
        string SupplierName,
        Guid PurchaseOrderLineId,
        int LineNumber,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        decimal OrderedQuantity,
        decimal ReceivedQuantity,
        decimal InvoicedQuantity,
        decimal CancelledQuantity,
        decimal WaivedQuantity,
        decimal UnitPrice,
        DateOnly PromisedDate,
        string Currency,
        DateOnly AsOfDate);
}
