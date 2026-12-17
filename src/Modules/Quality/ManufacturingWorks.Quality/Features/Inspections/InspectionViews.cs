using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class InspectionViews
{
    internal static Task<Inspection?> FindAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid inspectionId,
        CancellationToken cancellationToken) =>
        database.Inspections
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == inspectionId, cancellationToken);

    internal static async Task<Inspection?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid inspectionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.inspections
            WHERE tenant_id = {tenantId} AND id = {inspectionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.Inspections
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == inspectionId, cancellationToken);
    }

    internal static Task<List<InspectionResult>> ResultsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> inspectionIds,
        CancellationToken cancellationToken) =>
        inspectionIds.Count == 0
            ? Task.FromResult(new List<InspectionResult>())
            : database.InspectionResults
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && inspectionIds.Contains(x.InspectionId))
                .OrderBy(x => x.RecordedAt)
                .ToListAsync(cancellationToken);

    internal static async Task<Dictionary<Guid, InspectionReleaseState>> ReleasesAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> inspectionIds,
        CancellationToken cancellationToken)
    {
        if (inspectionIds.Count == 0)
        {
            return [];
        }

        var rows = await database.Dispositions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && inspectionIds.Contains(x.InspectionId)
                && x.NonconformanceId == Guid.Empty
                && x.Decision == QualityDecisions.Accept
                && x.TargetStatus == QualityStockTransitions.Available)
            .OrderBy(x => x.DecidedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var releases = new Dictionary<Guid, InspectionReleaseState>();

        foreach (var group in rows.GroupBy(x => x.InspectionId))
        {
            var ordered = group.OrderBy(x => x.DecidedAt).ThenBy(x => x.Id).ToList();
            var active = ordered.LastOrDefault(x => x.ReversedAt is null);

            if (active is not null)
            {
                releases[group.Key] = new InspectionReleaseState(
                    active.DecidedAt,
                    active.Id,
                    null,
                    QualityDispositions.MovementReferences(active));
            }
            else
            {
                releases[group.Key] = new InspectionReleaseState(
                    null,
                    null,
                    ordered.Where(x => x.ReversedAt is not null).Max(x => x.ReversedAt),
                    []);
            }
        }

        return releases;
    }

    internal static InspectionView View(
        Inspection inspection,
        IReadOnlyList<InspectionResult> results,
        InspectionReleaseState? release = null) => new(
        inspection.Id,
        inspection.InspectionNumber,
        inspection.InspectionPlanId,
        inspection.PlanRevisionId,
        inspection.SourceType,
        inspection.SourceEventId,
        inspection.SourceDocumentId,
        inspection.LegalEntityId,
        inspection.ItemId,
        inspection.LotId,
        inspection.Quantity is { } quantity ? Format.Quantity(quantity, inspection.Uom) : null,
        inspection.Status,
        inspection.InspectorId,
        inspection.CompletedAt,
        release?.ReleasedAt,
        release?.ReleaseDispositionId,
        release?.ReleaseReversedAt,
        release?.MovementReferences ?? [],
        results
            .Where(x => x.InspectionId == inspection.Id)
            .Select(x => new InspectionResultView(
                x.Id,
                x.CharacteristicCode,
                x.MeasuredValue is { } value ? QualityFormat.Plain(value) : null,
                x.Uom,
                x.Observation,
                x.Passed,
                x.RecordedAt))
            .ToList(),
        inspection.Version);
}

internal sealed record InspectionReleaseState(
    DateTimeOffset? ReleasedAt,
    Guid? ReleaseDispositionId,
    DateTimeOffset? ReleaseReversedAt,
    IReadOnlyList<DocumentRefView> MovementReferences);
