using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders;

public partial class ProductionOrderCreate
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<ProductionDefinition> Definitions { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IEnumerable<Facility> Facilities { get; set; } = [];

    [Parameter] public EventCallback<ProductionOrder> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private bool _busy;
    private bool _initialized;
    private ApiProblem? _problem;
    private Guid? _loadedEntityId;
    private Guid? _newDefinitionId;
    private Guid? _newFacilityId;
    private string _newQuantity = "";
    private string _newStart = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private string _newFinish = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private IEnumerable<ProductionDefinition> ActiveDefinitions =>
        Definitions.Where(x => x.Status == "active" && x.ActiveRevisionId is not null).OrderBy(x => x.Code, StringComparer.Ordinal);

    private ProductionDefinition? SelectedDefinition =>
        ActiveDefinitions.FirstOrDefault(x => x.Id == _newDefinitionId);

    protected override void OnParametersSet()
    {
        if (_initialized && _loadedEntityId == EntityId)
        {
            return;
        }

        _initialized = true;
        _loadedEntityId = EntityId;
        _problem = null;
        _newDefinitionId = null;
        _newFacilityId = Facilities.FirstOrDefault()?.Id;
        _newQuantity = "";
        _newStart = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _newFinish = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private void DefinitionChanged()
    {
        if (SelectedDefinition?.FacilityId is { } facilityId)
        {
            _newFacilityId = facilityId;
        }
    }

    private async Task CreateOrderAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId || _newFacilityId is not { } facilityId)
        {
            _problem = Missing("facilityId", UiText.T("Choose a production definition and a facility."));
            return;
        }

        if (SelectedDefinition is not { } definition)
        {
            _problem = Missing("definitionRevisionIds", UiText.T("Choose an active production definition."));
            return;
        }

        if (definition.ActiveRevisionId is not { } revisionId)
        {
            _problem = Missing("definitionRevisionIds", UiText.T("The definition has no active revision."));
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == definition.ItemId);

        if (item is null)
        {
            _problem = Missing("outputItemId", UiText.T("The definition's item is no longer in this list."));
            return;
        }

        if (!TryQuantity(_newQuantity, out var quantity))
        {
            _problem = Missing("plannedQuantity", UiText.T("Enter a quantity greater than zero."));
            return;
        }

        if (!DateOnly.TryParse(_newStart, CultureInfo.InvariantCulture, out _)
            || !DateOnly.TryParse(_newFinish, CultureInfo.InvariantCulture, out _))
        {
            _problem = Missing("plannedStart", UiText.T("Enter planned start and finish dates as yyyy-MM-dd."));
            return;
        }

        _busy = true;

        Dictionary<string, object?> definitionRevisionIds = string.Equals(definition.ProductionModel, "process", StringComparison.Ordinal)
            ? new Dictionary<string, object?> { ["formulaRevisionId"] = revisionId }
            : new Dictionary<string, object?> { ["bomRevisionId"] = revisionId, ["routingRevisionId"] = revisionId };

        var result = await Api.PostAsync<ProductionOrder>(
            "production-orders",
            new
            {
                legalEntityId = entityId,
                facilityId,
                outputItemId = definition.ItemId,
                plannedQuantity = new { value = quantity, uom = item.BaseUom },
                productionModel = definition.ProductionModel,
                definitionRevisionIds,
                plannedStart = _newStart,
                plannedFinish = _newFinish
            },
            idempotencyKey: NewKey("production_order"));

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _newQuantity = "";
        await OnCreated.InvokeAsync(result.Value);
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "create-production-order");
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
