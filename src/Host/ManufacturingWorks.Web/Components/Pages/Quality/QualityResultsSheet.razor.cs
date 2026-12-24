using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality;

public partial class QualityResultsSheet
{
    [Parameter, EditorRequired] public Inspection Inspection { get; set; } = default!;

    [Parameter] public bool DefaultPassed { get; set; } = true;

    [Parameter] public EventCallback<string> OnCompleted { get; set; }

    [Parameter] public EventCallback OnCancel { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private List<InspectionCharacteristic> _characteristics = [];
    private List<InspectionResult> _results = [];
    private List<ResultRow> _rows = [];
    private List<MeasurementEquipment> _equipment = [];
    private Guid? _equipmentId;
    private int _sampleCount = 1;
    private int _selectedSample = 1;
    private int _version;

    private MeasurementEquipment? SelectedEquipment =>
        _equipmentId is { } equipmentId
            ? _equipment.FirstOrDefault(x => x.Id == equipmentId)
            : null;

    protected override async Task OnInitializedAsync()
    {
        _results = Inspection.Results.ToList();
        _version = Inspection.Version;
        _sampleCount = Math.Max(Inspection.SampleCount, 1);
        var plan = await Api.GetAsync<InspectionPlan>($"inspection-plans/{Inspection.InspectionPlanId}");
        var equipment = await Api.GetAllAsync<MeasurementEquipment>(
            $"quality/equipment?legalEntityId={Inspection.LegalEntityId}");

        if (equipment.Ok && equipment.Value is not null)
        {
            _equipment = equipment.Value
                .Where(x => x.Status is "active" or "in_calibration")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ToList();
        }

        if (!plan.Ok || plan.Value is null)
        {
            _problem = plan.Problem;
            _loading = false;
            return;
        }

        var revision = plan.Value.Revisions.FirstOrDefault(candidate => candidate.Id == Inspection.PlanRevisionId);

        if (revision is null)
        {
            _problem = new ApiProblem(
                "WEB_INSPECTION_REVISION_MISSING",
                UiText.T("The pinned inspection plan revision is no longer available."),
                404,
                new Dictionary<string, string>());
            _loading = false;
            return;
        }

        _characteristics = revision.Characteristics.ToList();
        _selectedSample = Enumerable.Range(1, _sampleCount)
            .FirstOrDefault(sampleNumber => !IsSampleComplete(sampleNumber), 1);
        _rows = BuildRows(_selectedSample);
        _loading = false;
        await RestoreDraftAsync();
    }

    private string DraftKey(int sampleNumber) => $"{Inspection.Id}:{sampleNumber}";

    private static string Limits(InspectionCharacteristic characteristic)
    {
        var lower = string.IsNullOrWhiteSpace(characteristic.LowerLimit) ? "" : characteristic.LowerLimit;
        var upper = string.IsNullOrWhiteSpace(characteristic.UpperLimit) ? "" : characteristic.UpperLimit;

        if (characteristic.CharacteristicType != "numeric" || (lower.Length == 0 && upper.Length == 0))
        {
            return Display.Label(characteristic.CharacteristicType);
        }

        return UiText.T("{0} to {1}", lower.Length == 0 ? "—" : lower, upper.Length == 0 ? "—" : upper);
    }

    private List<ResultRow> BuildRows(int sampleNumber)
    {
        var recorded = _results
            .Where(result => result.SampleNumber == sampleNumber)
            .Select(result => result.CharacteristicCode)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return _characteristics
            .Where(characteristic => !recorded.Contains(characteristic.Code))
            .Select(characteristic => new ResultRow(
                characteristic.Code,
                characteristic.Uom,
                Limits(characteristic),
                DefaultPassed,
                characteristic.CharacteristicType != "numeric"))
            .ToList();
    }

    private int RecordedCount(int sampleNumber) =>
        _results.Count(result => result.SampleNumber == sampleNumber);

    private bool IsSampleComplete(int sampleNumber) =>
        _characteristics.Count > 0 && RecordedCount(sampleNumber) >= _characteristics.Count;

    private bool SampleFailed(int sampleNumber) =>
        _results.Any(result => result.SampleNumber == sampleNumber && !result.Passed);

    private string SampleState(int sampleNumber) =>
        SampleFailed(sampleNumber)
            ? UiText.T("Failed")
            : IsSampleComplete(sampleNumber)
                ? UiText.T("Passed")
                : RecordedCount(sampleNumber) > 0
                    ? UiText.T("In progress")
                    : UiText.T("Pending");

    private string SampleTabClass(int sampleNumber) =>
        sampleNumber == _selectedSample
            ? "border-accent bg-accent text-accent-ink"
            : SampleFailed(sampleNumber)
                ? "border-danger-line bg-danger-bg text-danger-text"
                : IsSampleComplete(sampleNumber)
                    ? "border-success-line bg-success-bg text-success"
                    : "border-line-strong bg-surface text-muted hover:bg-surface-2";

    private async Task SelectSampleAsync(int sampleNumber)
    {
        if (_busy || sampleNumber == _selectedSample)
        {
            return;
        }

        _problem = null;
        await PersistDraftAsync();
        _selectedSample = sampleNumber;
        _rows = BuildRows(_selectedSample);
        await RestoreDraftAsync();
    }

    private async Task RestoreDraftAsync()
    {
        if (_rows.Count == 0)
        {
            return;
        }

        await CircuitClosed.IgnoreAsync(async () =>
        {
            var raw = await JS.InvokeAsync<string?>("mwShell.loadQualityDraft", DraftKey(_selectedSample));

            if (string.IsNullOrWhiteSpace(raw))
            {
                return;
            }

            var saved = JsonSerializer.Deserialize<List<SavedResult>>(raw, JsonOptions);

            if (saved is null)
            {
                return;
            }

            foreach (var row in _rows)
            {
                var match = saved.FirstOrDefault(candidate => string.Equals(candidate.Code, row.Code, StringComparison.OrdinalIgnoreCase));

                if (match is null)
                {
                    continue;
                }

                row.Measured = match.Measured ?? "";
                row.Observation = match.Observation ?? "";
                row.Passed = match.Passed;
            }
        });
    }

    private async Task PersistDraftAsync()
    {
        var draft = _rows
            .Select(row => new SavedResult(row.Code, row.Measured, row.Observation, row.Passed))
            .ToArray();
        var payload = JsonSerializer.Serialize(draft, JsonOptions);

        await CircuitClosed.IgnoreAsync(async () =>
            await JS.InvokeVoidAsync("mwShell.saveQualityDraft", DraftKey(_selectedSample), payload));
    }

    private async Task SetOutcomeAsync(ResultRow row, bool passed)
    {
        if (_busy)
        {
            return;
        }

        row.Passed = passed;
        await PersistDraftAsync();
    }

    private async Task RecordAsync()
    {
        if (_busy)
        {
            return;
        }

        _problem = null;
        var pending = _rows.ToList();

        if (pending.Count == 0)
        {
            return;
        }

        foreach (var row in pending)
        {
            if (row.IsObservationOnly && string.IsNullOrWhiteSpace(row.Observation))
            {
                _problem = new ApiProblem(
                    "WEB_RESULT_VALUE_REQUIRED",
                    UiText.T("{0}: enter an observation.", row.Code),
                    422,
                    new Dictionary<string, string> { ["observation"] = UiText.T("Observation required.") });
                return;
            }

            if (!row.IsObservationOnly && string.IsNullOrWhiteSpace(row.Measured) && string.IsNullOrWhiteSpace(row.Observation))
            {
                _problem = new ApiProblem(
                    "WEB_RESULT_VALUE_REQUIRED",
                    UiText.T("{0}: enter a measured value or an observation.", row.Code),
                    422,
                    new Dictionary<string, string> { ["measuredValue"] = UiText.T("Value or observation required.") });
                return;
            }
        }

        _busy = true;

        foreach (var row in pending)
        {
            var result = await Api.PostAsync<Inspection>(
                $"inspections/{Inspection.Id}/results",
                new
                {
                    characteristicCode = row.Code,
                    measuredValue = row.IsObservationOnly || string.IsNullOrWhiteSpace(row.Measured) ? null : row.Measured.Trim(),
                    uom = row.Uom,
                    observation = string.IsNullOrWhiteSpace(row.Observation) ? null : row.Observation.Trim(),
                    passed = row.Passed,
                    equipmentId = _equipmentId,
                    sampleNumber = _selectedSample,
                },
                ifMatch: _version);

            if (!result.Ok || result.Value is null)
            {
                _busy = false;
                _problem = result.Problem;
                var draftByCode = pending.ToDictionary(row => row.Code, StringComparer.OrdinalIgnoreCase);
                _rows = BuildRows(_selectedSample);

                foreach (var targetRow in _rows)
                {
                    if (!draftByCode.TryGetValue(targetRow.Code, out var draft))
                    {
                        continue;
                    }

                    targetRow.Measured = draft.Measured;
                    targetRow.Observation = draft.Observation;
                    targetRow.Passed = draft.Passed;
                }

                await PersistDraftAsync();
                return;
            }

            _version = result.Value.Version;
            _results = result.Value.Results.ToList();
        }

        _busy = false;
        _rows = BuildRows(_selectedSample);
        await CircuitClosed.IgnoreAsync(async () =>
            await JS.InvokeVoidAsync("mwShell.clearQualityDraft", DraftKey(_selectedSample)));

        if (Enumerable.Range(1, _sampleCount).All(IsSampleComplete))
        {
            await CircuitClosed.IgnoreAsync(async () =>
            {
                foreach (var sampleNumber in Enumerable.Range(1, _sampleCount))
                {
                    await JS.InvokeVoidAsync("mwShell.clearQualityDraft", DraftKey(sampleNumber));
                }
            });
            await OnCompleted.InvokeAsync(UiText.T("Results recorded on {0}.", Inspection.InspectionNumber));
            return;
        }

        var nextSample = Enumerable.Range(1, _sampleCount)
            .FirstOrDefault(sampleNumber => !IsSampleComplete(sampleNumber), _selectedSample);

        if (nextSample != 0 && nextSample != _selectedSample)
        {
            _selectedSample = nextSample;
            _rows = BuildRows(_selectedSample);
            await RestoreDraftAsync();
        }
    }

    private async Task CancelAsync()
    {
        if (_busy)
        {
            return;
        }

        await PersistDraftAsync();
        await OnCancel.InvokeAsync();
    }

    private sealed class ResultRow(string code, string uom, string limits, bool passed, bool isObservationOnly)
    {
        public string Code { get; } = code;

        public string Uom { get; } = uom;

        public string Limits { get; } = limits;

        public bool IsObservationOnly { get; } = isObservationOnly;

        public string Measured { get; set; } = "";

        public string Observation { get; set; } = "";

        public bool Passed { get; set; } = passed;
    }

    private sealed record SavedResult(string Code, string? Measured, string? Observation, bool Passed);
}
