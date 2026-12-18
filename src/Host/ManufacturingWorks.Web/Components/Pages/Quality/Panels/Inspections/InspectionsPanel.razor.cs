using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Inspections;

public partial class InspectionsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? Preselect { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<LotView> _lots = [];
    private List<InspectionPlan> _plans = [];
    private List<Inspection> _inspections = [];
    private List<Nonconformance> _nonconformances = [];
    private string _inspectionFilter = "";
    private string? _inspectionStatusFilter;
    private Inspection? _selectedInspection;
    private Inspection? _resultsInspection;
    private bool _resultsDefaultPassed = true;
    private InspectionCreate? _inspectionCreate;
    private Guid? _appliedPreselect;
    private Guid? _loadedEntityId;
    private List<InspectionHistory> _history = [];
    private bool _historyLoaded;
    private bool _historyBusy;
    private ApiProblem? _historyProblem;
    private Guid? _historyItemId;
    private Guid? _historyLotId;
    private Guid? _historySourceDocumentId;
    private string _historyFrom = "";
    private string _historyTo = "";
    private InspectionHistory? _selectedHistory;

    private bool _canRecord => Session.HasPermission("quality.inspection.record");

    private bool _canHistory => Session.HasPermission("quality.history.read");

    private IReadOnlyList<DistributionBar.Segment> InspectionOutcomes =>
    [
        new("Passed", _inspections.Count(inspection => inspection.Status == "passed"), "ok"),
        new("Failed", _inspections.Count(inspection => inspection.Status == "failed"), "danger"),
        new("In progress", _inspections.Count(inspection => inspection.Status == "in_progress"), "accent"),
        new("Pending", _inspections.Count(inspection => inspection.Status == "pending"), "warn")
    ];

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId != _loadedEntityId)
        {
            _loadedEntityId = EntityId;
            _pageProblem = null;
            _actionProblem = null;
            _success = null;
            _selectedInspection = null;
            _resultsInspection = null;
            _appliedPreselect = null;
            _inspectionStatusFilter = null;
            _inspectionFilter = "";
            _history = [];
            _historyLoaded = false;
            _historyBusy = false;
            _historyProblem = null;
            _historyItemId = null;
            _historyLotId = null;
            _historySourceDocumentId = null;
            _historyFrom = "";
            _historyTo = "";
            _selectedHistory = null;

            if (EntityId is null)
            {
                _items = [];
                _lots = [];
                _plans = [];
                _inspections = [];
                _nonconformances = [];
            }
            else
            {
                await LoadAsync();
            }
        }

        ApplyPreselect();
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var items = await Api.GetAllAsync<Item>("items");
        var lots = await Api.GetAllAsync<LotView>("lots");
        var plans = await Api.GetAllAsync<InspectionPlan>($"inspection-plans?legalEntityId={entityId}");
        var inspections = await Api.GetAllAsync<Inspection>($"inspections?legalEntityId={entityId}");
        var nonconformances = await Api.GetAllAsync<Nonconformance>($"nonconformances?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!plans.Ok || plans.Value is null)
        {
            _pageProblem = plans.Problem;
            return;
        }

        if (!inspections.Ok || inspections.Value is null)
        {
            _pageProblem = inspections.Problem;
            return;
        }

        if (!nonconformances.Ok || nonconformances.Value is null)
        {
            _pageProblem = nonconformances.Problem;
            return;
        }

        _items = items.Value;
        _lots = lots.Ok && lots.Value is not null ? lots.Value : [];
        _plans = plans.Value;
        _inspections = inspections.Value.OrderByDescending(x => x.InspectionNumber).ToList();
        _nonconformances = nonconformances.Value;
    }

    private void ApplyPreselect()
    {
        if (!Active
            || Preselect is not { } inspectionId
            || _appliedPreselect == inspectionId
            || _inspections.Count == 0)
        {
            return;
        }

        var inspection = _inspections.FirstOrDefault(x => x.Id == inspectionId);

        if (inspection is null)
        {
            return;
        }

        _appliedPreselect = inspectionId;
        _selectedInspection = inspection;
    }

    private void SelectInspection(Inspection inspection) =>
        _selectedInspection = _selectedInspection?.Id == inspection.Id ? null : inspection;

    private async Task ReleaseInspectionAsync(InspectionReleaseRequest request)
    {
        var inspection = request.Inspection;
        _busy = true;
        _actionProblem = null;
        _success = null;

        var releaseUom = inspection.Quantity?.Uom
            ?? _items.FirstOrDefault(x => x.Id == inspection.ItemId)?.BaseUom
            ?? "";
        object payload = string.IsNullOrWhiteSpace(request.Quantity)
            ? new { decision = "accept", appliesToStockStatus = "available" }
            : new
            {
                decision = "accept",
                appliesToStockStatus = "available",
                quantity = new { value = request.Quantity.Trim(), uom = releaseUom },
            };
        var quantityKey = string.IsNullOrWhiteSpace(request.Quantity) ? "remaining" : request.Quantity.Trim();
        var result = await Api.PostAsync<Disposition>(
            $"inspections/{inspection.Id}/release",
            payload,
            idempotencyKey: $"web-release:{inspection.Id}:{inspection.Version}:{inspection.ReleasedQuantity.Amount}:{quantityKey}");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Released {Display.Quantity(result.Value.Quantity)} to available.";
        await LoadAsync();
        _selectedInspection = _inspections.FirstOrDefault(x => x.Id == inspection.Id);
    }

    private async Task ReverseReleaseAsync(Inspection inspection)
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PostAsync<Disposition>(
            $"inspections/{inspection.Id}/release/reverse",
            null,
            idempotencyKey: $"web-reverse-release:{inspection.Id}:{inspection.Version}:{inspection.ReleasedQuantity.Amount}:{inspection.ReleaseDispositionId?.ToString("N") ?? "none"}");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Returned {Display.Quantity(result.Value.Quantity)} to quality hold.";
        await LoadAsync();
        _selectedInspection = _inspections.FirstOrDefault(x => x.Id == inspection.Id);
    }

    private void StartResultsAsync(Inspection inspection)
    {
        _actionProblem = null;
        _success = null;
        _selectedInspection = null;
        _resultsDefaultPassed = true;
        _resultsInspection = inspection;
    }

    private void CancelResults() => _resultsInspection = null;

    private async Task ResultsCompletedAsync(string message)
    {
        _resultsInspection = null;
        _success = message;
        await LoadAsync();
    }

    private async Task InspectionCreatedAsync(Inspection inspection)
    {
        _inspectionCreate?.Close();
        _success = $"Inspection {inspection.InspectionNumber} opened.";
        await LoadAsync();
    }

    private IReadOnlyList<Guid> HistorySourceDocumentIds =>
        _inspections
            .Where(x => x.SourceDocumentId is not null)
            .Select(x => x.SourceDocumentId!.Value)
            .Distinct()
            .OrderBy(x => x)
            .ToList();

    private string HistoryQuery()
    {
        var parts = new List<string>();

        if (EntityId is { } entityId)
        {
            parts.Add($"legalEntityId={entityId}");
        }

        if (_historyItemId is { } itemId)
        {
            parts.Add($"itemId={itemId}");
        }

        if (_historyLotId is { } lotId)
        {
            parts.Add($"lotId={lotId}");
        }

        if (_historySourceDocumentId is { } sourceDocumentId)
        {
            parts.Add($"sourceDocumentId={sourceDocumentId}");
        }

        if (!string.IsNullOrWhiteSpace(_historyFrom))
        {
            parts.Add($"fromDate={Uri.EscapeDataString(_historyFrom.Trim())}");
        }

        if (!string.IsNullOrWhiteSpace(_historyTo))
        {
            parts.Add($"toDate={Uri.EscapeDataString(_historyTo.Trim())}");
        }

        return string.Join("&", parts);
    }

    private async Task<List<InspectionHistory>?> FetchHistoryAsync()
    {
        _historyProblem = null;
        var result = await Api.GetAllAsync<InspectionHistory>($"inspections/history?{HistoryQuery()}");

        if (!result.Ok || result.Value is null)
        {
            _historyProblem = result.Problem;
            return null;
        }

        return result.Value;
    }

    private async Task LoadHistoryAsync()
    {
        if (!_canHistory || EntityId is null || _historyBusy)
        {
            return;
        }

        _historyBusy = true;
        _selectedHistory = null;

        try
        {
            var result = await FetchHistoryAsync();

            if (result is null)
            {
                return;
            }

            _history = result;
            _historyLoaded = true;
        }
        finally
        {
            _historyBusy = false;
        }
    }

    private async Task ExportHistoryAsync()
    {
        if (!_canHistory || EntityId is null || _historyBusy)
        {
            return;
        }

        _historyBusy = true;

        try
        {
            var result = await FetchHistoryAsync();

            if (result is null)
            {
                return;
            }

            _history = result;
            _historyLoaded = true;
            var headers = new[]
            {
                "inspectionNumber",
                "legalEntityId",
                "itemId",
                "lotId",
                "sourceType",
                "sourceEventId",
                "sourceDocumentId",
                "inspectionPlanId",
                "planRevisionId",
                "planRevisionNumber",
                "samplingRule",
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
            };
            var rows = _history.Select(HistoryCsvRow).ToList();
            await CsvExport.DownloadAsync(JS, "inspection-history", headers, rows);
        }
        finally
        {
            _historyBusy = false;
        }
    }

    private static IReadOnlyList<string> HistoryCsvRow(InspectionHistory row) =>
    [
        row.InspectionNumber,
        row.LegalEntityId.ToString(),
        row.ItemId.ToString(),
        row.LotId?.ToString() ?? "",
        row.SourceType,
        row.SourceEventId,
        row.SourceDocumentId?.ToString() ?? "",
        row.InspectionPlanId.ToString(),
        row.PlanRevisionId.ToString(),
        row.PlanRevisionNumber.ToString(CultureInfo.InvariantCulture),
        row.SamplingRule,
        row.Status,
        row.InspectorId?.ToString() ?? "",
        row.OpenedAt.ToString("O", CultureInfo.InvariantCulture),
        row.CompletedAt?.ToString("O", CultureInfo.InvariantCulture) ?? "",
        HistoryQuantity(row.Quantity),
        HistoryQuantity(row.ReleasedQuantity),
        string.Join("; ", row.Results.Select(x =>
            $"{x.CharacteristicCode}={x.MeasuredValue ?? ""} {x.Uom} {(x.Passed ? "passed" : "failed")}")),
        string.Join("; ", row.Nonconformances.Select(x =>
            $"{x.NonconformanceNumber}:{x.Status}:{x.ReasonCode}:{HistoryQuantity(x.QuantityAffected)}")),
        string.Join("; ", row.Dispositions.Select(x =>
            $"{x.Decision}:{HistoryQuantity(x.Quantity)}:{x.AppliesToStockStatus}")),
        string.Join("; ", row.CorrectiveActions.Select(x =>
            $"{x.ActionNumber}:{x.Status}:{x.OwnerId}")),
    ];

    private static string HistoryQuantity(QuantityValue? quantity) =>
        quantity is null ? "" : $"{quantity.Value} {quantity.Uom}";

    private void SelectHistory(InspectionHistory history) =>
        _selectedHistory = _selectedHistory?.InspectionId == history.InspectionId ? null : history;

    private List<(string Status, int Count)> InspectionStatusGroups =>
        _inspections.GroupBy(inspection => inspection.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<Inspection> FilteredInspections
    {
        get
        {
            var scoped = _inspectionStatusFilter is { } status
                ? _inspections.Where(inspection => inspection.Status == status)
                : _inspections;
            var query = _inspectionFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(inspection => MatchesInspection(inspection, query)).ToList();
        }
    }

    private bool MatchesInspection(Inspection inspection, string query) =>
        inspection.InspectionNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(inspection.SourceType).Contains(query, StringComparison.OrdinalIgnoreCase)
        || inspection.SourceEventId.Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.ItemLabel(_items, inspection.ItemId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(inspection.Status).Contains(query, StringComparison.OrdinalIgnoreCase);
}
