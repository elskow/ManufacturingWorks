using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.PickTasks;

public partial class PickTasksPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public Guid? WarehouseId { get; set; }

    [Parameter] public Guid? LocationId { get; set; }

    [Parameter] public Guid? ItemFilterId { get; set; }

    [Parameter] public string OwnershipFilter { get; set; } = "owned";

    [Parameter] public Guid? OwnerPartyFilterId { get; set; }

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public bool ScopeBusy { get; set; }

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter] public Dictionary<Guid, string> EntityLocationCodes { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> ConsignmentPartners { get; set; } = [];

    [Parameter] public bool CanUseConsignment { get; set; }

    [Parameter] public string EntityLabel { get; set; } = "";

    [Parameter] public string EntityCurrency { get; set; } = "";

    [Parameter] public string EntityTimeZone { get; set; } = "";

    [Parameter] public EventCallback<ApiProblem?> OnPageProblemChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> OnSuccessChanged { get; set; }

    [Parameter] public EventCallback OnRefreshAllRequested { get; set; }

    [Parameter] public EventCallback<(string FieldId, string Message)> OnScopeError { get; set; }

    [Parameter] public EventCallback OnFocusEntityScope { get; set; }

    [Parameter] public EventCallback OnRefreshBalancesLedgerRequested { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;




    private List<PickTask> _pickTasks = [];
    private Guid? _pickItemId;
    private string _pickQuantity = "";
    private bool _pickBusy;

    private void SetPageProblem(ApiProblem? problem)
    {
        _ = OnPageProblemChanged.InvokeAsync(problem);
    }

    private void SetActionProblem(ApiProblem? problem)
    {
        _ = OnActionProblemChanged.InvokeAsync(problem);
    }

    private void SetSuccess(string? success)
    {
        _ = OnSuccessChanged.InvokeAsync(success);
    }

    private async Task RefreshAllViewsAsync() => await OnRefreshAllRequested.InvokeAsync();


    private bool CanPick => Session.HasPermission("inventory.stock.post");

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code);

    private async Task LoadPickTasksAsync()
    {
        if (EntityId is not { } entityId)
        {
            _pickTasks = [];
            return;
        }

        var result = await Api.GetAllAsync<PickTask>($"pick-tasks?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            _pickTasks = [];
            return;
        }

        _pickTasks = result.Value.ToList();
    }

    private Task ApplyPickScanAsync(ItemScanMatch match)
    {
        SetActionProblem(null);
        _pickItemId = match.Item.Id;
        return Task.CompletedTask;
    }

    private async Task CreatePickTaskAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);

        if (EntityId is not { } entityId || WarehouseId is not { } warehouseId || _pickItemId is not { } itemId)
        {
            SetActionProblem(Missing("pickTask", UiText.T("Choose a legal entity, warehouse, and item.")));
            return;
        }

        if (!decimal.TryParse(_pickQuantity.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            SetActionProblem(Missing("quantity", UiText.T("Enter a pick quantity greater than zero.")));
            return;
        }

        _pickBusy = true;

        var result = await Api.PostAsync<PickTask>(
            "pick-tasks",
            new
            {
                legalEntityId = entityId,
                warehouseId,
                itemId,
                quantity,
            },
            idempotencyKey: $"pick-task-{Guid.NewGuid():N}");

        _pickBusy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Pick task {0} created with {1} directed line(s).", result.Value.Number, result.Value.Lines.Count));
        _pickQuantity = "";
        await LoadPickTasksAsync();
    }

    private async Task CompletePickTaskAsync(PickTask task)
    {
        SetActionProblem(null);
        SetSuccess(null);
        _pickBusy = true;

        var result = await Api.PostAsync<PickTask>(
            $"pick-tasks/{task.Id}/complete",
            new
            {
                lines = task.Lines.Select(line => new
                {
                    lineId = line.Id,
                    pickedQuantity = line.Quantity.Value,
                }).ToList(),
            },
            idempotencyKey: $"pick-complete-{Guid.NewGuid():N}");

        _pickBusy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Pick task {0} completed and posted to stock.", task.Number));
        await LoadPickTasksAsync();
        await RefreshBalancesLedgerAsync();
    }

    private async Task CancelPickTaskAsync(PickTask task)
    {
        SetActionProblem(null);
        SetSuccess(null);
        _pickBusy = true;

        var result = await Api.PostAsync<PickTask>(
            $"pick-tasks/{task.Id}/cancel",
            new { reason = UiText.T("Cancelled from the stock workspace.") },
            idempotencyKey: $"pick-cancel-{Guid.NewGuid():N}");

        _pickBusy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Pick task {0} cancelled.", task.Number));
        await LoadPickTasksAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString() : $"{item.Code} · {item.Name}";
    }

    private string WarehouseLabel(Guid warehouseId) =>
        Warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? ShortId(warehouseId);

    private string LocationLabel(Guid locationId) =>
        Locations.FirstOrDefault(x => x.Id == locationId)?.Code ?? ShortId(locationId);

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private static string ShortId(Guid id) => id.ToString()[..8];

    private string? _loadedSignature;

    protected override async Task OnParametersSetAsync()
    {
        var signature = $"{ "${EntityId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadPickTasksAsync();
    }

    private async Task RefreshBalancesLedgerAsync() => await OnRefreshBalancesLedgerRequested.InvokeAsync();
}
