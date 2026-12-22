using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static partial class QualityReports
{
    internal static async Task<IResult> CapaAging(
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
                new CapaAgingReport(
                    ReportScope.Envelope(
                        session.RequiredTenantId,
                        scope.Entities,
                        "Quality",
                        toDate,
                        0),
                    toDate,
                    []),
                scope.Entities.Select(entity => entity.LegalEntityId).ToList());
        }

        (fromDate, toDate) = ReportScope.Period(from, to);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var rows = new List<CapaAgingRow>();

        foreach (var entity in entities)
        {
            var (_, toInstant) = ReportTime.UtcRange(fromDate, toDate, entity.TimeZone);

            foreach (var row in await OpenActionsAsync(
                         database,
                         tenantId,
                         entity.LegalEntityId,
                         toInstant,
                         cancellationToken))
            {
                var createdDate = ReportTime.LocalDate(row.CreatedAt, entity.TimeZone);
                var ageDays = Math.Max(0, toDate.DayNumber - createdDate.DayNumber);
                var overdue = row.DueDate < toDate;
                var daysOverdue = overdue ? toDate.DayNumber - row.DueDate.DayNumber : 0;

                rows.Add(new CapaAgingRow(
                    row.LegalEntityId,
                    row.CorrectiveActionId,
                    row.ActionNumber,
                    row.OwnerId,
                    row.Status,
                    row.DueDate,
                    row.CreatedAt,
                    row.ClosedAt,
                    ageDays,
                    overdue,
                    daysOverdue,
                    row.NonconformanceCount,
                    row.NonconformanceNumbers));
            }
        }

        var ordered = rows
            .OrderBy(row => row.DueDate)
            .ThenBy(row => row.ActionNumber, StringComparer.Ordinal)
            .ThenBy(row => row.LegalEntityId)
            .ThenBy(row => row.CorrectiveActionId)
            .ToList();

        return Results.Ok(new CapaAgingReport(
            ReportScope.Envelope(tenantId, entities, "Quality", toDate, ordered.Count),
            toDate,
            ordered));
    }

    private static async Task<List<CapaEntry>> OpenActionsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset toInstant,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT ca.id, ca.action_number, ca.legal_entity_id, ca.owner_id, ca.status,
                   ca.due_date, ca.created_at, ca.closed_at,
                   COUNT(DISTINCT link.nonconformance_id)::int,
                   COALESCE(STRING_AGG(nc.nonconformance_number, ', ' ORDER BY nc.nonconformance_number), '')
            FROM quality.corrective_actions ca
            LEFT JOIN quality.corrective_action_nonconformances link
                ON link.tenant_id = ca.tenant_id AND link.corrective_action_id = ca.id
            LEFT JOIN quality.nonconformances nc
                ON nc.tenant_id = ca.tenant_id AND nc.id = link.nonconformance_id
            WHERE ca.tenant_id = @tenantId
              AND ca.legal_entity_id = @legalEntityId
              AND ca.created_at < @toInstant
              AND (ca.closed_at IS NULL OR ca.closed_at >= @toInstant)
            GROUP BY ca.id, ca.action_number, ca.legal_entity_id, ca.owner_id, ca.status,
                     ca.due_date, ca.created_at, ca.closed_at
            ORDER BY ca.due_date, ca.action_number
            """;

        return await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@toInstant", toInstant),
            ],
            reader => new CapaEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Identifier(2),
                reader.Identifier(3),
                reader.Text(4),
                reader.Date(5),
                reader.Timestamp(6),
                reader.OptionalTimestamp(7),
                reader.Integer(8),
                reader.Text(9)),
            cancellationToken);
    }

    private sealed record CapaEntry(
        Guid CorrectiveActionId,
        string ActionNumber,
        Guid LegalEntityId,
        Guid OwnerId,
        string Status,
        DateOnly DueDate,
        DateTimeOffset CreatedAt,
        DateTimeOffset? ClosedAt,
        int NonconformanceCount,
        string NonconformanceNumbers);
}
