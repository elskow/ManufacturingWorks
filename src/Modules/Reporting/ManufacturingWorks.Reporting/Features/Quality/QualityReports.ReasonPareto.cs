using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class QualityReports
{
    internal static async Task<IResult> QualityReasonPareto(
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
                new QualityReasonParetoReport(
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
        var aggregates = new Dictionary<(string ReasonCode, string UomKey), ReasonParetoAggregate>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await ReasonParetoAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         cancellationToken))
            {
                var uom = NormalizeUom(row.Uom);
                var key = (row.ReasonCode, uom.ToUpperInvariant());

                if (aggregates.TryGetValue(key, out var existing))
                {
                    existing.Items.Add(row.ItemId);
                    aggregates[key] = existing with
                    {
                        Description = existing.Description.Length == 0 ? row.Description : existing.Description,
                        NonconformanceCount = existing.NonconformanceCount + row.NonconformanceCount,
                        OpenNonconformanceCount = existing.OpenNonconformanceCount + row.OpenNonconformanceCount,
                        AffectedQuantity = Amounts.RoundQuantity(existing.AffectedQuantity + row.AffectedQuantity),
                        RemainingQuantity = Amounts.RoundQuantity(existing.RemainingQuantity + row.RemainingQuantity),
                    };
                }
                else
                {
                    aggregates[key] = new ReasonParetoAggregate(
                        row.ReasonCode,
                        row.Description,
                        uom,
                        row.NonconformanceCount,
                        row.OpenNonconformanceCount,
                        new HashSet<Guid> { row.ItemId },
                        row.AffectedQuantity,
                        row.RemainingQuantity);
                }
            }
        }

        var total = aggregates.Values.Sum(aggregate => aggregate.NonconformanceCount);
        var rows = aggregates.Values
            .OrderByDescending(aggregate => aggregate.NonconformanceCount)
            .ThenBy(aggregate => aggregate.ReasonCode, StringComparer.Ordinal)
            .ThenBy(aggregate => aggregate.Uom, StringComparer.Ordinal)
            .Select(aggregate => new QualityReasonParetoRow(
                aggregate.ReasonCode,
                aggregate.Description,
                aggregate.Uom,
                aggregate.NonconformanceCount,
                aggregate.OpenNonconformanceCount,
                aggregate.Items.Count,
                ReportFormat.Quantity(aggregate.AffectedQuantity, aggregate.Uom),
                ReportFormat.Quantity(aggregate.RemainingQuantity, aggregate.Uom),
                total == 0
                    ? null
                    : ReportFormat.RoundPercent(aggregate.NonconformanceCount * 100m / total)))
            .ToList();

        return Results.Ok(new QualityReasonParetoReport(
            ReportScope.Envelope(tenantId, entities, "Quality", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    private static async Task<List<ReasonParetoEntry>> ReasonParetoAsync(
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
                SELECT nc.id, nc.tenant_id, nc.item_id, nc.reason_code,
                       COALESCE(rc.description, '') AS description,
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
                LEFT JOIN quality.quality_reason_codes rc
                    ON rc.tenant_id = nc.tenant_id AND rc.code = nc.reason_code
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
            SELECT p.item_id, p.reason_code, p.description, p.resolved_uom,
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
            GROUP BY p.item_id, p.reason_code, p.description, p.resolved_uom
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
            reader => new ReasonParetoEntry(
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

    private sealed record ReasonParetoEntry(
        Guid ItemId,
        string ReasonCode,
        string Description,
        string Uom,
        int NonconformanceCount,
        int OpenNonconformanceCount,
        decimal AffectedQuantity,
        decimal RemainingQuantity);

    private sealed record ReasonParetoAggregate(
        string ReasonCode,
        string Description,
        string Uom,
        int NonconformanceCount,
        int OpenNonconformanceCount,
        HashSet<Guid> Items,
        decimal AffectedQuantity,
        decimal RemainingQuantity);
}
