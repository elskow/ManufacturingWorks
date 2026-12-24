using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Valuation;

public partial class ValuationPanel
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


    [Parameter] public InventorySettings? InventorySettings { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private List<InventoryStandardCost> _standardCosts = [];
    private bool _standardCostsLoading;
    private Guid? _standardCostItemId;
    private string _standardCostAmount = "";
    private int _standardCostVersion;
    private bool _savingStandardCost;
    private List<InventoryCostLayer> _costLayers = [];
    private string? _costLayersCursor;
    private bool _costLayersTruncated;
    private bool _costLayersLoading;
    private bool _costLayersLoadingMore;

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

    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);

    private string? FieldError(string fieldId) =>
        _fieldErrors.TryGetValue(fieldId, out var message) ? message : null;

    private string? FieldAriaInvalid(string fieldId) =>
        FieldError(fieldId) is null ? null : "true";

    private string? FieldAriaDescribedBy(string fieldId) =>
        FieldError(fieldId) is null ? null : $"{fieldId}-error";

    private async Task ShowFieldErrorAsync(string fieldId, string message)
    {
        _fieldErrors.Clear();

        if (fieldId.StartsWith("scope-", StringComparison.Ordinal))
        {
            await OnScopeError.InvokeAsync((fieldId, message));
            return;
        }

        _fieldErrors[fieldId] = message;

        await CircuitClosed.IgnoreInteropAsync(
            () => JS.InvokeVoidAsync("mwShell.focusById", fieldId).AsTask());
    }

    private void ClearFieldErrors() => _fieldErrors.Clear();

    private bool CanAdjust => Session.HasPermission("inventory.adjust.manage");

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code);

    private async Task LoadCostLayersAsync()
    {
        _costLayers = [];
        _costLayersCursor = null;
        _costLayersTruncated = false;

        if (EntityId is not { } entityId)
        {
            return;
        }

        _costLayersLoading = true;

        try
        {
            var result = await Api.GetAsync<Page<InventoryCostLayer>>(CostLayersPath(entityId, null));

            if (!result.Ok || result.Value is null)
            {
                SetActionProblem(result.Problem);
                return;
            }

            _costLayers = result.Value.Items.ToList();
            _costLayersCursor = result.Value.Meta.NextCursor;
            _costLayersTruncated = result.Value.Meta.HasMore;
        }
        finally
        {
            _costLayersLoading = false;
        }
    }

    private async Task LoadMoreCostLayersAsync()
    {
        if (EntityId is not { } entityId || _costLayersCursor is not { } cursor || _costLayersLoadingMore)
        {
            return;
        }

        SetActionProblem(null);
        _costLayersLoadingMore = true;
        var result = await Api.GetAsync<Page<InventoryCostLayer>>(CostLayersPath(entityId, cursor));
        _costLayersLoadingMore = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        _costLayers.AddRange(result.Value.Items);
        _costLayersCursor = result.Value.Meta.NextCursor;
        _costLayersTruncated = result.Value.Meta.HasMore;
    }

    private async Task LoadStandardCostsAsync()
    {
        _standardCosts = [];

        if (EntityId is not { } entityId)
        {
            return;
        }

        _standardCostsLoading = true;
        var result = await Api.GetAllAsync<InventoryStandardCost>($"inventory-standard-costs?legalEntityId={entityId}");
        _standardCostsLoading = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        _standardCosts = result.Value
            .OrderBy(x => x.ItemCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ItemId)
            .ToList();
    }

    private async Task StandardCostItemChangedAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
        ClearFieldErrors();
        var existing = _standardCosts.FirstOrDefault(x => x.ItemId == _standardCostItemId);
        _standardCostAmount = existing?.UnitCost.Amount ?? "";
        _standardCostVersion = existing?.Version ?? 0;
        await Task.CompletedTask;
    }

    private async Task EditStandardCostAsync(InventoryStandardCost cost)
    {
        _standardCostItemId = cost.ItemId;
        _standardCostAmount = cost.UnitCost.Amount;
        _standardCostVersion = cost.Version;
        SetActionProblem(null);
        SetSuccess(null);
        ClearFieldErrors();
        await Task.CompletedTask;
    }

    private async Task SaveStandardCostAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
        ClearFieldErrors();

        if (EntityId is not { } entityId || !CanAdjust)
        {
            return;
        }

        if (_standardCostItemId is not { } itemId)
        {
            await ShowFieldErrorAsync("standard-cost-item", UiText.T("Choose an item."));
            return;
        }

        if (!decimal.TryParse(_standardCostAmount.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var unitCost)
            || unitCost < 0m)
        {
            await ShowFieldErrorAsync("standard-cost-amount", UiText.T("Enter a non-negative standard unit cost."));
            return;
        }

        var existing = _standardCosts.FirstOrDefault(x => x.ItemId == itemId);
        var ifMatch = existing?.Version ?? _standardCostVersion;
        _savingStandardCost = true;
        var result = await Api.PutAsync<InventoryStandardCost>(
            $"inventory-standard-costs/{itemId}?legalEntityId={entityId}",
            new
            {
                unitCost = new
                {
                    amount = _standardCostAmount.Trim(),
                    currency = EntityCurrency,
                },
            },
            ifMatch > 0 ? ifMatch : null);
        _savingStandardCost = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);

            if (result.Problem?.Fields.TryGetValue("unitCost", out var unitCostError) == true)
            {
                await ShowFieldErrorAsync("standard-cost-amount", unitCostError);
            }

            return;
        }

        var saved = result.Value;
        var index = _standardCosts.FindIndex(x => x.ItemId == saved.ItemId);

        if (index >= 0)
        {
            _standardCosts[index] = saved;
        }
        else
        {
            _standardCosts.Add(saved);
        }

        _standardCosts = _standardCosts
            .OrderBy(x => x.ItemCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ItemId)
            .ToList();
        _standardCostVersion = saved.Version;
        _standardCostAmount = saved.UnitCost.Amount;
        SetSuccess(saved.RevaluationPending
            ? UiText.T("Standard cost saved for {0} at {1}; revaluation accounting is pending.", saved.ItemCode, Display.Money(saved.UnitCost))
            : UiText.T("Standard cost saved for {0} at {1} (version {2}).", saved.ItemCode, Display.Money(saved.UnitCost), saved.Version));
    }

    private string CostLayersPath(Guid entityId, string? cursor)
    {
        var path = $"inventory-cost-layers?legalEntityId={entityId}&remainingOnly=true&limit=100";

        if (WarehouseId is { } warehouseId)
        {
            path += $"&warehouseId={warehouseId}";
        }

        if (ItemFilterId is { } itemId)
        {
            path += $"&itemId={itemId}";
        }

        if (!string.IsNullOrWhiteSpace(cursor))
        {
            path += $"&cursor={Uri.EscapeDataString(cursor)}";
        }

        return path;
    }

    private string ItemCode(Guid itemId) =>
        Items.FirstOrDefault(x => x.Id == itemId)?.Code ?? "";

    private string WarehouseLabel(Guid warehouseId) =>
        Warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? ShortId(warehouseId);

    private string LocationCode(Guid locationId) =>
        EntityLocationCodes.TryGetValue(locationId, out var code) ? code : "—";

    private string LotCode(Guid? lotId, string? code) =>
        !string.IsNullOrWhiteSpace(code) ? code : lotId is null ? "—" : "—";

    private string SerialCode(Guid? serialId, string? code) =>
        !string.IsNullOrWhiteSpace(code) ? code : serialId is null ? "—" : "—";

    private static string TimestampZone(DateTimeOffset? value, string timeZone) =>
        Display.TimestampInZoneWithOffset(value, timeZone);

    private string OwnershipLabel(string? ownership, Guid? ownerPartyId)
    {
        if (!string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase))
        {
            return UiText.T("Owned");
        }

        var partner = ownerPartyId is { } id
            ? ConsignmentPartners.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        return partner is null
            ? UiText.T("Consignment · {0}", ShortId(ownerPartyId ?? Guid.Empty))
            : UiText.T("Consignment · {0} · {1}", partner.Code, partner.Name);
    }

    private static string OwnershipBadgeClass(string? ownership) =>
        Display.BadgeToneClass(string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase) ? "info" : "neutral");

    private static string ShortId(Guid id) => id.ToString()[..8];

    private string? _loadedScopeSignature;
    private string? _loadedSignature;

    protected override async Task OnParametersSetAsync()
    {
        var scopeSignature = $"{ "${EntityId}|${WarehouseId}|${LocationId}" }";
        var scopeChanged = _loadedScopeSignature is not null && _loadedScopeSignature != scopeSignature;
        _loadedScopeSignature = scopeSignature;

        if (scopeChanged)
        {
            ClearFieldErrors();
            _standardCostItemId = null;
            _standardCostAmount = "";
            _standardCostVersion = 0;
        }

        var signature = $"{ "${EntityId}|${WarehouseId}|${ItemFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadCostLayersAsync();
        await LoadStandardCostsAsync();
    }
}
