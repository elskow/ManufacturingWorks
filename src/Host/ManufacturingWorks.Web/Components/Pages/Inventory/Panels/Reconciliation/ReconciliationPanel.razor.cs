using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Reconciliation;

public partial class ReconciliationPanel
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


    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;


    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private StockReconciliation? _reconciliation;
    private ApiProblem? _reconciliationProblem;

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



    private async Task LoadReconciliationAsync()
    {
        _reconciliation = null;
        _reconciliationProblem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAsync<StockReconciliation>(
            $"stock-reconciliation?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            _reconciliationProblem = result.Problem;
            return;
        }

        _reconciliationProblem = null;
        _reconciliation = result.Value;
    }

    private IEnumerable<StockReconciliationBalanceRow> DiscrepantBalances =>
        _reconciliation?.Balances.Where(row => !row.Matches) ?? [];

    private IEnumerable<StockReconciliationValuationRow> DiscrepantValuations =>
        _reconciliation?.Valuations.Where(row => !row.Matches) ?? [];

    private IEnumerable<StockReconciliationLayerRow> DiscrepantLayers =>
        _reconciliation?.Layers.Where(row => !row.Matches) ?? [];

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString() : $"{item.Code} · {item.Name}";
    }

    private static string TimestampZone(DateTimeOffset? value, string timeZone) =>
        Display.TimestampInZoneWithOffset(value, timeZone);

    private string? _loadedSignature;

    protected override async Task OnParametersSetAsync()
    {
        var signature = $"{ "${EntityId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadReconciliationAsync();
    }
}
