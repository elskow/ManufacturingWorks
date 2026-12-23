using System.Security.Claims;
using System.Text;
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
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.AsOfOrFallback(asOf);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new OpenPurchaseOrderReport(
                    ReportScope.Envelope(tenantId, entities, "Procurement", reportDate, 0),
                    reportDate,
                    []),
                scope.RequestedEntityIds);
        }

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

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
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
                supplierId,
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
        Guid? supplierId,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            """
            WITH receipts AS (
                SELECT grl.purchase_order_line_id,
                       SUM(GREATEST(grl.quantity - grl.rejected_quantity, 0)) AS quantity
                FROM procurement.goods_receipt_lines grl
                JOIN procurement.goods_receipts gr
                    ON gr.id = grl.goods_receipt_id AND gr.tenant_id = grl.tenant_id
                WHERE gr.tenant_id = @tenantId
                  AND gr.legal_entity_id = @legalEntityId
                  AND gr.status = 'posted'
                  AND COALESCE(gr.posted_at, gr.received_at) < @asOfExclusive
                  AND grl.quantity > grl.rejected_quantity
                GROUP BY grl.purchase_order_line_id
            ),
            returns AS (
                SELECT prl.purchase_order_line_id, SUM(prl.quantity) AS quantity
                FROM procurement.purchase_return_lines prl
                JOIN procurement.purchase_returns pr
                    ON pr.id = prl.purchase_return_id AND pr.tenant_id = prl.tenant_id
                WHERE pr.tenant_id = @tenantId
                  AND pr.legal_entity_id = @legalEntityId
                  AND pr.status = 'completed'
                  AND COALESCE(pr.posted_at, pr.created_at) < @asOfExclusive
                GROUP BY prl.purchase_order_line_id
            ),
            invoiced AS (
                SELECT pil.purchase_order_line_id, SUM(pil.quantity) AS quantity
                FROM procurement.purchase_order_invoice_lines pil
                JOIN procurement.purchase_orders po2
                    ON po2.id = pil.purchase_order_id AND po2.tenant_id = pil.tenant_id
                WHERE pil.tenant_id = @tenantId
                  AND po2.legal_entity_id = @legalEntityId
                  AND pil.effective_date <= @asOfDate
                GROUP BY pil.purchase_order_line_id
            ),
            computed AS (
                SELECT po.legal_entity_id, po.id AS purchase_order_id, po.document_number,
                       po.status AS current_status, po.supplier_id,
                       COALESCE(bp.code, '') AS supplier_code, COALESCE(bp.name, '') AS supplier_name,
                       pol.id AS purchase_order_line_id, pol.line_number, pol.item_id,
                       COALESCE(i.code, '') AS item_code, COALESCE(i.name, '') AS item_name,
                       COALESCE(NULLIF(pol.uom, ''), i.base_uom_code, '') AS uom,
                       pol.ordered_quantity,
                       GREATEST(COALESCE(rec.quantity, 0) - COALESCE(ret.quantity, 0), 0) AS received_quantity,
                       COALESCE(inv.quantity, 0) AS invoiced_quantity,
                       CASE
                           WHEN pol.cancelled_at IS NOT NULL AND pol.cancelled_at < @asOfExclusive
                               THEN pol.cancelled_quantity ELSE 0
                       END AS cancelled_quantity,
                       CASE
                           WHEN pol.waived_at IS NOT NULL AND pol.waived_at < @asOfExclusive
                               THEN pol.waived_quantity ELSE 0
                       END AS waived_quantity,
                       pol.unit_price, pol.promised_date,
                       COALESCE(NULLIF(po.currency, ''), @entityCurrency) AS currency
                FROM procurement.purchase_order_lines pol
                JOIN procurement.purchase_orders po
                    ON po.id = pol.purchase_order_id AND po.tenant_id = pol.tenant_id
                LEFT JOIN masterdata.business_partners bp
                    ON bp.id = po.supplier_id AND bp.tenant_id = po.tenant_id
                LEFT JOIN masterdata.items i
                    ON i.id = pol.item_id AND i.tenant_id = pol.tenant_id
                LEFT JOIN receipts rec ON rec.purchase_order_line_id = pol.id
                LEFT JOIN returns ret ON ret.purchase_order_line_id = pol.id
                LEFT JOIN invoiced inv ON inv.purchase_order_line_id = pol.id
                WHERE pol.tenant_id = @tenantId
                  AND po.legal_entity_id = @legalEntityId
                  AND po.status IN ('approved', 'issued', 'partially_received', 'fully_received', 'closed')
                  AND (
                      (po.issued_at IS NOT NULL AND po.issued_at < @asOfExclusive)
                      OR (po.issued_at IS NULL AND po.created_at < @asOfExclusive)
                  )
            )
            SELECT legal_entity_id, purchase_order_id, document_number,
                   CASE
                       WHEN received_quantity = 0 AND cancelled_quantity > 0 THEN 'cancelled'
                       WHEN received_quantity > 0 THEN 'partially_received'
                       ELSE 'issued'
                   END AS status,
                   supplier_id, supplier_code, supplier_name, purchase_order_line_id, line_number,
                   item_id, item_code, item_name, uom, ordered_quantity, received_quantity,
                   invoiced_quantity, cancelled_quantity, waived_quantity, unit_price,
                   promised_date, currency
            FROM computed
            WHERE ordered_quantity - received_quantity - cancelled_quantity - waived_quantity > 0
            """);

        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@entityCurrency", entityCurrency),
            new("@asOfDate", asOfDate),
            new("@asOfExclusive", asOfExclusive),
        };
        sql.AppendLine();

        if (supplierId is { } supplier)
        {
            sql.AppendLine("  AND supplier_id = @supplierId");
            parameters.Add(new ReportParameter("@supplierId", supplier));
        }

        sql.AppendLine("ORDER BY document_number, line_number");

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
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
