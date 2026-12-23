using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement;

public partial class ProcurementScope
{
    [Parameter] public Guid? Preselect { get; set; }

    [Parameter] public EventCallback<Guid?> OnEntityChanged { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private List<LegalEntity> _entities = [];
    private Guid? _entityId;
    private Guid? _appliedPreselect;

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            _loading = false;
            return;
        }

        _entities = entities.Value;
        _entityId = Preselect is { } preselected && _entities.Any(x => x.Id == preselected && x.Status == "active")
            ? preselected
            : await Scope.ResolveAsync(_entities);
        Scope.Remember(_entityId);
        _appliedPreselect = Preselect;
        _loading = false;
        await OnEntityChanged.InvokeAsync(_entityId);
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_loading || !Session.IsAuthenticated)
        {
            return;
        }

        if (Preselect == _appliedPreselect)
        {
            return;
        }

        _appliedPreselect = Preselect;

        if (Preselect is { } preselected && preselected != _entityId && _entities.Any(x => x.Id == preselected && x.Status == "active"))
        {
            _entityId = preselected;
            Scope.Remember(_entityId);
            await OnEntityChanged.InvokeAsync(_entityId);
        }
    }

    private async Task EntityChangedAsync()
    {
        Scope.Remember(_entityId);
        await OnEntityChanged.InvokeAsync(_entityId);
    }
}
