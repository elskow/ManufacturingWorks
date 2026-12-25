using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal sealed record WorkspaceEntitySummaryRow(
    Guid LegalEntityId,
    string LegalEntityCode,
    int StockBalanceCount,
    int PendingInspectionsCount,
    IReadOnlyDictionary<string, int> SalesOrdersByStatus,
    IReadOnlyDictionary<string, int> PurchaseOrdersByStatus,
    IReadOnlyDictionary<string, int> ProductionOrdersByStatus);

internal sealed record WorkspaceSummaryReportView(
    ReportEnvelope Envelope,
    IReadOnlyList<WorkspaceEntitySummaryRow> Rows);

internal static class WorkspaceSummaryReport
{
    private static readonly IReadOnlyDictionary<string, int> EmptyStatusCounts =
        new Dictionary<string, int>(StringComparer.Ordinal);

    internal static async Task<IResult> Handle(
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
            return ReportFailures.ScopeForbidden(
                new WorkspaceSummaryReportView(
                    ReportScope.Envelope(tenantId, entities, "Reporting", reportDate, 0),
                    []),
                scope.RequestedEntityIds);

        if (entities.Count == 0)
            return Results.Ok(new WorkspaceSummaryReportView(
                ReportScope.Envelope(tenantId, entities, "Reporting", reportDate, 0),
                []));

        var entityIds = entities.Select(entity => entity.LegalEntityId).ToArray();
        var codes = await EntityCodesAsync(database, tenantId, entityIds, cancellationToken);
        var stockCounts = await CountByEntityAsync(
            database,
            tenantId,
            entityIds,
            """
            SELECT legal_entity_id, COUNT(*)::int
            FROM inventory.stock_balances
            WHERE tenant_id = @tenantId
              AND legal_entity_id = ANY(@legalEntityIds)
            GROUP BY legal_entity_id
            """,
            cancellationToken);
        var pendingInspections = await CountByEntityAsync(
            database,
            tenantId,
            entityIds,
            """
            SELECT legal_entity_id, COUNT(*)::int
            FROM quality.inspections
            WHERE tenant_id = @tenantId
              AND legal_entity_id = ANY(@legalEntityIds)
              AND status IN ('pending', 'in_progress')
            GROUP BY legal_entity_id
            """,
            cancellationToken);
        var salesOrders = await CountByStatusAsync(
            database,
            tenantId,
            entityIds,
            """
            SELECT legal_entity_id, status, COUNT(*)::int
            FROM sales.sales_orders
            WHERE tenant_id = @tenantId
              AND legal_entity_id = ANY(@legalEntityIds)
            GROUP BY legal_entity_id, status
            """,
            cancellationToken);
        var purchaseOrders = await CountByStatusAsync(
            database,
            tenantId,
            entityIds,
            """
            SELECT legal_entity_id, status, COUNT(*)::int
            FROM procurement.purchase_orders
            WHERE tenant_id = @tenantId
              AND legal_entity_id = ANY(@legalEntityIds)
            GROUP BY legal_entity_id, status
            """,
            cancellationToken);
        var productionOrders = await CountByStatusAsync(
            database,
            tenantId,
            entityIds,
            """
            SELECT legal_entity_id, status, COUNT(*)::int
            FROM manufacturing.production_orders
            WHERE tenant_id = @tenantId
              AND legal_entity_id = ANY(@legalEntityIds)
            GROUP BY legal_entity_id, status
            """,
            cancellationToken);

        var rows = entities
            .Select(entity => new WorkspaceEntitySummaryRow(
                entity.LegalEntityId,
                codes.GetValueOrDefault(entity.LegalEntityId) ?? "",
                stockCounts.GetValueOrDefault(entity.LegalEntityId),
                pendingInspections.GetValueOrDefault(entity.LegalEntityId),
                salesOrders.GetValueOrDefault(entity.LegalEntityId) ?? EmptyStatusCounts,
                purchaseOrders.GetValueOrDefault(entity.LegalEntityId) ?? EmptyStatusCounts,
                productionOrders.GetValueOrDefault(entity.LegalEntityId) ?? EmptyStatusCounts))
            .OrderBy(row => row.LegalEntityCode, StringComparer.Ordinal)
            .ToList();

        return Results.Ok(new WorkspaceSummaryReportView(
            ReportScope.Envelope(tenantId, entities, "Reporting", reportDate, rows.Count),
            rows));
    }

    private static async Task<Dictionary<Guid, string>> EntityCodesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid[] legalEntityIds,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT id, COALESCE(code, '')
            FROM platform.legal_entities
            WHERE tenant_id = @tenantId
              AND id = ANY(@legalEntityIds)
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            Parameters(tenantId, legalEntityIds),
            reader => new EntityCodeRow(reader.Identifier(0), reader.Text(1)),
            cancellationToken);

        return rows.ToDictionary(row => row.LegalEntityId, row => row.Code);
    }

    private static async Task<Dictionary<Guid, int>> CountByEntityAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid[] legalEntityIds,
        string sql,
        CancellationToken cancellationToken)
    {
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            Parameters(tenantId, legalEntityIds),
            reader => new EntityCountRow(reader.Identifier(0), reader.Integer(1)),
            cancellationToken);

        return rows.ToDictionary(row => row.LegalEntityId, row => row.Count);
    }

    private static async Task<Dictionary<Guid, IReadOnlyDictionary<string, int>>> CountByStatusAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid[] legalEntityIds,
        string sql,
        CancellationToken cancellationToken)
    {
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            Parameters(tenantId, legalEntityIds),
            reader => new StatusCountRow(reader.Identifier(0), reader.Text(1), reader.Integer(2)),
            cancellationToken);

        return rows
            .GroupBy(row => row.LegalEntityId)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyDictionary<string, int>)group
                    .OrderBy(row => row.Status, StringComparer.Ordinal)
                    .ToDictionary(row => row.Status, row => row.Count, StringComparer.Ordinal));
    }

    private static ReportParameter[] Parameters(Guid tenantId, Guid[] legalEntityIds)
    {
        return
        [
            new ReportParameter("@tenantId", tenantId),
            new ReportParameter("@legalEntityIds", legalEntityIds)
        ];
    }

    private sealed record EntityCodeRow(Guid LegalEntityId, string Code);

    private sealed record EntityCountRow(Guid LegalEntityId, int Count);

    private sealed record StatusCountRow(Guid LegalEntityId, string Status, int Count);
}
