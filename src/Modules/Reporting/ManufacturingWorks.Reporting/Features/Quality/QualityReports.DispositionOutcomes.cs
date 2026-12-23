using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class QualityReports
{
    internal static async Task<IResult> QualityDispositionOutcomes(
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
                new QualityDispositionOutcomeReport(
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
        var aggregates = new Dictionary<(string Decision, string TargetStatus, string UomKey), OutcomeAggregate>();

        foreach (var entity in entities)
        {
            var (fromInstant, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await OutcomesAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         fromInstant,
                         toInstant,
                         cancellationToken))
            {
                var uom = NormalizeUom(row.Uom);
                var key = (row.Decision, row.TargetStatus, uom.ToUpperInvariant());

                if (aggregates.TryGetValue(key, out var existing))
                {
                    aggregates[key] = existing with
                    {
                        DispositionCount = existing.DispositionCount + row.DispositionCount,
                        NonconformanceCount = existing.NonconformanceCount + row.NonconformanceCount,
                        Quantity = Amounts.RoundQuantity(existing.Quantity + row.Quantity),
                    };
                }
                else
                {
                    aggregates[key] = new OutcomeAggregate(
                        row.Decision,
                        row.TargetStatus,
                        uom,
                        row.DispositionCount,
                        row.NonconformanceCount,
                        row.Quantity);
                }
            }
        }

        var rows = aggregates.Values
            .OrderBy(aggregate => aggregate.Decision, StringComparer.Ordinal)
            .ThenBy(aggregate => aggregate.TargetStatus, StringComparer.Ordinal)
            .ThenBy(aggregate => aggregate.Uom, StringComparer.Ordinal)
            .Select(aggregate => new QualityDispositionOutcomeRow(
                aggregate.Decision,
                aggregate.TargetStatus,
                aggregate.Uom,
                aggregate.DispositionCount,
                aggregate.NonconformanceCount,
                ReportFormat.Quantity(aggregate.Quantity, aggregate.Uom)))
            .ToList();

        return Results.Ok(new QualityDispositionOutcomeReport(
            ReportScope.Envelope(tenantId, entities, "Quality", toDate, rows.Count),
            fromDate,
            toDate,
            rows));
    }

    private static async Task<List<OutcomeEntry>> OutcomesAsync(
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
                SELECT d.id, d.nonconformance_id, d.decision, d.target_status, d.quantity,
                       BTRIM(COALESCE(mi.base_uom_code, '')) AS base_uom,
                       BTRIM(COALESCE(d.uom, '')) AS raw_uom,
                       CASE
                           WHEN uc.id IS NOT NULL
                             AND uc.factor <> 0
                             AND BTRIM(COALESCE(mi.base_uom_code, '')) <> ''
                               THEN uc.factor
                           ELSE NULL
                       END AS conversion_factor
                FROM quality.dispositions d
                LEFT JOIN quality.nonconformances nc
                    ON nc.tenant_id = d.tenant_id
                   AND nc.id = d.nonconformance_id
                   AND d.nonconformance_id <> '00000000-0000-0000-0000-000000000000'::uuid
                LEFT JOIN quality.inspections ins
                    ON ins.tenant_id = d.tenant_id AND ins.id = d.inspection_id
                LEFT JOIN masterdata.items mi
                    ON mi.tenant_id = d.tenant_id
                   AND mi.id = COALESCE(nc.item_id, ins.item_id)
                LEFT JOIN masterdata.item_uom_conversions uc
                    ON uc.tenant_id = d.tenant_id
                   AND uc.item_id = COALESCE(nc.item_id, ins.item_id)
                   AND UPPER(BTRIM(uc.uom_code)) = UPPER(BTRIM(COALESCE(d.uom, '')))
                   AND BTRIM(COALESCE(d.uom, '')) <> ''
                   AND UPPER(BTRIM(COALESCE(d.uom, ''))) <> UPPER(BTRIM(COALESCE(mi.base_uom_code, '')))
                WHERE d.tenant_id = @tenantId
                  AND d.legal_entity_id = @legalEntityId
                  AND d.decided_at >= @fromInstant
                  AND d.decided_at < @toInstant
                  AND d.reversed_at IS NULL
                  AND d.reversal_of_disposition_id IS NULL
                  AND d.decision <> 'reverse_release'
                  AND (nc.id IS NULL OR nc.voided_at IS NULL)
            ),
            resolved AS (
                SELECT id, nonconformance_id, decision, target_status, quantity, conversion_factor,
                       CASE
                           WHEN conversion_factor IS NOT NULL THEN base_uom
                           WHEN raw_uom = '' THEN base_uom
                           WHEN UPPER(raw_uom) = UPPER(base_uom) THEN base_uom
                           ELSE raw_uom
                       END AS resolved_uom
                FROM prepared
            )
            SELECT decision, target_status, resolved_uom,
                   COUNT(*)::int,
                   COUNT(DISTINCT nonconformance_id) FILTER (
                       WHERE nonconformance_id <> '00000000-0000-0000-0000-000000000000'::uuid)::int,
                   ROUND(COALESCE(SUM(
                       CASE
                           WHEN conversion_factor IS NULL THEN quantity
                           ELSE quantity / conversion_factor
                       END), 0), 6)
            FROM resolved
            GROUP BY decision, target_status, resolved_uom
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
            reader => new OutcomeEntry(
                reader.Text(0),
                reader.Text(1),
                NormalizeUom(reader.Text(2)),
                reader.Integer(3),
                reader.Integer(4),
                reader.Number(5)),
            cancellationToken);
    }

    private sealed record OutcomeEntry(
        string Decision,
        string TargetStatus,
        string Uom,
        int DispositionCount,
        int NonconformanceCount,
        decimal Quantity);

    private sealed record OutcomeAggregate(
        string Decision,
        string TargetStatus,
        string Uom,
        int DispositionCount,
        int NonconformanceCount,
        decimal Quantity);
}
