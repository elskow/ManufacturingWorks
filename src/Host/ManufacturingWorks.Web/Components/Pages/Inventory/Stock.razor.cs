using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory;

public partial class Stock
{
    [Parameter] public string? Section { get; set; }

    [SupplyParameterFromQuery(Name = "entity")] public Guid? EntityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "warehouse")] public Guid? WarehousePreselect { get; set; }

    [SupplyParameterFromQuery(Name = "location")] public Guid? LocationPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "item")] public Guid? ItemPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "lot")] public Guid? LotPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "serial")] public Guid? SerialPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "status")] public string? StatusPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "quantity")] public string? QuantityPreselect { get; set; }

    [SupplyParameterFromQuery(Name = "reversalOf")] public Guid? ReversalOfPreselect { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Inject] private WorkspaceScope Scope { get; set; } = default!;

    private static readonly string[] KnownSections =
    [
        "availability", "balances", "ledger", "cost-layers", "adjustments",
        "cycle-counts", "transfers", "reservations", "pick-tasks", "reconciliation", "settings",
    ];

    private static readonly JsonSerializerOptions ScopeJson = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private string? CurrentSection => Section is null
        ? null
        : KnownSections.FirstOrDefault(x => string.Equals(x, Section, StringComparison.OrdinalIgnoreCase));

    private bool IsSection(string name) => CurrentSection == name;

    private bool _loading = true;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private string _preselectSignature = "";
    private bool _scopeFromQuery;
    private bool _restoredScope;
    private string? _pendingPanelId;
    private ElementReference _entitySelect;
    private bool _scopeBusy;
    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);

    private List<LegalEntity> _entities = [];
    private List<Warehouse> _warehouses = [];
    private List<Item> _items = [];
    private List<StorageLocation> _locations = [];
    private readonly Dictionary<Guid, string> _entityLocationCodes = [];
    private List<BusinessPartner> _consignmentPartners = [];
    private bool _consignmentAvailable;
    private string _ownershipFilter = "owned";
    private Guid? _ownerPartyFilterId;

    private Guid? _entityId;
    private Guid? _warehouseId;
    private Guid? _locationId;
    private Guid? _itemFilterId;

    private InventorySettings? _inventorySettings;
    private List<StockAvailabilityRow> _availability = [];
    private List<StockBalanceRow> _balances = [];

    private int _availabilityVersion;
    private int _balancesVersion;
    private int _ledgerVersion;
    private int _valuationVersion;
    private int _adjustmentsVersion;
    private int _cycleCountsVersion;
    private int _transfersVersion;
    private int _reservationsVersion;
    private int _reconciliationVersion;
    private int _pickTasksVersion;

    private bool CanUseConsignment => _consignmentAvailable && _consignmentPartners.Count > 0;

    private IReadOnlyList<BusinessPartner> ConsignmentPartners => _consignmentPartners;

    private IEnumerable<Item> ActiveItems => _items.Where(x => x.IsActive).OrderBy(x => x.Code);

    private string EntityCurrency =>
        _entities.FirstOrDefault(entity => entity.Id == _entityId)?.BaseCurrency ?? "";

    private string ApprovalThresholdLabel => UiText.T("1% of the on-hand value of the affected stock key");

    private List<Warehouse> WarehousesForEntity =>
        _warehouses
            .Where(x => x.LegalEntityId == _entityId && x.Status == "active")
            .OrderBy(x => x.Code)
            .ToList();

    private string EntityLabel =>
        _entities.FirstOrDefault(x => x.Id == _entityId) is { } entity
            ? $"{ "${entity.Code} · ${entity.Name}" }"
            : UiText.T("No legal entity");

    private string EntityTimeZone =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.TimeZone ?? "";

    private Guid? DefaultToWarehouseId =>
        WarehousesForEntity.FirstOrDefault(x => x.Id != _warehouseId)?.Id;

    private string PreselectSignature =>
        $"{ "${EntityPreselect}|${WarehousePreselect}|${LocationPreselect}|${ItemPreselect}|${LotPreselect}|${SerialPreselect}|${StatusPreselect}|${QuantityPreselect}|${ReversalOfPreselect}" }";

    private string? ScopeError =>
        FieldError("scope-entity") ?? FieldError("scope-warehouse") ?? FieldError("scope-location");

    private string? FieldError(string fieldId) =>
        _fieldErrors.TryGetValue(fieldId, out var message) ? message : null;

    private string? FieldAriaInvalid(string fieldId) =>
        FieldError(fieldId) is null ? null : "true";

    private void ClearFieldErrors() => _fieldErrors.Clear();

    private async Task ShowScopeFieldErrorAsync((string FieldId, string Message) error)
    {
        _fieldErrors.Clear();
        _fieldErrors[error.FieldId] = error.Message;

        await CircuitClosed.IgnoreInteropAsync(
            () => JS.InvokeVoidAsync("mwShell.focusById", error.FieldId).AsTask());
    }

    private void SetPageProblem(ApiProblem? problem) => _pageProblem = problem;

    private void SetActionProblem(ApiProblem? problem) => _actionProblem = problem;

    private void SetSuccess(string? success) => _success = success;

    private void BalancesChanged(IReadOnlyList<StockBalanceRow> balances) => _balances = balances.ToList();

    private void AvailabilityChanged(IReadOnlyList<StockAvailabilityRow> availability) => _availability = availability.ToList();

    private void InventorySettingsChanged(InventorySettings? settings) => _inventorySettings = settings;

    private void OpenPanelRequested(string panelId)
    {
        _pendingPanelId = panelId;
        StateHasChanged();
    }

    private async Task FocusEntityScopeRequestedAsync() => await FocusEntityScopeAsync();

    private void RefreshAllViewsRequested() => BumpAllViews();

    private void RefreshBalancesLedgerRequested()
    {
        _balancesVersion++;
        _ledgerVersion++;
    }

    private void RefreshValuationRequested() => _valuationVersion++;

    private void BumpAllViews()
    {
        _availabilityVersion++;
        _balancesVersion++;
        _ledgerVersion++;
        _valuationVersion++;
        _adjustmentsVersion++;
        _cycleCountsVersion++;
        _transfersVersion++;
        _reservationsVersion++;
        _reconciliationVersion++;
        _pickTasksVersion++;
    }

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated)
        {
            return;
        }

        await LoadReferenceAsync();

        if (_pageProblem is null && _entities.Count > 0)
        {
            _scopeFromQuery = EntityPreselect is not null
                || WarehousePreselect is not null
                || LocationPreselect is not null;
            await ApplyParametersAsync();
        }

        _loading = false;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (_loading)
        {
            return;
        }

        if (PreselectSignature == _preselectSignature)
        {
            return;
        }

        await ApplyParametersAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!Session.IsAuthenticated || _loading)
        {
            return;
        }

        if (!_restoredScope && !_scopeFromQuery)
        {
            _restoredScope = true;

            if (await RestoreScopeAsync())
            {
                StateHasChanged();
            }
        }

        if (_pendingPanelId is not { } panelId)
        {
            return;
        }

        _pendingPanelId = null;

        await CircuitClosed.IgnoreInteropAsync(
            () => JS.InvokeVoidAsync("mwShell.openCreatePanel", panelId).AsTask());
    }

    private async Task LoadReferenceAsync()
    {
        var entities = await Api.GetAllAsync<LegalEntity>("legal-entities");

        if (!entities.Ok || entities.Value is null)
        {
            _pageProblem = entities.Problem;
            return;
        }

        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        var items = await Api.GetAllAsync<Item>("items");

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        _entities = entities.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        _warehouses = warehouses.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        _items = items.Value.OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase).ToList();
        await LoadConsignmentPartnersAsync();
    }

    private async Task LoadConsignmentPartnersAsync()
    {
        _consignmentPartners = [];
        _consignmentAvailable = false;
        var partners = await Api.GetAllAsync<BusinessPartner>("business-partners");

        if (!partners.Ok || partners.Value is null)
        {
            _ownershipFilter = "owned";
            _ownerPartyFilterId = null;
            return;
        }

        _consignmentPartners = partners.Value
            .Where(partner => partner.IsActive && partner.IsSupplier)
            .OrderBy(partner => partner.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _consignmentAvailable = true;

        if (!CanUseConsignment)
        {
            _ownershipFilter = "owned";
            _ownerPartyFilterId = null;
        }
        else if (_ownershipFilter == "consignment")
        {
            _ownerPartyFilterId ??= _consignmentPartners[0].Id;
        }
    }

    private async Task LoadEntityLocationsAsync()
    {
        _entityLocationCodes.Clear();

        if (_entityId is not { } entityId)
        {
            return;
        }

        foreach (var warehouse in _warehouses.Where(x => x.LegalEntityId == entityId))
        {
            var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouse.Id}/storage-locations");

            if (!result.Ok || result.Value is null)
            {
                _pageProblem = result.Problem;
                continue;
            }

            foreach (var location in result.Value)
            {
                _entityLocationCodes[location.Id] = location.Code;
            }
        }
    }

    private async Task LoadLocationsAsync(Guid? locationOverride = null)
    {
        _locationId = null;
        _locations = [];

        if (_warehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        foreach (var location in result.Value)
        {
            _entityLocationCodes[location.Id] = location.Code;
        }

        _locations = result.Value
            .Where(x => x.Status == "active")
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _locationId = _locations.FirstOrDefault(x => x.Id == locationOverride)?.Id
            ?? _locations.FirstOrDefault(x => x.IsDefault)?.Id
            ?? _locations.FirstOrDefault()?.Id;
    }

    private async Task RunScopeChangeAsync(Func<Task> change)
    {
        if (_scopeBusy)
        {
            return;
        }

        _scopeBusy = true;
        ClearFieldErrors();
        StateHasChanged();

        try
        {
            await change();
        }
        finally
        {
            _scopeBusy = false;
            StateHasChanged();
        }
    }

    private async Task PersistScopeAsync()
    {
        if (!Session.IsAuthenticated || (!_scopeFromQuery && !_restoredScope))
        {
            return;
        }

        await CircuitClosed.IgnoreInteropAsync(async () =>
        {
            var value = JsonSerializer.Serialize(new SavedScope(_entityId, _warehouseId, _locationId, _itemFilterId));
            await JS.InvokeVoidAsync("mwScope.set", "mw-stock-scope", value);
        });
    }

    private async Task FocusEntityScopeAsync()
    {
        await _entitySelect.FocusAsync();
    }

    private string WarehouseCode(Guid? warehouseId) =>
        warehouseId is null
            ? "—"
            : _warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? "—";

    private string LocationCode(Guid locationId) =>
        _entityLocationCodes.TryGetValue(locationId, out var code) ? code : "—";

    private string OwnerOptionLabel(BusinessPartner partner) => $"{partner.Code} · {partner.Name}";

    private async Task ApplyParametersAsync()
    {
        _pageProblem = null;
        var activeEntities = _entities.Where(x => x.Status == "active").ToList();
        var targetEntity = EntityPreselect is { } preselectedEntity
            && activeEntities.Any(x => x.Id == preselectedEntity)
                ? preselectedEntity
                : _entityId is { } currentEntity && activeEntities.Any(x => x.Id == currentEntity)
                    ? currentEntity
                    : await Scope.ResolveAsync(activeEntities);
        var entityChanged = targetEntity != _entityId;
        _entityId = targetEntity;
        Scope.Remember(_entityId);

        if (entityChanged || _entityLocationCodes.Count == 0)
        {
            await LoadEntityLocationsAsync();
        }

        var warehouses = WarehousesForEntity;
        var targetWarehouse = WarehousePreselect is { } preselectedWarehouse
            && warehouses.Any(x => x.Id == preselectedWarehouse)
                ? preselectedWarehouse
                : entityChanged ? null : _warehouseId;
        if (targetWarehouse is null || warehouses.All(x => x.Id != targetWarehouse))
        {
            targetWarehouse = warehouses.FirstOrDefault()?.Id;
        }

        var warehouseChanged = targetWarehouse != _warehouseId;
        _warehouseId = targetWarehouse;

        if (entityChanged || warehouseChanged || _locations.Count == 0)
        {
            await LoadLocationsAsync(LocationPreselect);
        }
        else if (LocationPreselect is { } preselectedLocation
            && _locations.Any(x => x.Id == preselectedLocation))
        {
            _locationId = preselectedLocation;
        }

        if (entityChanged)
        {
            _itemFilterId = null;
        }

        if (ItemPreselect is { } preselectedItem && _items.Any(x => x.Id == preselectedItem))
        {
            _itemFilterId = preselectedItem;
        }

        BumpAllViews();
        await PersistScopeAsync();
        _preselectSignature = PreselectSignature;
    }

    private Task EntityScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        Scope.Remember(_entityId);
        _itemFilterId = null;
        _success = null;
        _actionProblem = null;
        await LoadEntityLocationsAsync();
        _warehouseId = WarehousesForEntity.FirstOrDefault()?.Id;
        await LoadLocationsAsync();
        BumpAllViews();
        await PersistScopeAsync();
    });

    private Task WarehouseScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        _success = null;
        _actionProblem = null;
        await LoadLocationsAsync();
        BumpAllViews();
        await PersistScopeAsync();
    });

    private Task LocationScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        _success = null;
        _actionProblem = null;
        _availabilityVersion++;
        _ledgerVersion++;
        await PersistScopeAsync();
    });

    private Task OwnershipScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        _success = null;
        _actionProblem = null;

        if (!CanUseConsignment)
        {
            _ownershipFilter = "owned";
            _ownerPartyFilterId = null;
        }
        else if (_ownershipFilter == "consignment")
        {
            _ownerPartyFilterId ??= _consignmentPartners[0].Id;
        }
        else
        {
            _ownerPartyFilterId = null;
        }

        BumpAllViews();
        await PersistScopeAsync();
    });

    private Task ItemFilterChangedAsync() => RunScopeChangeAsync(async () =>
    {
        _ledgerVersion++;
        _balancesVersion++;
        await PersistScopeAsync();
    });

    private async Task<bool> RestoreScopeAsync()
    {
        string? raw;

        try
        {
            raw = await JS.InvokeAsync<string?>("mwScope.get", "mw-stock-scope");
        }
        catch (JSException)
        {
            return false;
        }
        catch (JSDisconnectedException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        SavedScope? saved;

        try
        {
            saved = JsonSerializer.Deserialize<SavedScope>(raw, ScopeJson);
        }
        catch (JsonException)
        {
            return false;
        }

        if (saved is null)
        {
            return false;
        }

        var workspaceEntity = Scope.LegalEntityId is { } scopedEntity
            && _entities.Any(entity => entity.Id == scopedEntity && entity.Status == "active")
                ? scopedEntity
                : saved.EntityId is { } savedEntityId
                    && _entities.Any(entity => entity.Id == savedEntityId && entity.Status == "active")
                        ? savedEntityId
                        : (Guid?)null;

        if (workspaceEntity is not { } savedEntity)
        {
            return false;
        }

        var entityChanged = savedEntity != _entityId;

        if (!entityChanged
            && saved.WarehouseId == _warehouseId
            && saved.LocationId == _locationId
            && saved.ItemId == _itemFilterId)
        {
            return false;
        }

        if (entityChanged)
        {
            _entityId = savedEntity;
            Scope.Remember(_entityId);
            _itemFilterId = null;
            await LoadEntityLocationsAsync();
        }

        var desiredWarehouse = saved.WarehouseId is { } savedWarehouse
            && WarehousesForEntity.Any(x => x.Id == savedWarehouse)
                ? savedWarehouse
                : _warehouseId ?? WarehousesForEntity.FirstOrDefault()?.Id;
        var warehouseChanged = desiredWarehouse != _warehouseId;
        _warehouseId = desiredWarehouse;

        if (entityChanged || warehouseChanged)
        {
            await LoadLocationsAsync(saved.LocationId);
        }
        else if (saved.LocationId is { } savedLocation && _locations.Any(x => x.Id == savedLocation))
        {
            _locationId = savedLocation;
        }

        if (saved.ItemId is { } savedItem && _items.Any(x => x.Id == savedItem))
        {
            _itemFilterId = savedItem;
        }

        BumpAllViews();
        _preselectSignature = PreselectSignature;
        return true;
    }

    private sealed record SavedScope(Guid? EntityId, Guid? WarehouseId, Guid? LocationId, Guid? ItemId);
}
