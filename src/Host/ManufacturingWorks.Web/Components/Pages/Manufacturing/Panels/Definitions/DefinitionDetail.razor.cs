using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Definitions;

public partial class DefinitionDetail
{
    [Parameter, EditorRequired] public ProductionDefinition Definition { get; set; } = default!;

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Facility> Facilities { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<ProductionDefinition> OnChanged { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private ApiProblem? _problem;
    private string? _notice;
    private bool _busy;
    private Guid? _revisionId;
    private ProductionDefinition? _detailed;
    private ProductionDefinition? _source;

    private ProductionDefinition Shown => _detailed ?? Definition;

    private IReadOnlyList<ProductionDefinitionRevision> Revisions => Shown.Revisions ?? [];

    private ProductionDefinitionRevision? SelectedRevision =>
        Revisions.FirstOrDefault(revision => revision.Id == _revisionId);

    private string ActiveRevisionCode =>
        Revisions.FirstOrDefault(revision => revision.Id == Shown.ActiveRevisionId)?.RevisionCode ?? "None";

    protected override async Task OnParametersSetAsync()
    {
        if (ReferenceEquals(_source, Definition) && Revisions.Count > 0)
        {
            return;
        }

        _source = Definition;
        _detailed = Definition;
        _problem = null;
        _notice = null;

        if (Definition.Revisions is not { Count: > 0 })
        {
            var loaded = await Api.GetAsync<ProductionDefinition>($"production-definitions/{Definition.Id}");

            if (!loaded.Ok || loaded.Value is null)
            {
                _problem = loaded.Problem;
                return;
            }

            _detailed = loaded.Value;
        }

        _revisionId = Shown.ActiveRevisionId
            ?? Revisions.OrderByDescending(revision => revision.EffectiveFrom).FirstOrDefault()?.Id;
    }

    private Task CloseAsync() => OnClose.InvokeAsync();

    private async Task ActivateAsync()
    {
        if (SelectedRevision is not { } revision)
        {
            return;
        }

        _problem = null;
        _notice = null;
        _busy = true;

        var result = await Api.PostAsync<ProductionDefinition>(
            $"production-definitions/{Shown.Id}/activate-revision",
            new { revisionId = revision.Id });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _notice = $"Revision {revision.RevisionCode} is now active.";
        await OnChanged.InvokeAsync(result.Value);
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string FacilityCode(Guid facilityId) =>
        Facilities.FirstOrDefault(x => x.Id == facilityId)?.Code ?? ShortId(facilityId);

    private string WorkCenterLabel(Guid workCenterId) =>
        WorkCenters.FirstOrDefault(x => x.Id == workCenterId)?.Name ?? ShortId(workCenterId);

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];
}
