using System.Globalization;
using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionEndpoints
{
    private static readonly string[] HistoryCsvHeaders =
    [
        "inspectionNumber",
        "legalEntityId",
        "itemId",
        "lotId",
        "sourceType",
        "sourceEventId",
        "sourceDocumentId",
        "reinspectionOfInspectionId",
        "inspectionPlanId",
        "planRevisionId",
        "planRevisionNumber",
        "samplingRule",
        "sampleCount",
        "sampleStates",
        "status",
        "inspectorId",
        "openedAt",
        "completedAt",
        "inspectedQuantity",
        "releasedQuantity",
        "results",
        "nonconformances",
        "dispositions",
        "correctiveActions",
        "amendments",
    ];

    internal static async Task<IResult> HistoryList(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IUomConverter uomConverter,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? lotId,
        Guid? sourceDocumentId,
        DateOnly? fromDate,
        DateOnly? toDate,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.HistoryRead);
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();
        var (from, to) = Range(fromDate, toDate);

        var query = await HistoryQueryAsync(
            database,
            scopeAuthorizer,
            tenantId,
            legalEntityId,
            itemId,
            lotId,
            sourceDocumentId,
            from,
            to,
            cancellationToken);

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);
        var history = await BuildHistoryViewsAsync(
            database,
            items,
            uomConverter,
            tenantId,
            rows,
            cancellationToken);
        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<InspectionHistoryView>(history, page));
    }

    internal static async Task<IResult> HistoryExport(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IUomConverter uomConverter,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? lotId,
        Guid? sourceDocumentId,
        DateOnly? fromDate,
        DateOnly? toDate,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.HistoryRead);
        var tenantId = session.RequiredTenantId;
        var (from, to) = Range(fromDate, toDate);

        var query = await HistoryQueryAsync(
            database,
            scopeAuthorizer,
            tenantId,
            legalEntityId,
            itemId,
            lotId,
            sourceDocumentId,
            from,
            to,
            cancellationToken);
        var rows = await query.OrderBy(x => x.Id).ToListAsync(cancellationToken);
        var history = await BuildHistoryViewsAsync(
            database,
            items,
            uomConverter,
            tenantId,
            rows,
            cancellationToken);

        var builder = new StringBuilder();
        builder.Append('\uFEFF');
        AppendCsvRow(builder, HistoryCsvHeaders);

        foreach (var row in history)
        {
            AppendCsvRow(builder, HistoryCsvRow(row));
        }

        return Results.File(
            Encoding.UTF8.GetBytes(builder.ToString()),
            "text/csv; charset=utf-8",
            $"inspection-history-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}.csv");
    }

    private static async Task<IQueryable<Inspection>> HistoryQueryAsync(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        Guid? legalEntityId,
        Guid? itemId,
        Guid? lotId,
        Guid? sourceDocumentId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var query = database.Inspections
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            var allowed = await scopeAuthorizer.AllowedLegalEntityIds(
                QualityPermissions.HistoryRead,
                [entity],
                cancellationToken);

            if (!allowed.Contains(entity))
            {
                return query.Where(_ => false);
            }

            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateEntityIds = await query
                .Select(x => x.LegalEntityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            var allowedEntityIds = await scopeAuthorizer.AllowedLegalEntityIds(
                QualityPermissions.HistoryRead,
                candidateEntityIds,
                cancellationToken);
            var allowed = allowedEntityIds.ToHashSet();
            query = query.Where(x => allowed.Contains(x.LegalEntityId));
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (lotId is { } lot)
        {
            query = query.Where(x => x.LotId == lot);
        }

        if (sourceDocumentId is { } document)
        {
            query = query.Where(x => x.SourceDocumentId == document);
        }

        if (from is { } start)
        {
            var startAt = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OpenedAt >= startAt);
        }

        if (to is { } end)
        {
            var endAt = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
            query = query.Where(x => x.OpenedAt < endAt);
        }

        return query;
    }

    private static async Task<List<InspectionHistoryView>> BuildHistoryViewsAsync(
        QualityDbContext database,
        IItemCatalog items,
        IUomConverter uomConverter,
        Guid tenantId,
        IReadOnlyList<Inspection> inspections,
        CancellationToken cancellationToken)
    {
        if (inspections.Count == 0)
        {
            return [];
        }

        var inspectionIds = inspections.Select(x => x.Id).ToList();
        var revisionIds = inspections.Select(x => x.PlanRevisionId).Distinct().ToList();
        var revisions = await database.InspectionPlanRevisions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, cancellationToken);
        var results = await InspectionViews.ResultsAsync(
            database,
            tenantId,
            inspectionIds,
            cancellationToken);
        var amendments = await InspectionViews.AmendmentsAsync(
            database,
            tenantId,
            inspectionIds,
            cancellationToken);
        var equipmentCodes = await InspectionViews.EquipmentCodesAsync(
            database,
            tenantId,
            results,
            cancellationToken);
        var characteristicCounts = await InspectionViews.CharacteristicCountsAsync(
            database,
            tenantId,
            revisionIds,
            cancellationToken);
        var releaseContexts = await InspectionViews.ReleaseContextAsync(
            tenantId,
            inspections,
            items,
            uomConverter,
            cancellationToken);
        var nonconformances = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.InspectionId != null
                && inspectionIds.Contains(x.InspectionId.Value))
            .OrderBy(x => x.NonconformanceNumber)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var nonconformanceIds = nonconformances.Select(x => x.Id).ToList();
        var nonconformancesByInspection = nonconformances
            .Where(x => x.InspectionId is not null)
            .GroupBy(x => x.InspectionId!.Value)
            .ToDictionary(x => x.Key, x => x.ToList());
        var dispositions = await database.Dispositions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && ((x.InspectionId != null && inspectionIds.Contains(x.InspectionId.Value))
                    || (x.NonconformanceId != Guid.Empty && nonconformanceIds.Contains(x.NonconformanceId))))
            .OrderBy(x => x.DecidedAt)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);
        var links = nonconformanceIds.Count == 0
            ? []
            : await database.CorrectiveActionNonconformances
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && nonconformanceIds.Contains(x.NonconformanceId))
                .ToListAsync(cancellationToken);
        var actionIds = links.Select(x => x.CorrectiveActionId).Distinct().ToList();
        var actions = actionIds.Count == 0
            ? []
            : await database.CorrectiveActions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && actionIds.Contains(x.Id))
                .ToListAsync(cancellationToken);
        var actionById = actions.ToDictionary(x => x.Id);
        var linksByAction = links
            .GroupBy(x => x.CorrectiveActionId)
            .ToDictionary(
                x => x.Key,
                x => (IReadOnlyList<Guid>)x.Select(link => link.NonconformanceId).Distinct().ToList());
        var views = new List<InspectionHistoryView>(inspections.Count);

        foreach (var inspection in inspections)
        {
            var inspectionResults = results
                .Where(x => x.InspectionId == inspection.Id)
                .ToList();
            var baseUom = releaseContexts.GetValueOrDefault(inspection.Id)?.BaseUom ?? inspection.Uom;
            var inspectionView = InspectionViews.View(
                inspection,
                inspectionResults,
                characteristicCounts.GetValueOrDefault(inspection.PlanRevisionId),
                baseUom: baseUom,
                equipmentCodes: equipmentCodes);
            revisions.TryGetValue(inspection.PlanRevisionId, out var revision);
            var linkedNonconformances = nonconformancesByInspection.GetValueOrDefault(inspection.Id) ?? [];
            var linkedNonconformanceIds = linkedNonconformances.Select(x => x.Id).ToHashSet();
            var linkedDispositions = dispositions
                .Where(x => x.InspectionId == inspection.Id
                    || (x.NonconformanceId != Guid.Empty && linkedNonconformanceIds.Contains(x.NonconformanceId)))
                .Select(QualityDispositions.View)
                .ToList();
            var linkedActions = links
                .Where(x => linkedNonconformanceIds.Contains(x.NonconformanceId))
                .Select(x => x.CorrectiveActionId)
                .Distinct()
                .Where(actionById.ContainsKey)
                .Select(actionId => CorrectiveActionViews.View(
                    actionById[actionId],
                    linksByAction.GetValueOrDefault(actionId) ?? []))
                .OrderBy(x => x.ActionNumber, StringComparer.Ordinal)
                .ToList();

            views.Add(new InspectionHistoryView(
                inspection.Id,
                inspection.InspectionNumber,
                inspection.LegalEntityId,
                inspection.ItemId,
                inspection.LotId,
                inspection.SourceType,
                inspection.SourceEventId,
                inspection.SourceDocumentId,
                inspection.ReinspectionOfInspectionId,
                inspection.InspectionPlanId,
                inspection.PlanRevisionId,
                revision?.RevisionNumber ?? 0,
                revision?.SamplingRule ?? "",
                inspectionView.SampleCount,
                inspectionView.Samples,
                inspection.Status,
                inspection.InspectorId,
                inspection.OpenedAt,
                inspection.CompletedAt,
                inspectionView.Quantity,
                inspectionView.ReleasedQuantity,
                inspectionView.Results,
                linkedNonconformances
                    .Select(x => new InspectionHistoryNonconformanceView(
                        x.Id,
                        x.NonconformanceNumber,
                        x.Status,
                        x.ReasonCode,
                        string.IsNullOrWhiteSpace(x.Severity) ? QualityNonconformanceSeverities.Major : x.Severity,
                        string.IsNullOrWhiteSpace(x.SourceType) ? QualityNonconformanceSourceTypes.Other : x.SourceType,
                        Format.Quantity(x.QuantityAffected, x.Uom),
                        Format.Quantity(x.RemainingQuantity, x.Uom),
                        x.LotId,
                        x.DetectedAt,
                        x.CorrectionReasonCode,
                        x.SuccessorNonconformanceId,
                        x.VoidReason,
                        x.VoidedAt is not null || x.VoidReason is not null))
                    .ToList(),
                linkedDispositions,
                linkedActions,
                InspectionViews.AmendmentViews(
                    inspectionResults,
                    amendments.Where(x => x.InspectionId == inspection.Id)),
                inspection.Version));
        }

        return views;
    }

    private static IReadOnlyList<string> HistoryCsvRow(InspectionHistoryView row) =>
    [
        row.InspectionNumber,
        row.LegalEntityId.ToString(),
        row.ItemId.ToString(),
        row.LotId?.ToString() ?? "",
        row.SourceType,
        row.SourceEventId,
        row.SourceDocumentId?.ToString() ?? "",
        row.ReinspectionOfInspectionId?.ToString() ?? "",
        row.InspectionPlanId.ToString(),
        row.PlanRevisionId.ToString(),
        row.PlanRevisionNumber.ToString(CultureInfo.InvariantCulture),
        row.SamplingRule,
        row.SampleCount.ToString(CultureInfo.InvariantCulture),
        string.Join("; ", row.Samples.Select(x =>
            $"S{x.SampleNumber}:{SampleState(x)}")),
        row.Status,
        row.InspectorId?.ToString() ?? "",
        row.OpenedAt.ToString("O", CultureInfo.InvariantCulture),
        row.CompletedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "",
        QuantityText(row.Quantity),
        QuantityText(row.ReleasedQuantity),
        string.Join("; ", row.Results.Select(x =>
            $"S{x.SampleNumber}:{x.CharacteristicCode}={x.MeasuredValue ?? ""} {x.Uom} {(x.Passed ? "passed" : "failed")}")),
        string.Join("; ", row.Nonconformances.Select(x =>
            $"{x.NonconformanceNumber}:{x.Status}:{x.ReasonCode}:{QuantityText(x.QuantityAffected)}")),
        string.Join("; ", row.Dispositions.Select(x =>
            $"{x.Decision}:{QuantityText(x.Quantity)}:{x.AppliesToStockStatus}")),
        string.Join("; ", row.CorrectiveActions.Select(x =>
            $"{x.ActionNumber}:{x.Status}:{x.OwnerId}")),
        string.Join("; ", row.Amendments.Select(x =>
            $"{x.CharacteristicCode}:S{x.SampleNumber}:{x.PreviousMeasuredValue ?? ""}->{x.NewMeasuredValue ?? ""}:{(x.PreviousPassed ? "passed" : "failed")}->{(x.NewPassed ? "passed" : "failed")}:{x.Reason}")),
    ];

    private static string SampleState(InspectionSampleView sample) =>
        sample.Results.Any(x => !x.Passed)
            ? "failed"
            : sample.Completed && sample.Passed
                ? "passed"
                : sample.Results.Count > 0
                    ? "in_progress"
                    : "pending";

    private static string QuantityText(QuantityView? quantity) =>
        quantity is null ? "" : $"{quantity.Value} {quantity.Uom}";

    private static void AppendCsvRow(StringBuilder builder, IEnumerable<string> values)
    {
        builder.AppendLine(string.Join(",", values.Select(CsvCell)));
    }

    private static string CsvCell(string value)
    {
        var safe = value ?? "";

        if (safe.Length > 0 && safe[0] is '=' or '+' or '@' or '\t' or '\r')
        {
            safe = "'" + safe;
        }

        return "\"" + safe.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
