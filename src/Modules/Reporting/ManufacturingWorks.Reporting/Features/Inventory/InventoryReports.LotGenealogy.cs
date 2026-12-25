using System.Security.Claims;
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

    private static async Task<LotEntry?> LotAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid lotId,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT l.id, l.code, l.item_id, COALESCE(i.code, ''), COALESCE(i.name, ''),
                   l.created_at, l.expires_at,
                   COALESCE((SELECT SUM(e.quantity) FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)), 0),
                   COALESCE(i.base_uom_code, ''),
                   COALESCE((SELECT e.stock_status FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at DESC, e.id DESC LIMIT 1), ''),
                   COALESCE((SELECT e.source_module FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at, e.id LIMIT 1), ''),
                   COALESCE((SELECT e.source_type FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at, e.id LIMIT 1), ''),
                   COALESCE((SELECT e.source_id FROM inventory.stock_ledger_entries e
                             WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                               AND e.lot_id = l.id AND e.posted_at < @toInstant
                               AND e.reversal_of_entry_id IS NULL
                               AND NOT EXISTS (SELECT 1 FROM inventory.stock_ledger_entries rv
                                               WHERE rv.tenant_id = e.tenant_id AND rv.reversal_of_entry_id = e.id)
                             ORDER BY e.posted_at, e.id LIMIT 1), '00000000-0000-0000-0000-000000000000'::uuid)
            FROM inventory.lots l
            LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = l.tenant_id
            WHERE l.tenant_id = @tenantId
              AND l.id = @lotId
              AND (
                  EXISTS (SELECT 1 FROM inventory.stock_ledger_entries e
                          WHERE e.tenant_id = l.tenant_id AND e.legal_entity_id = @legalEntityId
                            AND e.lot_id = l.id AND e.posted_at < @toInstant)
                  OR EXISTS (SELECT 1 FROM inventory.lot_genealogy g
                             WHERE g.tenant_id = l.tenant_id AND g.legal_entity_id = @legalEntityId
                               AND (g.input_lot_id = l.id OR g.output_lot_id = l.id)
                               AND g.created_at < @toInstant))
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@lotId", lotId),
                new ReportParameter("@toInstant", toInstant)
            ],
            reader => new LotEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Timestamp(5),
                reader.OptionalTimestamp(6),
                reader.Number(7),
                reader.Text(8),
                reader.Text(9),
                reader.Text(10),
                reader.Text(11),
                reader.Identifier(12)),
            cancellationToken);

        return rows.Count == 0 ? null : rows[0];
    }

    private static async Task<List<LotGenealogyLink>> GenealogyAsync(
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
                  SELECT g.input_lot_id AS lot_id, 1 AS depth, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, ARRAY[g.output_lot_id, g.input_lot_id] AS path
                  FROM inventory.lot_genealogy g
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.output_lot_id = @lotId
                    AND g.created_at < @toInstant
                  UNION ALL
                  SELECT g.input_lot_id, w.depth + 1, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, w.path || g.input_lot_id
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.output_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.created_at < @toInstant
                    AND w.depth < 20
                    AND NOT (g.input_lot_id = ANY(w.path))
              )
              SELECT DISTINCT ON (w.lot_id)
                     w.lot_id, COALESCE(l.code, ''), COALESCE(l.item_id, '00000000-0000-0000-0000-000000000000'::uuid),
                     COALESCE(i.code, ''), COALESCE(i.name, ''), w.depth, w.quantity, w.uom,
                     w.source_module, w.source_type, w.source_id, w.production_order_id, w.created_at
              FROM walk w
              JOIN inventory.lots l ON l.id = w.lot_id AND l.tenant_id = @tenantId
              LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = @tenantId
              ORDER BY w.lot_id, w.depth
              """
            : """
              WITH RECURSIVE walk AS (
                  SELECT g.output_lot_id AS lot_id, 1 AS depth, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, ARRAY[g.input_lot_id, g.output_lot_id] AS path
                  FROM inventory.lot_genealogy g
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.input_lot_id = @lotId
                    AND g.created_at < @toInstant
                  UNION ALL
                  SELECT g.output_lot_id, w.depth + 1, g.quantity, g.uom,
                         g.source_module, g.source_type, g.source_id, g.production_order_id,
                         g.created_at, w.path || g.output_lot_id
                  FROM inventory.lot_genealogy g
                  JOIN walk w ON w.lot_id = g.input_lot_id
                  WHERE g.tenant_id = @tenantId
                    AND g.legal_entity_id = @legalEntityId
                    AND g.created_at < @toInstant
                    AND w.depth < 20
                    AND NOT (g.output_lot_id = ANY(w.path))
              )
              SELECT DISTINCT ON (w.lot_id)
                     w.lot_id, COALESCE(l.code, ''), COALESCE(l.item_id, '00000000-0000-0000-0000-000000000000'::uuid),
                     COALESCE(i.code, ''), COALESCE(i.name, ''), w.depth, w.quantity, w.uom,
                     w.source_module, w.source_type, w.source_id, w.production_order_id, w.created_at
              FROM walk w
              JOIN inventory.lots l ON l.id = w.lot_id AND l.tenant_id = @tenantId
              LEFT JOIN masterdata.items i ON i.id = l.item_id AND i.tenant_id = @tenantId
              ORDER BY w.lot_id, w.depth
              """;

        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@lotId", lotId),
                new ReportParameter("@toInstant", toInstant)
            ],
            reader => new GenealogyEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Text(3),
                reader.Text(4),
                reader.Integer(5),
                reader.Number(6),
                reader.Text(7),
                reader.Text(8),
                reader.Text(9),
                reader.Identifier(10),
                reader.OptionalIdentifier(11),
                reader.Timestamp(12)),
            cancellationToken);

        return rows
            .OrderBy(row => row.Depth)
            .ThenBy(row => row.LotCode, StringComparer.Ordinal)
            .Select(row => new LotGenealogyLink(
                backward ? "parent" : "child",
                row.Depth,
                row.LotId,
                row.LotCode,
                row.ItemId,
                row.ItemCode,
                row.ItemName,
                ReportFormat.Quantity(row.Quantity, row.Uom),
                row.SourceModule,
                row.SourceType,
                row.SourceId,
                row.ProductionOrderId,
                row.CreatedAt))
            .ToList();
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
                new ReportParameter("@toInstant", toInstant)
            ],
            cancellationToken);
    }

    private sealed record LotEntry(
        Guid LotId,
        string Code,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        DateTimeOffset CreatedAt,
        DateTimeOffset? ExpiresAt,
        decimal Quantity,
        string Uom,
        string StockStatus,
        string SourceModule,
        string SourceType,
        Guid SourceId);

    private sealed record GenealogyEntry(
        Guid LotId,
        string LotCode,
        Guid ItemId,
        string ItemCode,
        string ItemName,
        int Depth,
        decimal Quantity,
        string Uom,
        string SourceModule,
        string SourceType,
        Guid SourceId,
        Guid? ProductionOrderId,
        DateTimeOffset CreatedAt);
}
