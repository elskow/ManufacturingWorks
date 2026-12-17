using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.WorkCenters;

public partial class WorkCentersPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public string Currency { get; set; } = "";

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _canDefinitionManage => Session.HasPermission("manufacturing.definition.manage");

    private IEnumerable<Facility> FacilitiesForEntity =>
        _facilities.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code);

    private bool _loading;
    private ApiProblem? _pageProblem;
    private List<WorkCenter> _workCenters = [];
    private List<Facility> _facilities = [];
    private Guid? _loadedEntityId;

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;
        _workCenters = [];
        _facilities = [];

        if (EntityId is not { } entityId)
        {
            _loading = false;
            return;
        }

        var centers = await Api.GetAllAsync<WorkCenter>($"work-centers?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!centers.Ok || centers.Value is null)
        {
            _pageProblem = centers.Problem;
            _loading = false;
            return;
        }

        var facilities = await Api.GetAllAsync<Facility>("facilities");

        if (EntityId != entityId)
        {
            return;
        }

        if (!facilities.Ok || facilities.Value is null)
        {
            _pageProblem = facilities.Problem;
            _loading = false;
            return;
        }

        _workCenters = centers.Value;
        _facilities = facilities.Value;
        _loading = false;
    }

    private async Task WorkCenterCreatedAsync(WorkCenter center)
    {
        await LoadAsync();
    }

    private string FacilityCode(Guid facilityId) =>
        _facilities.FirstOrDefault(x => x.Id == facilityId)?.Code ?? ShortId(facilityId);

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];

    private static string OverheadText(string percentage) =>
        decimal.TryParse(percentage, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? $"{value:0.##}%"
            : percentage;
}
