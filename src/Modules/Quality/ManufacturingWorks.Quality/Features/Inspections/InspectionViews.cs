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

    internal static async Task<IReadOnlyDictionary<Guid, string>> EquipmentCodesAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<InspectionResult> results,
        CancellationToken cancellationToken)
    {
        var equipmentIds = results
            .Where(x => x.EquipmentId is not null)
            .Select(x => x.EquipmentId!.Value)
            .Distinct()
            .ToList();

        if (equipmentIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return await database.MeasurementEquipment
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && equipmentIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);
    }

    internal static Task<List<InspectionResultAmendment>> AmendmentsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> inspectionIds,
        CancellationToken cancellationToken) =>
        inspectionIds.Count == 0
            ? Task.FromResult(new List<InspectionResultAmendment>())
            : database.InspectionResultAmendments
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && inspectionIds.Contains(x.InspectionId))
                .OrderBy(x => x.AmendedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

    internal static IReadOnlyList<InspectionResultAmendmentView> AmendmentViews(
        IEnumerable<InspectionResult> results,
        IEnumerable<InspectionResultAmendment> amendments)
    {
        var resultsById = results.ToDictionary(x => x.Id);

        return amendments
            .OrderBy(x => x.AmendedAt)
            .ThenBy(x => x.Id)
            .Select(amendment =>
            {
                resultsById.TryGetValue(amendment.InspectionResultId, out var result);

                return new InspectionResultAmendmentView(
                    amendment.Id,
                    amendment.InspectionResultId,
                    result?.CharacteristicCode ?? "",
                    result?.SampleNumber ?? 1,
                    amendment.Reason,
                    amendment.PreviousMeasuredValue is { } previousValue ? QualityFormat.Plain(previousValue) : null,
                    amendment.PreviousObservation,
                    amendment.PreviousPassed,
                    amendment.NewMeasuredValue is { } newValue ? QualityFormat.Plain(newValue) : null,
                    amendment.NewObservation,
                    amendment.NewPassed,
                    amendment.AmendedByUserId,
                    amendment.AmendedAt);
            })
            .ToList();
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
                .OrderBy(x => x.SampleNumber)
                .ThenBy(x => x.RecordedAt)
                .ThenBy(x => x.Id)
                .ToListAsync(cancellationToken);

    internal static async Task<Dictionary<Guid, int>> CharacteristicCountsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> revisionIds,
        CancellationToken cancellationToken)
    {
        if (revisionIds.Count == 0)
        {
            return [];
        }

        var rows = await database.InspectionCharacteristics
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
            .GroupBy(x => x.RevisionId)
            .Select(group => new { RevisionId = group.Key, Count = group.Count() })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(x => x.RevisionId, x => x.Count);
    }

    internal static async Task<Dictionary<Guid, InspectionReleaseState>> ReleasesAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> inspectionIds,
        IReadOnlySet<Guid> fullyReleasedInspectionIds,
        CancellationToken cancellationToken)
    {
        if (inspectionIds.Count == 0)
        {
            return [];
        }

        var rows = await database.Dispositions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.InspectionId != null
                && inspectionIds.Contains(x.InspectionId.Value)
                && x.NonconformanceId == Guid.Empty
                && ((x.Decision == QualityDecisions.Accept && x.TargetStatus == QualityStockTransitions.Available)
                    || x.Decision == QualityDecisions.ReverseRelease))
            .OrderBy(x => x.DecidedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var releases = new Dictionary<Guid, InspectionReleaseState>();

        foreach (var group in rows.GroupBy(x => x.InspectionId!.Value))
        {
            var ordered = group.OrderBy(x => x.DecidedAt).ThenBy(x => x.Id).ToList();
            var accepts = ordered.Where(x => x.Decision == QualityDecisions.Accept).ToList();
            var reversedReleaseIds = ordered
                .Where(x => x.Decision == QualityDecisions.ReverseRelease && x.ReversalOfDispositionId is not null)
                .Select(x => x.ReversalOfDispositionId!.Value)
                .ToHashSet();
            var active = accepts.LastOrDefault(x => x.ReversedAt is null && !reversedReleaseIds.Contains(x.Id));

            if (active is not null)
            {
                releases[group.Key] = new InspectionReleaseState(
                    fullyReleasedInspectionIds.Contains(group.Key) ? active.DecidedAt : null,
                    active.Id,
                    null,
                    QualityDispositions.MovementReferences(active));
                continue;
            }

            if (accepts.Count == 0)
            {
                continue;
            }

            var reversal = ordered.LastOrDefault(x => x.Decision == QualityDecisions.ReverseRelease);
            var legacyReversedAt = accepts
                .Where(x => x.ReversedAt is not null)
                .Select(x => x.ReversedAt)
                .OrderByDescending(x => x)
                .FirstOrDefault();

            releases[group.Key] = new InspectionReleaseState(
                null,
                null,
                reversal?.DecidedAt ?? legacyReversedAt,
                reversal is null ? [] : QualityDispositions.MovementReferences(reversal));
        }

        return releases;
    }

    internal static async Task<InspectionView> LoadViewAsync(
        QualityDbContext database,
        IItemCatalog items,
        IUomConverter? converter,
        Guid tenantId,
        Inspection inspection,
        CancellationToken cancellationToken)
    {
        var results = await ResultsAsync(database, tenantId, [inspection.Id], cancellationToken);
        var amendments = await AmendmentsAsync(database, tenantId, [inspection.Id], cancellationToken);
        var equipmentCodes = await EquipmentCodesAsync(database, tenantId, results, cancellationToken);
        var characteristicCounts = await CharacteristicCountsAsync(
            database,
            tenantId,
            [inspection.PlanRevisionId],
            cancellationToken);
        var releaseContexts = await ReleaseContextAsync(tenantId, [inspection], items, converter, cancellationToken);
        var releaseContext = releaseContexts.GetValueOrDefault(inspection.Id);
        IReadOnlySet<Guid> fullyReleased = releaseContext?.FullyReleased == true
            ? new HashSet<Guid> { inspection.Id }
            : new HashSet<Guid>();
        var releases = await ReleasesAsync(database, tenantId, [inspection.Id], fullyReleased, cancellationToken);

        return View(
            inspection,
            results,
            characteristicCounts.GetValueOrDefault(inspection.PlanRevisionId),
            releases.GetValueOrDefault(inspection.Id),
            releaseContext?.BaseUom,
            equipmentCodes,
            amendments);
    }

    internal static async Task<Dictionary<Guid, InspectionReleaseContext>> ReleaseContextAsync(
        Guid tenantId,
        IReadOnlyList<Inspection> inspections,
        IItemCatalog items,
        IUomConverter? converter,
        CancellationToken cancellationToken)
    {
        if (inspections.Count == 0)
        {
            return [];
        }

        var itemIds = inspections.Select(x => x.ItemId).Distinct().ToList();
        var snapshots = (await items.GetMany(tenantId, itemIds, cancellationToken)).ToDictionary(x => x.ItemId);
        var contexts = new Dictionary<Guid, InspectionReleaseContext>();

        foreach (var inspection in inspections)
        {
            if (!snapshots.TryGetValue(inspection.ItemId, out var item))
            {
                contexts[inspection.Id] = new InspectionReleaseContext(inspection.Uom, false);
                continue;
            }

            var fullyReleased = false;

            if (inspection.Quantity is { } quantity && inspection.ReleasedQuantity > 0)
            {
                var inspectedBase = await QualityQuantity.ConvertAsync(
                    converter,
                    tenantId,
                    inspection.ItemId,
                    quantity,
                    inspection.Uom,
                    item.BaseUom,
                    cancellationToken);
                fullyReleased = Math.Round(inspection.ReleasedQuantity, 6, MidpointRounding.AwayFromZero)
                    >= Math.Round(inspectedBase, 6, MidpointRounding.AwayFromZero);
            }

            contexts[inspection.Id] = new InspectionReleaseContext(item.BaseUom, fullyReleased);
        }

        return contexts;
    }

    internal static InspectionView View(
        Inspection inspection,
        IReadOnlyList<InspectionResult> results,
        int expectedCharacteristics,
        InspectionReleaseState? release = null,
        string? baseUom = null,
        IReadOnlyDictionary<Guid, string>? equipmentCodes = null,
        IReadOnlyList<InspectionResultAmendment>? amendments = null)
    {
        var sampleCount = Math.Max(inspection.SampleCount, 1);
        var resultViews = results
            .Where(x => x.InspectionId == inspection.Id)
            .OrderBy(x => x.SampleNumber)
            .ThenBy(x => x.RecordedAt)
            .ThenBy(x => x.Id)
            .Select(x => new InspectionResultView(
                x.Id,
                x.CharacteristicCode,
                x.MeasuredValue is { } value ? QualityFormat.Plain(value) : null,
                x.Uom,
                x.Observation,
                x.Passed,
                x.RecordedAt,
                x.EquipmentId,
                x.EquipmentId is { } equipmentId
                    && equipmentCodes is not null
                    && equipmentCodes.TryGetValue(equipmentId, out var equipmentCode)
                        ? equipmentCode
                        : null,
                x.SampleNumber))
            .ToList();
        var samples = Enumerable.Range(1, sampleCount)
            .Select(sampleNumber =>
            {
                var sampleResults = resultViews
                    .Where(x => x.SampleNumber == sampleNumber)
                    .ToList();
                var completed = expectedCharacteristics > 0 && sampleResults.Count == expectedCharacteristics;
                var passed = completed && sampleResults.All(x => x.Passed);

                return new InspectionSampleView(
                    sampleNumber,
                    expectedCharacteristics,
                    completed,
                    passed,
                    sampleResults);
            })
            .ToList();

        return new InspectionView(
            inspection.Id,
            inspection.InspectionNumber,
            inspection.InspectionPlanId,
            inspection.PlanRevisionId,
            inspection.SourceType,
            inspection.SourceEventId,
            inspection.SourceDocumentId,
            inspection.ReinspectionOfInspectionId,
            inspection.LegalEntityId,
            inspection.ItemId,
            inspection.LotId,
            inspection.Quantity is { } quantity ? Format.Quantity(quantity, inspection.Uom) : null,
            Format.Quantity(inspection.ReleasedQuantity, baseUom ?? inspection.Uom),
            inspection.Status,
            inspection.InspectorId,
            inspection.CompletedAt,
            release?.ReleasedAt,
            release?.ReleaseDispositionId,
            release?.ReleaseReversedAt,
            release?.MovementReferences ?? [],
            sampleCount,
            samples,
            resultViews,
            AmendmentViews(results, amendments ?? []),
            inspection.Version);
    }
}

internal sealed record InspectionReleaseState(
    DateTimeOffset? ReleasedAt,
    Guid? ReleaseDispositionId,
    DateTimeOffset? ReleaseReversedAt,
    IReadOnlyList<DocumentRefView> MovementReferences);

internal sealed record InspectionReleaseContext(string BaseUom, bool FullyReleased);
