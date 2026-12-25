using Blazicons;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing;

public partial class Manufacturing
{
    [Parameter] public string? Section { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "order")]
    public Guid? OrderPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private WorkspaceScope Scope { get; set; } = null!;

    [Inject] private NavigationManager Nav { get; set; } = null!;

    private sealed record WorkspaceCard(
        string Slug,
        string Title,
        string Category,
        string Description,
        SvgIcon Icon);

    private static readonly IReadOnlyList<WorkspaceCard> Workspaces =
    [
        new(
            "definitions",
            "Production definitions",
            "Engineering",
            "Configure bills of material, operation routings, and active production versions.",
            Lucide.Layers),
        new(
            "work-centers",
            "Work centers",
            "Shop floor",
            "Manage machine and labor capacities, setup times, and hourly cost rates.",
            Lucide.Wrench),
        new(
            "orders",
            "Production orders",
            "Execution",
            "Release shop-floor orders, issue components, record output, and close runs.",
            Lucide.Factory),
        new(
            "material-planning",
            "Material planning",
            "Planning",
            "Review net requirements, component shortages, and planned replenishment orders.",
            Lucide.ListChecks)
    ];

    private static readonly string[] KnownSections =
    [
        "definitions", "work-centers", "orders", "material-planning"
    ];

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private List<LegalEntity> _entities = [];
    private Guid? _entityId;

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private string? EntityCurrency =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.BaseCurrency;

    private string PageSubtitle => CurrentSection switch
    {
        "definitions" => UiText.T("Bills of material, routings, and the version each item builds from."),
        "work-centers" => UiText.T("Machines and labor, their capacity, and the hourly rates production costs use."),
        "orders" => UiText.T("Release shop-floor orders, report output, and close the run."),
        "material-planning" => UiText.T("Net requirements and replenishment suggestions across the planning horizon."),
        _ => UiText.T("Four workspaces for one legal entity, from the bill of material to the finished run.")
    };

    private bool IsSection(string name) => CurrentSection == name;

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadEntitiesAsync();

        if (EntityPreselect is { } preselected && _entities.Any(x => x.Id == preselected && x.Status == "active"))
        {
            _entityId = preselected;
        }
        else if (Scope.LegalEntityId is { } remembered && _entities.Any(x => x.Id == remembered && x.Status == "active"))
        {
            _entityId = remembered;
        }
        else
        {
            _entityId = await PreferredEntityAsync() ?? await Scope.ResolveAsync(_entities);
        }

        Scope.Remember(_entityId);

        _loading = false;
    }

    private async Task<Guid?> PreferredEntityAsync()
    {
        foreach (var entity in _entities.Where(x => x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal))
        {
            var orders = await Api.GetAsync<Page<ProductionOrder>>($"production-orders?legalEntityId={entity.Id}&limit=1");

            if (orders.Ok && orders.Value is { Items.Count: > 0 })
            {
                return entity.Id;
            }

            var definitions = await Api.GetAsync<Page<ProductionDefinition>>($"production-definitions?legalEntityId={entity.Id}&limit=1");

            if (definitions.Ok && definitions.Value is { Items.Count: > 0 })
            {
                return entity.Id;
            }
        }

        return null;
    }

    protected override void OnParametersSet()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        if (EntityPreselect is { } preselected
            && preselected != _entityId
            && _entities.Any(x => x.Id == preselected && x.Status == "active"))
        {
            _entityId = preselected;
        }
    }

    private async Task LoadEntitiesAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(entities.Problem);
            return;
        }

        _entities = entities.Value;
    }

    private void EntityChanged()
    {
        Scope.Remember(_entityId);

        if (_entityId is not { } entityId)
        {
            return;
        }

        var section = CurrentSection is null ? "" : $"/{CurrentSection}";
        Nav.NavigateTo($"/manufacturing{section}?entity={entityId}", replace: true);
    }
}