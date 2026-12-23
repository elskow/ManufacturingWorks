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

        var rows = new List<GroupSummaryRow>();

        foreach (var entity in entities)
        {
            var entries = await SummaryAsync(
                database,
                tenantId,
                entity.LegalEntityId,
                cancellationToken);

            foreach (var entry in entries)
            {
                rows.Add(new GroupSummaryRow(
                    entry.LegalEntityId,
                    entry.LegalEntityCode,
                    entry.LegalEntityName,
                    entry.Currency,
                    entry.ActiveItemCount,
                    entry.OpenPurchaseOrderCount,
                    entry.OpenSalesOrderCount,
                    entry.ProductionOrdersInProgress,
                    ReportFormat.Money(entry.InventoryValue, entry.Currency)));
            }
        }

        var ordered = rows
            .OrderBy(row => row.LegalEntityCode, StringComparer.Ordinal)
            .ToList();

        return Results.Ok(new GroupSummaryReport(
            ReportScope.Envelope(tenantId, entities, "Reporting", reportDate, ordered.Count),
            ordered));
    }

    private static async Task<List<SummaryEntry>> SummaryAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT le.id, COALESCE(le.code, ''), COALESCE(le.name, ''), COALESCE(le.base_currency, ''),
                   (SELECT COUNT(*)::int
                    FROM masterdata.items i
                    WHERE i.tenant_id = @tenantId AND i.is_active) AS active_item_count,
                   (SELECT COUNT(*)::int
                    FROM procurement.purchase_orders po
                    WHERE po.tenant_id = @tenantId
                      AND po.legal_entity_id = le.id
                      AND po.status IN ('approved', 'issued', 'partially_received', 'fully_received')) AS open_purchase_order_count,
                   (SELECT COUNT(*)::int
                    FROM sales.sales_orders so
                    WHERE so.tenant_id = @tenantId
                      AND so.legal_entity_id = le.id
                      AND so.status IN ('confirmed', 'partially_reserved', 'reserved', 'partially_delivered', 'delivered', 'partially_invoiced', 'invoiced')) AS open_sales_order_count,
                   (SELECT COUNT(*)::int
                    FROM manufacturing.production_orders mo
                    WHERE mo.tenant_id = @tenantId
                      AND mo.legal_entity_id = le.id
                      AND mo.status IN ('released', 'in_progress', 'on_hold')) AS production_orders_in_progress,
                   (SELECT COALESCE(SUM(sb.value), 0)::numeric
                    FROM inventory.stock_balances sb
                    WHERE sb.tenant_id = @tenantId
                      AND sb.legal_entity_id = le.id
                      AND sb.stock_status NOT IN ('in_transit', 'scrap')) AS inventory_value
            FROM platform.legal_entities le
            WHERE le.tenant_id = @tenantId AND le.id = @legalEntityId
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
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
