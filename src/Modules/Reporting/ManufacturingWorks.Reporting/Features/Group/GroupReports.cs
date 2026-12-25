using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class GroupReports
{
    internal static async Task<IResult> GroupSummary(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var reportDate = entities.Count > 0
            ? ReportTime.Today(entities[0].TimeZone)
            : ReportTime.Today("UTC");

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                new GroupSummaryReport(
                    ReportScope.Envelope(tenantId, entities, "Reporting", reportDate, 0),
                    []),
                scope.RequestedEntityIds);
        }

        var entries = entities.Count == 0
            ? []
            : await SummaryAsync(
                database,
                tenantId,
                entities.Select(entity => entity.LegalEntityId).ToArray(),
                cancellationToken);

        var ordered = entries
            .Select(entry => new GroupSummaryRow(
                entry.LegalEntityId,
                entry.LegalEntityCode,
                entry.LegalEntityName,
                entry.Currency,
                entry.ActiveItemCount,
                entry.OpenPurchaseOrderCount,
                entry.OpenSalesOrderCount,
                entry.ProductionOrdersInProgress,
                ReportFormat.Money(entry.InventoryValue, entry.Currency)))
            .OrderBy(row => row.LegalEntityCode, StringComparer.Ordinal)
            .ToList();

        return Results.Ok(new GroupSummaryReport(
            ReportScope.Envelope(tenantId, entities, "Reporting", reportDate, ordered.Count),
            ordered));
    }

    private static async Task<List<SummaryEntry>> SummaryAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid[] legalEntityIds,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            WITH active_items AS (
                SELECT COUNT(*)::int AS cnt
                FROM masterdata.items i
                WHERE i.tenant_id = @tenantId AND i.is_active
            ),
            open_pos AS (
                SELECT po.legal_entity_id, COUNT(*)::int AS cnt
                FROM procurement.purchase_orders po
                WHERE po.tenant_id = @tenantId
                  AND po.legal_entity_id = ANY(@legalEntityIds)
                  AND po.status IN ('approved', 'issued', 'partially_received', 'fully_received')
                GROUP BY po.legal_entity_id
            ),
            open_sos AS (
                SELECT so.legal_entity_id, COUNT(*)::int AS cnt
                FROM sales.sales_orders so
                WHERE so.tenant_id = @tenantId
                  AND so.legal_entity_id = ANY(@legalEntityIds)
                  AND so.status IN ('confirmed', 'partially_reserved', 'reserved', 'partially_delivered', 'delivered', 'partially_invoiced', 'invoiced')
                GROUP BY so.legal_entity_id
            ),
            in_progress_mos AS (
                SELECT mo.legal_entity_id, COUNT(*)::int AS cnt
                FROM manufacturing.production_orders mo
                WHERE mo.tenant_id = @tenantId
                  AND mo.legal_entity_id = ANY(@legalEntityIds)
                  AND mo.status IN ('released', 'in_progress', 'on_hold')
                GROUP BY mo.legal_entity_id
            ),
            inventory_values AS (
                SELECT sb.legal_entity_id, COALESCE(SUM(sb.value), 0)::numeric AS total_value
                FROM inventory.stock_balances sb
                WHERE sb.tenant_id = @tenantId
                  AND sb.legal_entity_id = ANY(@legalEntityIds)
                  AND sb.stock_status NOT IN ('in_transit', 'scrap')
                GROUP BY sb.legal_entity_id
            )
            SELECT le.id,
                   COALESCE(le.code, ''),
                   COALESCE(le.name, ''),
                   COALESCE(le.base_currency, ''),
                   (SELECT cnt FROM active_items) AS active_item_count,
                   COALESCE(po.cnt, 0) AS open_purchase_order_count,
                   COALESCE(so.cnt, 0) AS open_sales_order_count,
                   COALESCE(mo.cnt, 0) AS production_orders_in_progress,
                   COALESCE(iv.total_value, 0)::numeric AS inventory_value
            FROM platform.legal_entities le
            LEFT JOIN open_pos po ON po.legal_entity_id = le.id
            LEFT JOIN open_sos so ON so.legal_entity_id = le.id
            LEFT JOIN in_progress_mos mo ON mo.legal_entity_id = le.id
            LEFT JOIN inventory_values iv ON iv.legal_entity_id = le.id
            WHERE le.tenant_id = @tenantId
              AND le.id = ANY(@legalEntityIds)
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityIds", legalEntityIds)
            ],
            reader => new SummaryEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Integer(4),
                reader.Integer(5),
                reader.Integer(6),
                reader.Integer(7),
                reader.Number(8)),
            cancellationToken);
    }

    private sealed record SummaryEntry(
        Guid LegalEntityId,
        string LegalEntityCode,
        string LegalEntityName,
        string Currency,
        int ActiveItemCount,
        int OpenPurchaseOrderCount,
        int OpenSalesOrderCount,
        int ProductionOrdersInProgress,
        decimal InventoryValue);
}
