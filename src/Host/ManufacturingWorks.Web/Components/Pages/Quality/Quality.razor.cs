using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Quality;

public partial class Quality
{
    [Parameter] public string? Section { get; set; }

    [SupplyParameterFromQuery(Name = "entity")]
    public Guid? EntityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "inspection")]
    public Guid? InspectionPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "certificate")]
    public Guid? CertificatePreselect { get; set; }

    [SupplyParameterFromQuery(Name = "nonconformance")]
    public Guid? NonconformancePreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    private static readonly string[] KnownSections =
    [
        "plans", "inspections", "certificates", "nonconformances", "reason-codes", "corrective-actions", "equipment",
    ];

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private string EntityTimezone =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.TimeZone ?? "";

    private bool IsSection(string name) => CurrentSection == name;

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private List<LegalEntity> _entities = [];
    private Guid? _entityId;

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadEntitiesAsync();

        _entityId = EntityPreselect is { } preselected && _entities.Any(x => x.Id == preselected && x.Status == "active")
            ? preselected
            : await Scope.ResolveAsync(_entities);
        Scope.Remember(_entityId);

        _loading = false;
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
            Scope.Remember(_entityId);
        }
    }

    private void EntityChanged()
    {
        Scope.Remember(_entityId);
        _pageProblem = null;

        if (_entityId is not { } entityId)
        {
            return;
        }

        var section = CurrentSection is null ? "" : $"/{CurrentSection}";
        Nav.NavigateTo($"/quality{section}?entity={entityId}", replace: true);
    }

    private async Task LoadEntitiesAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        _entities = entities.Value;
    }
}
