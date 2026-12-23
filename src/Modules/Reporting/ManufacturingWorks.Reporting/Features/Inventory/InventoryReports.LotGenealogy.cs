using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class InventoryReports
{
    internal static async Task<IResult> LotGenealogy(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? lotId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        IReadOnlyList<LegalEntitySnapshot> entities = scope.Entity is null ? [] : [scope.Entity];
        var tenantId = session.RequiredTenantId;

        if (scope.Forbidden || scope.Entity is null)
        {
            return ReportFailures.ScopeForbidden(
                new LotGenealogyReport(
                    ReportScope.Envelope(tenantId, entities, "Inventory", ReportScope.AsOfOrFallback(asOf), 0),
                    null,
                    [],
                    [],
                    false,
                    0,
                    false,
                    20),
                [scope.RequestedEntityId]);
        }

        if (lotId is null || lotId.Value == Guid.Empty)
        {
            throw ReportScope.InvalidFilter("lotId", "lotId is required.");
        }

        var entity = scope.Entity;
        var reportDate = ReportScope.AsOf(asOf, entity.TimeZone);
        var (_, toInstant) = ReportTime.UtcDay(reportDate, entity.TimeZone);

        var lot = await LotAsync(database, tenantId, entity.LegalEntityId, lotId.Value, toInstant, cancellationToken);

        if (lot is null || lot.CreatedAt >= toInstant)
        {
            throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The lot is outside the session tenant and legal entity.");
        }

        var parents = await GenealogyAsync(
            database,
            tenantId,
            entity.LegalEntityId,
            lotId.Value,
            true,
            toInstant,
            cancellationToken);
        var children = await GenealogyAsync(
            database,
            tenantId,
            entity.LegalEntityId,
            lotId.Value,
            false,
            toInstant,
            cancellationToken);
        var maxDepth = parents.Concat(children).Select(link => link.Depth).DefaultIfEmpty(0).Max();
        var truncated = maxDepth >= 20;
        var cycleDetected = await GenealogyCycleAsync(
                                 database,
                                 tenantId,
                                 entity.LegalEntityId,
                                 lotId.Value,
                                 true,
                                 toInstant,
                                 cancellationToken)
                             || await GenealogyCycleAsync(
                                 database,
                                 tenantId,
                                 entity.LegalEntityId,
                                 lotId.Value,
                                 false,
                                 toInstant,
                                 cancellationToken);

        return Results.Ok(new LotGenealogyReport(
            ReportScope.Envelope(
                tenantId,
                entities,
                "Inventory",
                reportDate,
                parents.Count + children.Count),
            new LotGenealogyLot(
                lot.LotId,
                lot.Code,
                lot.ItemId,
                lot.ItemCode,
                lot.ItemName,
                lot.CreatedAt,
                lot.ExpiresAt,
                ReportFormat.Quantity(lot.Quantity, lot.Uom),
                lot.StockStatus,
                lot.SourceModule,
                lot.SourceType,
                lot.SourceId),
            parents,
            children,
            truncated,
            maxDepth,
            cycleDetected,
            20));
    }

    private static async Task<bool> GenealogyCycleAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid lotId,
        bool backward,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        var sql = backward
            ? """
              WITH RECURSIVE walk AS (
                  SELECT g.input_lot_id AS lot_id, 1 AS depth,
                         ARRAY[g.output_lot_id, g.input_lot_id] AS path,
                         (g.input_lot_id = g.output_lot_id) AS cycle
                  FROM inventory.lot_genealogy g
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.output_lot_id = @lotId
                    AND g.created_at < @toInstant
                  UNION ALL
                  SELECT g.input_lot_id, w.depth + 1, w.path || g.input_lot_id,
                         (g.input_lot_id = ANY(w.path))
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.output_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.created_at < @toInstant
                    AND w.depth < 20
                    AND NOT w.cycle
              )
              SELECT EXISTS (SELECT 1 FROM walk WHERE cycle)
              """
            : """
              WITH RECURSIVE walk AS (
                  SELECT g.output_lot_id AS lot_id, 1 AS depth,
                         ARRAY[g.input_lot_id, g.output_lot_id] AS path,
                         (g.output_lot_id = g.input_lot_id) AS cycle
                  FROM inventory.lot_genealogy g
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.input_lot_id = @lotId
                    AND g.created_at < @toInstant
                  UNION ALL
                  SELECT g.output_lot_id, w.depth + 1, w.path || g.output_lot_id,
                         (g.output_lot_id = ANY(w.path))
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.input_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.created_at < @toInstant
                    AND w.depth < 20
                    AND NOT w.cycle
              )
              SELECT EXISTS (SELECT 1 FROM walk WHERE cycle)
              """;

        return await ReportingQuery.ExistsAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@lotId", lotId),
                new ReportParameter("@toInstant", toInstant),
            ],
            cancellationToken);
    }

}
