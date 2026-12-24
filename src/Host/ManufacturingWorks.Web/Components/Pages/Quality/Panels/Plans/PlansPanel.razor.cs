using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality.Panels.Plans;

public partial class PlansPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<InspectionPlan> _plans = [];
    private string _planFilter = "";
    private string? _planStatusFilter;
    private InspectionPlan? _selectedPlan;
    private InspectionPlan? _revisionPlan;
    private Guid? _editingRevisionId;
    private PlanCreate? _planCreate;
    private string _revisionSamplingRule = "100%";
    private int? _revisionSampleSize;

    private string RevisionPanelTitle =>
        UiText.T("{0} · {1}", UiText.T(_editingRevisionId is null ? "Add revision" : "Edit revision"), _revisionPlan?.PlanNumber);
    private List<CharacteristicDraft> _revisionCharacteristics = [new()];
    private Guid? _loadedEntityId;

    private bool _canPlanManage => Session.HasPermission("quality.plan.manage");

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        _pageProblem = null;
        _actionProblem = null;
        _success = null;
        _selectedPlan = null;
        _revisionPlan = null;
        _planFilter = "";
        _planStatusFilter = null;

        if (EntityId is null)
        {
            _items = [];
            _plans = [];
            return;
        }

        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var items = await Api.GetAllAsync<Item>("items");
        var plans = await Api.GetAllAsync<InspectionPlan>($"inspection-plans?legalEntityId={entityId}");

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

        _items = items.Value;
        _plans = plans.Value;
    }

    private void SelectPlan(InspectionPlan plan) =>
        _selectedPlan = _selectedPlan?.Id == plan.Id ? null : plan;

    private static InspectionPlanRevision? CurrentRevision(InspectionPlan plan) =>
        plan.Revisions.FirstOrDefault(x => x.Id == plan.CurrentRevisionId);

    private static string RevisionLabel(InspectionPlan plan)
    {
        var current = CurrentRevision(plan);
        return current is null ? "—" : UiText.T("Revision {0}", current.RevisionNumber);
    }

    private List<(string Status, int Count)> PlanStatusGroups =>
        _plans.GroupBy(plan => plan.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<InspectionPlan> FilteredPlans
    {
        get
        {
            var scoped = _planStatusFilter is { } status
                ? _plans.Where(plan => plan.Status == status)
                : _plans;
            var query = _planFilter.Trim();
            return query.Length == 0
                ? scoped.OrderBy(plan => plan.PlanNumber, StringComparer.Ordinal).ToList()
                : scoped.Where(plan => MatchesPlan(plan, query))
                    .OrderBy(plan => plan.PlanNumber, StringComparer.Ordinal)
                    .ToList();
        }
    }

    private bool MatchesPlan(InspectionPlan plan, string query) =>
        plan.PlanNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || QualitySupport.ItemLabel(_items, plan.ItemId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(plan.SourceType).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(plan.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || CurrentRevision(plan)?.SamplingRule.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    private void AddRevisionCharacteristic() => _revisionCharacteristics.Add(new CharacteristicDraft());

    private void RemoveRevisionCharacteristic(CharacteristicDraft characteristic) => _revisionCharacteristics.Remove(characteristic);

    private void StartRevision(InspectionPlan plan)
    {
        _editingRevisionId = null;
        BeginRevision(plan);
    }

    private void StartEditRevision(InspectionPlan plan)
    {
        _editingRevisionId = plan.CurrentRevisionId;
        BeginRevision(plan);
    }

    private void BeginRevision(InspectionPlan plan)
    {
        _actionProblem = null;
        _selectedPlan = null;
        _revisionPlan = plan;
        var current = CurrentRevision(plan);

        if (current is null)
        {
            _revisionSamplingRule = "100%";
            _revisionSampleSize = null;
            _revisionCharacteristics = [new()];
            return;
        }

        _revisionSamplingRule = current.SamplingRule;
        _revisionSampleSize = current.SampleSize;
        _revisionCharacteristics = current.Characteristics
            .Select(x => new CharacteristicDraft
            {
                Code = x.Code,
                Uom = x.Uom,
                CharacteristicType = string.IsNullOrWhiteSpace(x.CharacteristicType) ? "numeric" : x.CharacteristicType,
                LowerLimit = x.LowerLimit ?? "",
                UpperLimit = x.UpperLimit ?? "",
                Precision = x.Precision,
            })
            .ToList();
    }

    private void CancelRevision()
    {
        _editingRevisionId = null;
        _revisionPlan = null;
        _revisionCharacteristics = [new()];
    }

    private async Task CreateRevisionAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_revisionPlan is not { } plan)
        {
            return;
        }

        if (!QualitySupport.TryCharacteristics(_revisionCharacteristics, out var characteristics, out var detail))
        {
            _actionProblem = QualitySupport.Missing("characteristics", detail);
            return;
        }

        if (_revisionSampleSize is < 1 or > 10000)
        {
            _actionProblem = QualitySupport.Missing("sampleSize", UiText.T("Sample size must be between 1 and 10000."));
            return;
        }

        _busy = true;
        var body = new { samplingRule = _revisionSamplingRule, sampleSize = _revisionSampleSize, characteristics };
        var result = _editingRevisionId is { } revisionId
            ? await Api.PutAsync<InspectionPlanRevision>(
                $"inspection-plans/{plan.Id}/revisions/{revisionId}",
                body,
                ifMatch: plan.Version)
            : await Api.PostAsync<InspectionPlanRevision>(
                $"inspection-plans/{plan.Id}/revisions",
                body,
                ifMatch: plan.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = _editingRevisionId is null
            ? UiText.T("Revision {0} of {1} activated.", result.Value.RevisionNumber, plan.PlanNumber)
            : UiText.T("Revision {0} of {1} updated.", result.Value.RevisionNumber, plan.PlanNumber);
        await LoadAsync();
        _selectedPlan = _plans.FirstOrDefault(x => x.Id == plan.Id);
        _editingRevisionId = null;
        _revisionPlan = null;
        _revisionSampleSize = null;
        _revisionCharacteristics = [new()];
    }

    private async Task PlanCreatedAsync(InspectionPlan plan)
    {
        _planCreate?.Close();
        _success = UiText.T("Inspection plan {0} created.", plan.PlanNumber);
        await LoadAsync();
    }

    private async Task DeactivatePlanAsync(InspectionPlan plan)
    {
        _busy = true;
        _actionProblem = null;
        _success = null;

        var result = await Api.PostAsync<InspectionPlan>(
            $"inspection-plans/{plan.Id}/deactivate",
            null,
            ifMatch: plan.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Inspection plan {0} deactivated.", plan.PlanNumber);
        await LoadAsync();
        _selectedPlan = _plans.FirstOrDefault(x => x.Id == plan.Id);
    }
}
