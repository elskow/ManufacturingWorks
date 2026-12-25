using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Definitions;

public partial class DefinitionsPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool _loading;
    private ApiProblem? _pageProblem;
    private List<ProductionDefinition> _definitions = [];
    private List<Item> _items = [];
    private List<Facility> _facilities = [];
    private List<WorkCenter> _workCenters = [];
    private ProductionDefinition? _selectedDefinition;
    private Guid? _loadedEntityId;

    private bool CanDefinitionManage => Session.HasPermission("manufacturing.bom.manage") || Session.HasPermission("manufacturing.formula.manage");

    private IReadOnlyList<Facility> FacilitiesForEntity =>
        _facilities.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal).ToList();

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
        _definitions = [];
        _items = [];
        _facilities = [];
        _workCenters = [];
        _selectedDefinition = null;

        if (EntityId is not { } entityId)
        {
            _loading = false;
            return;
        }

        var definitions = await Api.GetAllAsync<ProductionDefinition>($"production-definitions?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!definitions.Ok || definitions.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(definitions.Problem);
            _loading = false;
            return;
        }

        var items = await Api.GetAllAsync<Item>("items");

        if (EntityId != entityId)
        {
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(items.Problem);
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
            _pageProblem = ManufacturingProblems.Humanize(facilities.Problem);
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
            _pageProblem = ManufacturingProblems.Humanize(centers.Problem);
            _loading = false;
            return;
        }

        _definitions = definitions.Value;
        _items = items.Value;
        _facilities = facilities.Value;
        _workCenters = centers.Value;
        _selectedDefinition = _selectedDefinition is { } selected
            ? _definitions.FirstOrDefault(x => x.Id == selected.Id)
            : null;
        _loading = false;
    }

    private void SelectDefinition(ProductionDefinition definition) =>
        _selectedDefinition = _selectedDefinition?.Id == definition.Id ? null : definition;

    private async Task DefinitionCreatedAsync(ProductionDefinition definition)
    {
        await LoadAsync();
        _selectedDefinition = _definitions.FirstOrDefault(x => x.Id == definition.Id);
    }

    private async Task DefinitionChangedAsync(ProductionDefinition definition)
    {
        await LoadAsync();
        _selectedDefinition = _definitions.FirstOrDefault(x => x.Id == definition.Id) ?? definition;
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string FacilityCode(Guid facilityId) =>
        _facilities.FirstOrDefault(x => x.Id == facilityId)?.Code ?? ShortId(facilityId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
