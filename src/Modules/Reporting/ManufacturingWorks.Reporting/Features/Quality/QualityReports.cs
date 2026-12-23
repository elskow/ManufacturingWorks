using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class QualityReports
{
    internal static async Task<IResult> QualityMetrics(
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
                new QualityMetricsReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Quality",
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
        var entries = new Dictionary<(Guid ItemId, string UomKey), QualityEntry>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await InspectionsAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         cancellationToken))
            {
                var key = EntryKey(row.ItemId, row.Uom);
                var entry = GetOrCreate(entries, key, row.ItemId, row.ItemCode, row.ItemName, row.Uom);
                entries[key] = entry with
                {
                    InspectionCount = entry.InspectionCount + row.InspectionCount,
                    PassedInspectionCount = entry.PassedInspectionCount + row.PassedInspectionCount,
                    FailedInspectionCount = entry.FailedInspectionCount + row.FailedInspectionCount,
                    OpenInspectionCount = entry.OpenInspectionCount + row.OpenInspectionCount,
                };
            }

            foreach (var row in await NonconformancesAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         cancellationToken))
            {
                var key = EntryKey(row.ItemId, row.Uom);
                var entry = GetOrCreate(entries, key, row.ItemId, row.ItemCode, row.ItemName, row.Uom);
                entries[key] = entry with
                {
                    NonconformanceCount = entry.NonconformanceCount + row.NonconformanceCount,
                    OpenNonconformanceCount = entry.OpenNonconformanceCount + row.OpenNonconformanceCount,
                    AffectedQuantity = Amounts.RoundQuantity(entry.AffectedQuantity + row.AffectedQuantity),
                    RemainingQuantity = Amounts.RoundQuantity(entry.RemainingQuantity + row.RemainingQuantity),
                };
            }

            foreach (var row in await CorrectiveActionsAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         toDate,
                         cancellationToken))
            {
                if (row.CorrectiveActionCount == 0
                    && row.OpenCorrectiveActionCount == 0
                    && row.OverdueCorrectiveActionCount == 0)
                {
                    continue;
                }

                var key = EntryKey(row.ItemId, row.Uom);
                var entry = GetOrCreate(entries, key, row.ItemId, row.ItemCode, row.ItemName, row.Uom);
                entries[key] = entry with
                {
                    CorrectiveActionCount = entry.CorrectiveActionCount + row.CorrectiveActionCount,
                    OpenCorrectiveActionCount = entry.OpenCorrectiveActionCount + row.OpenCorrectiveActionCount,
                    OverdueCorrectiveActionCount = entry.OverdueCorrectiveActionCount + row.OverdueCorrectiveActionCount,
                };
            }
        }

        var rows = entries.Values
            .OrderBy(entry => entry.ItemCode, StringComparer.Ordinal)
            .ThenBy(entry => entry.ItemId)
            .ThenBy(entry => entry.Uom, StringComparer.Ordinal)
            .Select(entry =>
            {
                var completed = entry.PassedInspectionCount + entry.FailedInspectionCount;
                var passRate = completed == 0
                    ? (decimal?)null
                    : ReportFormat.RoundPercent(entry.PassedInspectionCount * 100m / completed);
                var uom = entry.Uom.Length == 0 ? "" : entry.Uom;

                return new QualityMetricRow(
                    entry.ItemId,
                    entry.ItemCode,
                    entry.ItemName,
                    uom,
                    entry.InspectionCount,
                    entry.PassedInspectionCount,
                    entry.FailedInspectionCount,
                    entry.OpenInspectionCount,
                    passRate,
                    entry.NonconformanceCount,
                    entry.OpenNonconformanceCount,
                    ReportFormat.Quantity(entry.AffectedQuantity, uom),
                    ReportFormat.Quantity(entry.RemainingQuantity, uom),
                    entry.CorrectiveActionCount,
                    entry.OpenCorrectiveActionCount,
                    entry.OverdueCorrectiveActionCount);
            })
            .ToList();

        return Results.Ok(new QualityMetricsReport(
            ReportScope.Envelope(tenantId, entities, "Quality", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    private static async Task<List<InspectionEntry>> InspectionsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT i.item_id, COALESCE(mi.code, ''), COALESCE(mi.name, ''), COALESCE(mi.base_uom_code, ''),
                   COUNT(*)::int,
                   COUNT(*) FILTER (WHERE i.status = 'passed' AND i.completed_at < @toInstant)::int,
                   COUNT(*) FILTER (WHERE i.status = 'failed' AND i.completed_at < @toInstant)::int,
                   COUNT(*) FILTER (WHERE i.completed_at IS NULL OR i.completed_at >= @toInstant)::int
            FROM quality.inspections i
            LEFT JOIN masterdata.items mi ON mi.id = i.item_id AND mi.tenant_id = i.tenant_id
            WHERE i.tenant_id = @tenantId
              AND i.legal_entity_id = @legalEntityId
              AND i.opened_at >= @fromInstant
              AND i.opened_at < @toInstant
            GROUP BY i.item_id, mi.code, mi.name, mi.base_uom_code
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@fromInstant", fromInstant),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new InspectionEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Integer(4),
                reader.Integer(5),
                reader.Integer(6),
                reader.Integer(7)),
            cancellationToken);
    }

    private static async Task<List<NonconformanceEntry>> NonconformancesAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            WITH prepared AS (
                SELECT nc.id, nc.tenant_id, nc.item_id,
                       COALESCE(mi.code, '') AS item_code,
                       COALESCE(mi.name, '') AS item_name,
                       BTRIM(COALESCE(nc.uom, '')) AS raw_uom,
                       nc.quantity_affected,
                       nc.status,
                       nc.closed_at,
                       CASE
                           WHEN uc.id IS NOT NULL
                             AND uc.factor <> 0
                             AND BTRIM(COALESCE(mi.base_uom_code, '')) <> ''
                               THEN uc.factor
                           ELSE NULL
                       END AS conversion_factor,
                       CASE
                           WHEN uc.id IS NOT NULL
                             AND uc.factor <> 0
                             AND BTRIM(COALESCE(mi.base_uom_code, '')) <> ''
                               THEN BTRIM(mi.base_uom_code)
                           WHEN UPPER(BTRIM(COALESCE(nc.uom, ''))) = UPPER(BTRIM(COALESCE(mi.base_uom_code, '')))
                               THEN COALESCE(NULLIF(BTRIM(mi.base_uom_code), ''), BTRIM(COALESCE(nc.uom, '')))
                           WHEN BTRIM(COALESCE(nc.uom, '')) = ''
                               THEN BTRIM(COALESCE(mi.base_uom_code, ''))
                           ELSE BTRIM(COALESCE(nc.uom, ''))
                       END AS resolved_uom
                FROM quality.nonconformances nc
                LEFT JOIN masterdata.items mi
                    ON mi.id = nc.item_id AND mi.tenant_id = nc.tenant_id
                LEFT JOIN masterdata.item_uom_conversions uc
                    ON uc.tenant_id = nc.tenant_id
                   AND uc.item_id = nc.item_id
                   AND UPPER(BTRIM(uc.uom_code)) = UPPER(BTRIM(COALESCE(nc.uom, '')))
                   AND BTRIM(COALESCE(nc.uom, '')) <> ''
                   AND UPPER(BTRIM(COALESCE(nc.uom, ''))) <> UPPER(BTRIM(COALESCE(mi.base_uom_code, '')))
                WHERE nc.tenant_id = @tenantId
                  AND nc.legal_entity_id = @legalEntityId
                  AND nc.voided_at IS NULL
                  AND nc.detected_at >= @fromInstant
                  AND nc.detected_at < @toInstant
            ),
            disposed AS (
                SELECT d.nonconformance_id, d.tenant_id, SUM(d.quantity) AS quantity
                FROM quality.dispositions d
                JOIN quality.nonconformances nc
                    ON nc.id = d.nonconformance_id AND nc.tenant_id = d.tenant_id
                WHERE d.tenant_id = @tenantId
                  AND nc.legal_entity_id = @legalEntityId
                  AND nc.detected_at >= @fromInstant
                  AND nc.detected_at < @toInstant
                  AND nc.voided_at IS NULL
                  AND d.decided_at < @toInstant
                  AND d.reversed_at IS NULL
                  AND d.reversal_of_disposition_id IS NULL
                  AND d.decision <> 'reverse_release'
                GROUP BY d.nonconformance_id, d.tenant_id
            )
            SELECT p.item_id, p.item_code, p.item_name, p.resolved_uom,
                   COUNT(*)::int,
                   COUNT(*) FILTER (WHERE p.closed_at IS NULL OR p.closed_at >= @toInstant)::int,
                   ROUND(COALESCE(SUM(
                       CASE
                           WHEN p.conversion_factor IS NULL THEN p.quantity_affected
                           ELSE p.quantity_affected / p.conversion_factor
                       END), 0), 6),
                   ROUND(COALESCE(SUM(
                       CASE
                           WHEN p.status = 'closed'
                             AND p.closed_at IS NOT NULL
                             AND p.closed_at < @toInstant
                               THEN 0
                           ELSE CASE
                               WHEN p.conversion_factor IS NULL
                                   THEN GREATEST(p.quantity_affected - COALESCE(dp.quantity, 0), 0)
                               ELSE GREATEST(p.quantity_affected - COALESCE(dp.quantity, 0), 0) / p.conversion_factor
                           END
                       END), 0), 6)
            FROM prepared p
            LEFT JOIN disposed dp
                ON dp.tenant_id = p.tenant_id AND dp.nonconformance_id = p.id
            GROUP BY p.item_id, p.item_code, p.item_name, p.resolved_uom
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@fromInstant", fromInstant),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new NonconformanceEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                NormalizeUom(reader.Text(3)),
                reader.Integer(4),
                reader.Integer(5),
                reader.Number(6),
                reader.Number(7)),
            cancellationToken);
    }

    private static async Task<List<CorrectiveActionEntry>> CorrectiveActionsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset fromInstant,
        DateTimeOffset toInstant,
        DateOnly asOf,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT nc.item_id, COALESCE(mi.code, ''), COALESCE(mi.name, ''), COALESCE(mi.base_uom_code, ''),
                   COUNT(DISTINCT ca.id) FILTER (
                       WHERE ca.created_at >= @fromInstant AND ca.created_at < @toInstant)::int,
                   COUNT(DISTINCT ca.id) FILTER (
                       WHERE ca.created_at < @toInstant
                         AND (ca.closed_at IS NULL OR ca.closed_at >= @toInstant))::int,
                   COUNT(DISTINCT ca.id) FILTER (
                       WHERE ca.created_at < @toInstant
                         AND (ca.closed_at IS NULL OR ca.closed_at >= @toInstant)
                         AND ca.due_date < @asOf)::int
            FROM quality.corrective_actions ca
            JOIN quality.corrective_action_nonconformances link
                ON link.corrective_action_id = ca.id AND link.tenant_id = ca.tenant_id
            JOIN quality.nonconformances nc
                ON nc.id = link.nonconformance_id AND nc.tenant_id = ca.tenant_id
            LEFT JOIN masterdata.items mi ON mi.id = nc.item_id AND mi.tenant_id = nc.tenant_id
            WHERE ca.tenant_id = @tenantId
              AND ca.legal_entity_id = @legalEntityId
              AND nc.legal_entity_id = @legalEntityId
            GROUP BY nc.item_id, mi.code, mi.name, mi.base_uom_code
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@fromInstant", fromInstant),
                new ReportParameter("@toInstant", toInstant),
                new ReportParameter("@asOf", asOf),
            ],
            reader => new CorrectiveActionEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Integer(4),
                reader.Integer(5),
                reader.Integer(6)),
            cancellationToken);
    }

    private static QualityEntry GetOrCreate(
        Dictionary<(Guid ItemId, string UomKey), QualityEntry> entries,
        (Guid ItemId, string UomKey) key,
        Guid itemId,
        string itemCode,
        string itemName,
        string uom)
    {
        var normalized = NormalizeUom(uom);

        if (entries.TryGetValue(key, out var existing))
        {
            return existing with
            {
                ItemCode = existing.ItemCode.Length == 0 ? itemCode : existing.ItemCode,
                ItemName = existing.ItemName.Length == 0 ? itemName : existing.ItemName,
                Uom = existing.Uom.Length == 0 ? normalized : existing.Uom,
            };
        }

        return new QualityEntry(
            itemId,
            itemCode,
            itemName,
            normalized,
            0,
            0,
            0,
            0,
            0,
            0,
            0m,
            0m,
            0,
            0,
            0);
    }

    private static (Guid ItemId, string UomKey) EntryKey(Guid itemId, string uom) =>
        (itemId, NormalizeUom(uom).ToUpperInvariant());

    private static string NormalizeUom(string value) => value.Trim();

    private sealed record InspectionEntry(
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        int InspectionCount,
        int PassedInspectionCount,
        int FailedInspectionCount,
        int OpenInspectionCount);

    private sealed record NonconformanceEntry(
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        int NonconformanceCount,
        int OpenNonconformanceCount,
        decimal AffectedQuantity,
        decimal RemainingQuantity);

    private sealed record CorrectiveActionEntry(
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        int CorrectiveActionCount,
        int OpenCorrectiveActionCount,
        int OverdueCorrectiveActionCount);

    private sealed record QualityEntry(
        Guid ItemId,
        string ItemCode,
        string ItemName,
        string Uom,
        int InspectionCount,
        int PassedInspectionCount,
        int FailedInspectionCount,
        int OpenInspectionCount,
        int NonconformanceCount,
        int OpenNonconformanceCount,
        decimal AffectedQuantity,
        decimal RemainingQuantity,
        int CorrectiveActionCount,
        int OpenCorrectiveActionCount,
        int OverdueCorrectiveActionCount);
}
