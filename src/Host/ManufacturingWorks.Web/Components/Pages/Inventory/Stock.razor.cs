using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory;

public partial class Stock : IDisposable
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

    private static readonly string[] StockStatuses =
    [
        "available", "quality_hold", "blocked", "scrap",
    ];

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";

    private static readonly ReasonOption[] ReasonOptions =
    [
        new("cycle_count", "Cycle count correction", "Use after a physical count found a difference."),
        new("damaged", "Damaged or spoiled", "Stock is no longer usable."),
        new("found", "Stock found", "Unrecorded stock was located."),
        new("lost", "Stock lost or missing", "Stock cannot be located."),
        new("receiving_error", "Receiving correction", "Correct a goods receipt quantity."),
        new("issue_error", "Issue correction", "Correct an issue or consumption quantity."),
        new("recount", "Recount correction", "Correct an earlier count entry."),
        new("other", "Other", "Enter a short reason code."),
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
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private string? _exportNote;
    private bool _exporting;
    private bool _ledgerLoadingMore;
    private string _preselectSignature = "";
    private bool _scopeFromQuery;
    private bool _restoredScope;
    private string? _pendingPanelId;
    private ElementReference _entitySelect;

    private List<LegalEntity> _entities = [];
    private List<Warehouse> _warehouses = [];
    private List<Item> _items = [];
    private List<StorageLocation> _locations = [];
    private List<StorageLocation> _toLocations = [];
    private readonly Dictionary<Guid, string> _entityLocationCodes = [];
    private readonly Dictionary<Guid, string> _lotCodes = [];
    private readonly Dictionary<Guid, string> _serialCodes = [];
    private List<BusinessPartner> _consignmentPartners = [];
    private bool _consignmentAvailable;
    private string _ownershipFilter = "owned";
    private Guid? _ownerPartyFilterId;

    private Guid? _entityId;
    private Guid? _warehouseId;
    private Guid? _locationId;
    private Guid? _itemFilterId;
    private Guid? _toWarehouseId;
    private Guid? _toLocationId;

    private List<PickTask> _pickTasks = [];
    private Guid? _pickItemId;
    private string _pickQuantity = "";
    private bool _pickBusy;

    private List<StockAvailabilityRow> _availability = [];
    private bool _availabilityTruncated;
    private List<StockBalanceRow> _balances = [];
    private List<StockLedgerEntry> _ledger = [];
    private string? _ledgerCursor;
    private bool _ledgerTruncated;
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
    private bool _ledgerLoading;
    private int _ledgerPageSize = 20;
    private DateTime? _ledgerFromDate;
    private DateTime? _ledgerToDate;
    private string _ledgerStatus = "";
    private string _ledgerSort = "occurred";
    private bool _ledgerSortDescending = true;
    private string _availabilitySearch = "";
    private string _availabilitySort = "item";
    private bool _availabilitySortDescending;
    private string _balanceSearch = "";
    private bool _showZeroBalances;
    private string _balanceSort = "item";
    private bool _balanceSortDescending;
    private bool _scopeBusy;
    private InventorySettings? _inventorySettings;
    private bool _settingsLoading;
    private bool _savingSettings;
    private string _settingsTransitDays = "";
    private string _settingsReservationDays = "";
    private string _settingsValuationMethod = "moving_average";
    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);
    private List<Reservation> _reservations = [];

    private StockReconciliation? _reconciliation;

    private ApiProblem? _reconciliationProblem;
    private List<StockTransfer> _transfers = [];
    private List<CycleCount> _cycleCounts = [];
    private List<StockAdjustment> _adjustments = [];
    private bool _transfersOverdueOnly;

    private CreatePanel? _adjustPanel;
    private Guid? _adjustItemId;
    private string _adjustStatus = "available";
    private string _adjustOwnership = "owned";
    private Guid? _adjustOwnerPartyId;
    private string _adjustQuantity = "";
    private string _adjustReason = "";
    private string _adjustReasonOther = "";
    private Guid? _adjustLotId;
    private List<LotView> _adjustLots = [];
    private Guid? _adjustSerialId;
    private List<SerialView> _adjustSerials = [];
    private string? _adjustKey;
    private bool _adjustReview;
    private Guid? _adjustReversalOf;

    private CreatePanel? _countPanel;
    private List<CountLineDraft> _countLines = [new()];
    private string? _countKey;
    private bool _countReview;

    private CreatePanel? _transferPanel;
    private Guid? _transferItemId;
    private string _transferQuantity = "";
    private string _transferFromOwnership = "owned";
    private Guid? _transferFromOwnerPartyId;
    private string _transferToOwnership = "owned";
    private Guid? _transferToOwnerPartyId;
    private Guid? _transferLotId;
    private List<LotView> _transferLots = [];
    private Guid? _transferSerialId;
    private List<SerialView> _transferSerials = [];
    private string? _transferKey;

    private CreatePanel? _reservationPanel;
    private Guid? _reservationItemId;
    private string _reservationQuantity = "";
    private string _reservationOwnership = "owned";
    private Guid? _reservationOwnerPartyId;
    private Guid? _reservationLotId;
    private List<LotView> _reservationLots = [];
    private Guid? _reservationSerialId;
    private List<SerialView> _reservationSerials = [];
    private string _demandSearch = "";
    private List<ReservationDemand> _demandOptions = [];
    private ReservationDemand? _selectedDemand;
    private string _demandKey = "";
    private bool _demandLoading;
    private ApiProblem? _demandProblem;
    private CancellationTokenSource? _demandSearchCts;
    private string? _reservationKey;

    private CreatePanel? _genealogyPanel;
    private string _genealogyCode = "";
    private string _genealogySearchError = "";
    private List<LotView> _genealogyLots = [];
    private Guid? _genealogyLotId;
    private string _genealogyDirection = "backward";
    private LotGenealogyGraph? _genealogyGraph;
    private ApiProblem? _genealogyProblem;
    private bool _genealogySearching;
    private bool _genealogyLoading;
    private bool _genealogySearched;
    private readonly Dictionary<Guid, string> _genealogyLotCodes = [];

    private bool CanAdjust => Session.HasPermission("inventory.adjust.manage");

    private bool CanApproveAdjustments => Session.HasPermission("inventory.adjust.approve");

    private bool CanTransfer => Session.HasPermission("inventory.transfer.manage");

    private bool CanReserve => Session.HasPermission("inventory.reservation.manage");

    private bool CanPick => Session.HasPermission("inventory.stock.post");

    private bool CanUseConsignment => _consignmentAvailable && _consignmentPartners.Count > 0;

    private IReadOnlyList<BusinessPartner> ConsignmentPartners => _consignmentPartners;

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private static string ShortId(Guid id) => id.ToString()[..8];

    private string WarehouseLabel(Guid warehouseId) =>
        _warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? ShortId(warehouseId);

    private string LocationLabel(Guid locationId) =>
        _locations.FirstOrDefault(x => x.Id == locationId)?.Code ?? ShortId(locationId);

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
            ? $"{entity.Code} · {entity.Name}"
            : UiText.T("No legal entity");

    private string EntityTimeZone =>
        _entities.FirstOrDefault(x => x.Id == _entityId)?.TimeZone ?? "";

    private bool ScopeReady => _entityId is not null && _warehouseId is not null && _locationId is not null;

    private bool TransferReady =>
        ScopeReady && _transferItemId is not null && _toWarehouseId is not null && _toLocationId is not null;

    private bool ReservationReady =>
        ScopeReady && _reservationItemId is not null && _selectedDemand is not null;

    private IReadOnlyList<StockAvailabilityRow> DisplayedAvailability
    {
        get
        {
            var query = _availability.AsEnumerable();

            if (_itemFilterId is { } itemId)
            {
                query = query.Where(row => row.ItemId == itemId);
            }

            var search = _availabilitySearch.Trim();

            if (search.Length > 0)
            {
                query = query.Where(row =>
                    ItemLabel(row.ItemId).Contains(search, StringComparison.OrdinalIgnoreCase)
                    || LotCode(row.LotId, row.LotCode).Contains(search, StringComparison.OrdinalIgnoreCase)
                    || SerialCode(row.SerialId, row.SerialCode).Contains(search, StringComparison.OrdinalIgnoreCase)
                    || LocationCode(row.StorageLocationId).Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            IEnumerable<StockAvailabilityRow> sorted = _availabilitySort switch
            {
                "location" => query.OrderBy(row => LocationCode(row.StorageLocationId), StringComparer.OrdinalIgnoreCase),
                "lot" => query.OrderBy(row => row.LotCode ?? "", StringComparer.OrdinalIgnoreCase),
                "serial" => query.OrderBy(row => row.SerialCode ?? "", StringComparer.OrdinalIgnoreCase),
                "onhand" => query.OrderBy(row => row.OnHand.Amount),
                "reserved" => query.OrderBy(row => row.Reserved.Amount),
                "quality" => query.OrderBy(row => row.QualityHeld.Amount),
                "blocked" => query.OrderBy(row => row.Blocked.Amount),
                "intransit" => query.OrderBy(row => row.InTransit.Amount),
                "available" => query.OrderBy(row => row.Available.Amount),
                _ => query.OrderBy(row => ItemCode(row.ItemId), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => LocationCode(row.StorageLocationId), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.LotCode ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(row => row.SerialCode ?? "", StringComparer.OrdinalIgnoreCase),
            };

            return (_availabilitySortDescending ? sorted.Reverse() : sorted).ToList();
        }
    }

    private IReadOnlyList<StockBalanceRow> DisplayedBalances
    {
        get
        {
            if (!ScopeReady)
            {
                return [];
            }

            var query = _balances
                .Where(balance => balance.WarehouseId == _warehouseId
                    && balance.StorageLocationId == _locationId
                    && (_itemFilterId is null || balance.ItemId == _itemFilterId));

            if (!_showZeroBalances)
            {
                query = query.Where(balance => balance.Quantity.Amount != 0m);
            }

            var search = _balanceSearch.Trim();

            if (search.Length > 0)
            {
                query = query.Where(balance =>
                    ItemLabel(balance.ItemId).Contains(search, StringComparison.OrdinalIgnoreCase)
                    || (balance.LotCode?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (balance.SerialCode?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
                    || Display.Label(balance.StockStatus).Contains(search, StringComparison.OrdinalIgnoreCase));
            }

            IEnumerable<StockBalanceRow> sorted = _balanceSort switch
            {
                "warehouse" => query.OrderBy(balance => WarehouseCode(balance.WarehouseId), StringComparer.OrdinalIgnoreCase),
                "location" => query.OrderBy(balance => LocationCode(balance.StorageLocationId), StringComparer.OrdinalIgnoreCase),
                "lot" => query.OrderBy(balance => balance.LotCode ?? "", StringComparer.OrdinalIgnoreCase),
                "serial" => query.OrderBy(balance => balance.SerialCode ?? "", StringComparer.OrdinalIgnoreCase),
                "status" => query.OrderBy(balance => balance.StockStatus, StringComparer.Ordinal),
                "ownership" => query.OrderBy(balance => balance.Ownership, StringComparer.Ordinal),
                "quantity" => query.OrderBy(balance => balance.Quantity.Amount),
                "unitcost" => query.OrderBy(balance => balance.UnitCost.AmountValue),
                "value" => query.OrderBy(balance => balance.Value.AmountValue),
                _ => query.OrderBy(balance => ItemCode(balance.ItemId), StringComparer.OrdinalIgnoreCase)
                    .ThenBy(balance => balance.StockStatus, StringComparer.Ordinal)
                    .ThenBy(balance => balance.LotCode ?? "", StringComparer.OrdinalIgnoreCase)
                    .ThenBy(balance => balance.SerialCode ?? "", StringComparer.OrdinalIgnoreCase),
            };

            return (_balanceSortDescending ? sorted.Reverse() : sorted).ToList();
        }
    }

    private IReadOnlyList<StockLedgerEntry> DisplayedLedger
    {
        get
        {
            IEnumerable<StockLedgerEntry> sorted = _ledgerSort switch
            {
                "item" => _ledger.OrderBy(entry => ItemCode(entry.ItemId), StringComparer.OrdinalIgnoreCase),
                "location" => _ledger.OrderBy(entry => LocationCode(entry.StorageLocationId), StringComparer.OrdinalIgnoreCase),
                "status" => _ledger.OrderBy(entry => entry.StockStatus, StringComparer.Ordinal),
                "quantity" => _ledger.OrderBy(entry => entry.Quantity.Amount),
                "unitcost" => _ledger.OrderBy(entry => entry.UnitCost.AmountValue),
                "value" => _ledger.OrderBy(entry => entry.Value.AmountValue),
                "source" => _ledger.OrderBy(entry => entry.Source.DocumentNumber ?? "", StringComparer.OrdinalIgnoreCase),
                "actor" => _ledger.OrderBy(entry => entry.ActorEmail ?? entry.ActorUserId.ToString(), StringComparer.OrdinalIgnoreCase),
                _ => _ledger.OrderBy(entry => entry.OccurredAt),
            };

            return (_ledgerSortDescending ? sorted.Reverse() : sorted).ToList();
        }
    }

    private IReadOnlyList<StockTransfer> DisplayedTransfers =>
        !ScopeReady
            ? []
            : _transfers
                .Where(transfer =>
                    ((transfer.FromWarehouseId == _warehouseId && transfer.FromStorageLocationId == _locationId)
                        || (transfer.ToWarehouseId == _warehouseId && transfer.ToStorageLocationId == _locationId))
                    && (_itemFilterId is null || transfer.ItemId == _itemFilterId)
                    && (MatchesOwnershipFilter(transfer.FromOwnership, transfer.FromOwnerPartyId)
                        || MatchesOwnershipFilter(transfer.ToOwnership, transfer.ToOwnerPartyId)))
                .OrderByDescending(transfer => transfer.IssuedAt)
                .ToList();

    private IReadOnlyList<Reservation> DisplayedReservations =>
        !ScopeReady
            ? []
            : _reservations
                .Where(reservation => reservation.WarehouseId == _warehouseId
                    && reservation.StorageLocationId == _locationId
                    && (_itemFilterId is null || reservation.ItemId == _itemFilterId)
                    && MatchesOwnershipFilter(reservation.Ownership, reservation.OwnerPartyId))
                .OrderByDescending(reservation => reservation.CreatedAt)
                .ToList();

    private IReadOnlyList<StockAdjustment> DisplayedAdjustments =>
        !ScopeReady
            ? []
            : _adjustments
                .Where(adjustment => adjustment.WarehouseId == _warehouseId
                    && adjustment.StorageLocationId == _locationId
                    && (_itemFilterId is null || adjustment.ItemId == _itemFilterId)
                    && MatchesOwnershipFilter(adjustment.Ownership, adjustment.OwnerPartyId))
                .OrderByDescending(adjustment => adjustment.PostedAt)
                .ToList();

    private IReadOnlyList<CycleCount> DisplayedCycleCounts =>
        !ScopeReady
            ? []
            : _cycleCounts
                .Where(count => count.WarehouseId == _warehouseId
                    && count.StorageLocationId == _locationId
                    && (_itemFilterId is null || count.Lines.Any(line => line.ItemId == _itemFilterId))
                    && count.Lines.Any(line => MatchesOwnershipFilter(line.Ownership, line.OwnerPartyId)))
                .OrderByDescending(count => count.CountedAt)
                .ToList();

    private Item? SelectedAdjustItem => _items.FirstOrDefault(x => x.Id == _adjustItemId);

    private string AdjustUom => SelectedAdjustItem?.BaseUom ?? "";

    private decimal AdjustCurrentQuantity =>
        StockKeyQuantity(
            _adjustItemId,
            _adjustStatus,
            _adjustLotId,
            _adjustSerialId,
            NormalizedOwnership(_adjustOwnership),
            NormalizedOwnerPartyId(_adjustOwnership, _adjustOwnerPartyId));

    private decimal? AdjustDelta =>
        TryParseDecimal(_adjustQuantity, out var delta) ? delta : null;

    private decimal? AdjustResultingQuantity =>
        AdjustDelta is { } delta ? AdjustCurrentQuantity + delta : null;

    private string AdjustReasonResolved =>
        _adjustReason == "other" ? _adjustReasonOther.Trim() : _adjustReason;

    private Item? SelectedTransferItem => _items.FirstOrDefault(x => x.Id == _transferItemId);

    private string TransferUom => SelectedTransferItem?.BaseUom ?? "";

    private decimal TransferAvailable =>
        AvailableQuantity(_transferItemId, _transferLotId, _transferSerialId);

    private Item? SelectedReservationItem => _items.FirstOrDefault(x => x.Id == _reservationItemId);

    private string ReservationUom => SelectedReservationItem?.BaseUom ?? "";

    private decimal ReservationAvailable =>
        AvailableQuantity(_reservationItemId, _reservationLotId, _reservationSerialId);

    private IReadOnlyList<ReservationDemand> DemandOptionsForDisplay
    {
        get
        {
            if (_selectedDemand is not { } selected)
            {
                return _demandOptions;
            }

            var key = DemandKey(selected);

            return _demandOptions.Any(option => DemandKey(option) == key)
                ? _demandOptions
                : [selected, .. _demandOptions];
        }
    }

    private string PreselectSignature =>
        $"{EntityPreselect}|{WarehousePreselect}|{LocationPreselect}|{ItemPreselect}|{LotPreselect}|{SerialPreselect}|{StatusPreselect}|{QuantityPreselect}|{ReversalOfPreselect}";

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

    public void Dispose()
    {
        _demandSearchCts?.Cancel();
        _demandSearchCts?.Dispose();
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

        if (CanAdjust && (entityChanged || _inventorySettings?.LegalEntityId != _entityId))
        {
            await LoadInventorySettingsAsync();
        }
        else if (!CanAdjust)
        {
            _inventorySettings = null;
            _settingsTransitDays = "";
            _settingsReservationDays = "";
        }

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

        _toWarehouseId = WarehousesForEntity.FirstOrDefault(x => x.Id != _warehouseId)?.Id;
        await ToWarehouseChangedAsync();

        if (entityChanged)
        {
            ResetTransientFormState();
            _itemFilterId = null;
            _standardCostItemId = null;
            _standardCostAmount = "";
            _standardCostVersion = 0;
        }

        if (ItemPreselect is { } preselectedItem && _items.Any(x => x.Id == preselectedItem))
        {
            _itemFilterId = preselectedItem;
        }

        await ApplyFormPreselectsAsync();
        await LoadViewsAsync();
        await LoadDemandOptionsAsync();
        await PersistScopeAsync();
        _preselectSignature = PreselectSignature;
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

    private async Task ToWarehouseChangedAsync()
    {
        _toLocationId = null;
        _toLocations = [];

        if (_toWarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        foreach (var location in result.Value)
        {
            _entityLocationCodes[location.Id] = location.Code;
        }

        _toLocations = result.Value
            .Where(x => x.Status == "active")
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _toLocationId = _toLocations.FirstOrDefault(x => x.IsDefault)?.Id ?? _toLocations.FirstOrDefault()?.Id;
    }

    private async Task LoadViewsAsync()
    {
        await LoadAvailabilityAsync();
        await LoadBalancesAsync();
        await LoadLedgerAsync();
        await LoadCostLayersAsync();
        await LoadStandardCostsAsync();
        await LoadReservationsAsync();
        await LoadTransfersAsync();
        await LoadCycleCountsAsync();
        await LoadAdjustmentsAsync();
        await LoadPickTasksAsync();
        await LoadReconciliationAsync();
    }

    private async Task LoadPickTasksAsync()
    {
        if (_entityId is not { } entityId)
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
        _actionProblem = null;
        _pickItemId = match.Item.Id;
        return Task.CompletedTask;
    }

    private async Task ApplyCountScanAsync(ItemScanMatch match)
    {
        _actionProblem = null;
        var line = _countLines.FirstOrDefault(candidate => candidate.ItemId is null);

        if (line is null)
        {
            line = new CountLineDraft { Ownership = DefaultFormOwnership(), OwnerPartyId = DefaultFormOwnerPartyId() };
            _countLines.Add(line);
        }

        line.ItemId = match.Item.Id;
        await CountLineItemChangedAsync(line);
    }

    private async Task CreatePickTaskAsync()
    {
        _actionProblem = null;
        _success = null;

        if (_entityId is not { } entityId || _warehouseId is not { } warehouseId || _pickItemId is not { } itemId)
        {
            _actionProblem = Missing("pickTask", UiText.T("Choose a legal entity, warehouse, and item."));
            return;
        }

        if (!decimal.TryParse(_pickQuantity.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            _actionProblem = Missing("quantity", UiText.T("Enter a pick quantity greater than zero."));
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
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Pick task {0} created with {1} directed line(s).", result.Value.Number, result.Value.Lines.Count);
        _pickQuantity = "";
        await LoadPickTasksAsync();
    }

    private async Task CompletePickTaskAsync(PickTask task)
    {
        _actionProblem = null;
        _success = null;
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
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Pick task {0} completed and posted to stock.", task.Number);
        await LoadPickTasksAsync();
        await LoadBalancesAsync();
        await LoadLedgerAsync();
    }

    private async Task CancelPickTaskAsync(PickTask task)
    {
        _actionProblem = null;
        _success = null;
        _pickBusy = true;

        var result = await Api.PostAsync<PickTask>(
            $"pick-tasks/{task.Id}/cancel",
            new { reason = UiText.T("Cancelled from the stock workspace.") },
            idempotencyKey: $"pick-cancel-{Guid.NewGuid():N}");

        _pickBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Pick task {0} cancelled.", task.Number);
        await LoadPickTasksAsync();
    }

    private IEnumerable<StockReconciliationBalanceRow> DiscrepantBalances =>
        _reconciliation?.Balances.Where(row => !row.Matches) ?? [];

    private IEnumerable<StockReconciliationValuationRow> DiscrepantValuations =>
        _reconciliation?.Valuations.Where(row => !row.Matches) ?? [];

    private IEnumerable<StockReconciliationLayerRow> DiscrepantLayers =>
        _reconciliation?.Layers.Where(row => !row.Matches) ?? [];

    private async Task LoadCostLayersAsync()
    {
        _costLayers = [];
        _costLayersCursor = null;
        _costLayersTruncated = false;

        if (_entityId is not { } entityId)
        {
            return;
        }

        _costLayersLoading = true;

        try
        {
            var result = await Api.GetAsync<Page<InventoryCostLayer>>(CostLayersPath(entityId, null));

            if (!result.Ok || result.Value is null)
            {
                _actionProblem = result.Problem;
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
        if (_entityId is not { } entityId || _costLayersCursor is not { } cursor || _costLayersLoadingMore)
        {
            return;
        }

        _actionProblem = null;
        _costLayersLoadingMore = true;
        var result = await Api.GetAsync<Page<InventoryCostLayer>>(CostLayersPath(entityId, cursor));
        _costLayersLoadingMore = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _costLayers.AddRange(result.Value.Items);
        _costLayersCursor = result.Value.Meta.NextCursor;
        _costLayersTruncated = result.Value.Meta.HasMore;
    }

    private async Task LoadStandardCostsAsync()
    {
        _standardCosts = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        _standardCostsLoading = true;
        var result = await Api.GetAllAsync<InventoryStandardCost>($"inventory-standard-costs?legalEntityId={entityId}");
        _standardCostsLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _standardCosts = result.Value
            .OrderBy(x => x.ItemCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ItemId)
            .ToList();
    }

    private async Task StandardCostItemChangedAsync()
    {
        _actionProblem = null;
        _success = null;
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
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();
        await Task.CompletedTask;
    }

    private async Task SaveStandardCostAsync()
    {
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();

        if (_entityId is not { } entityId || !CanAdjust)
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
            _actionProblem = result.Problem;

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
        _success = saved.RevaluationPending
            ? UiText.T("Standard cost saved for {0} at {1}; revaluation accounting is pending.", saved.ItemCode, Display.Money(saved.UnitCost))
            : UiText.T("Standard cost saved for {0} at {1} (version {2}).", saved.ItemCode, Display.Money(saved.UnitCost), saved.Version);
    }

    private string CostLayersPath(Guid entityId, string? cursor)
    {
        var path = $"inventory-cost-layers?legalEntityId={entityId}&remainingOnly=true&limit=100";

        if (_warehouseId is { } warehouseId)
        {
            path += $"&warehouseId={warehouseId}";
        }

        if (_itemFilterId is { } itemId)
        {
            path += $"&itemId={itemId}";
        }

        if (!string.IsNullOrWhiteSpace(cursor))
        {
            path += $"&cursor={Uri.EscapeDataString(cursor)}";
        }

        return path;
    }

    private async Task LoadReconciliationAsync()
    {
        _reconciliation = null;
        _reconciliationProblem = null;

        if (_entityId is not { } entityId)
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

    private async Task LoadAvailabilityAsync()
    {
        _availability = [];
        _availabilityTruncated = false;

        if (_entityId is not { } entityId || _locationId is not { } locationId)
        {
            return;
        }

        var path = $"stock-availability?legalEntityId={entityId}&storageLocationId={locationId}&limit=200&{OwnershipQuery()}";

        if (_warehouseId is { } warehouseId)
        {
            path += $"&warehouseId={warehouseId}";
        }

        var result = await Api.GetAsync<Page<StockAvailabilityRow>>(path);

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _availability = result.Value.Items.ToList();
        _availabilityTruncated = result.Value.Meta.HasMore;
    }

    private async Task LoadBalancesAsync()
    {
        _balances = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entityId}&{OwnershipQuery()}");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _balances = result.Value;
    }

    private async Task LoadLedgerAsync()
    {
        if (_entityId is not { } entityId)
        {
            _ledger = [];
            _ledgerTruncated = false;
            _ledgerCursor = null;
            return;
        }

        _ledgerLoading = true;

        try
        {
            _ledger = [];
            _ledgerTruncated = false;
            _ledgerCursor = null;
            var result = await Api.GetAsync<Page<StockLedgerEntry>>(LedgerPath(entityId, null));

            if (!result.Ok || result.Value is null)
            {
                _pageProblem = result.Problem;
                return;
            }

            _ledger = result.Value.Items.ToList();
            _ledgerCursor = result.Value.Meta.NextCursor;
            _ledgerTruncated = result.Value.Meta.HasMore;
        }
        finally
        {
            _ledgerLoading = false;
        }
    }

    private async Task LoadMoreLedgerAsync()
    {
        if (_entityId is not { } entityId || _ledgerCursor is not { } cursor || _ledgerLoadingMore)
        {
            return;
        }

        _pageProblem = null;
        _ledgerLoadingMore = true;
        var result = await Api.GetAsync<Page<StockLedgerEntry>>(LedgerPath(entityId, cursor));
        _ledgerLoadingMore = false;

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _ledger.AddRange(result.Value.Items);
        _ledgerCursor = result.Value.Meta.NextCursor;
        _ledgerTruncated = result.Value.Meta.HasMore;
    }

    private string LedgerPath(Guid entityId, string? cursor)
    {
        var path = $"stock-ledger-entries?legalEntityId={entityId}&limit={_ledgerPageSize}{LedgerFilterQuery()}";

        if (!string.IsNullOrWhiteSpace(cursor))
        {
            path += $"&cursor={Uri.EscapeDataString(cursor)}";
        }

        return path;
    }

    private string LedgerFilterQuery()
    {
        var query = "";

        if (_itemFilterId is { } itemId)
        {
            query += $"&itemId={itemId}";
        }

        if (_warehouseId is { } warehouseId)
        {
            query += $"&warehouseId={warehouseId}";
        }

        if (_locationId is { } locationId)
        {
            query += $"&storageLocationId={locationId}";
        }

        if (!string.IsNullOrWhiteSpace(_ledgerStatus))
        {
            query += $"&stockStatus={Uri.EscapeDataString(_ledgerStatus)}";
        }

        if (TryParseLedgerDateUtc(_ledgerFromDate, endOfDay: false, out var from))
        {
            query += $"&from={Uri.EscapeDataString(from.ToString("O", CultureInfo.InvariantCulture))}";
        }

        if (TryParseLedgerDateUtc(_ledgerToDate, endOfDay: true, out var to))
        {
            query += $"&to={Uri.EscapeDataString(to.ToString("O", CultureInfo.InvariantCulture))}";
        }

        return query;
    }

    private bool TryParseLedgerDateUtc(DateTime? value, bool endOfDay, out DateTimeOffset result)
    {
        result = default;

        if (value is not { } localDate)
        {
            return false;
        }

        var local = DateOnly.FromDateTime(localDate).ToDateTime(endOfDay ? new TimeOnly(23, 59, 59) : TimeOnly.MinValue);

        if (!string.IsNullOrWhiteSpace(EntityTimeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(EntityTimeZone, out var zone))
        {
            var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            result = new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified)).ToUniversalTime();
            return true;
        }

        result = new DateTimeOffset(local, TimeSpan.Zero);
        return true;
    }

    private async Task LedgerFilterChangedAsync()
    {
        _pageProblem = null;
        await LoadLedgerAsync();
    }

    private async Task ClearLedgerFiltersAsync()
    {
        if (_ledgerLoading)
        {
            return;
        }

        _ledgerFromDate = null;
        _ledgerToDate = null;
        _ledgerStatus = "";
        await LedgerFilterChangedAsync();
    }

    private static string LedgerSourceNumber(StockLedgerEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Source.DocumentNumber)
            && !Guid.TryParse(entry.Source.DocumentNumber, out _))
        {
            return entry.Source.DocumentNumber;
        }

        return entry.Source.DocumentType switch
        {
            "inspection" => UiText.T("Inspection record"),
            "nonconformance" => UiText.T("Nonconformance record"),
            _ => UiText.T("Unnumbered"),
        };
    }

    private static string LedgerActorLabel(StockLedgerEntry entry) =>
        string.IsNullOrWhiteSpace(entry.ActorEmail) ? UiText.T("Unknown user") : entry.ActorEmail;

    private static string LedgerSourceHref(StockLedgerEntry entry)
    {
        var id = entry.Source.DocumentId;

        if (id == Guid.Empty)
        {
            return "";
        }

        var module = entry.Source.Module;
        var type = entry.Source.DocumentType;

        if (string.Equals(module, "Sales", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(type, "sales_order", StringComparison.OrdinalIgnoreCase))
            {
                return $"/sales/orders?entity={entry.LegalEntityId}&order={id}";
            }

            if (string.Equals(type, "delivery", StringComparison.OrdinalIgnoreCase))
            {
                return $"/sales/deliveries?entity={entry.LegalEntityId}&delivery={id}";
            }

            if (string.Equals(type, "sales_return", StringComparison.OrdinalIgnoreCase))
            {
                return $"/sales/returns?entity={entry.LegalEntityId}";
            }
        }

        if (string.Equals(module, "Manufacturing", StringComparison.OrdinalIgnoreCase)
            && string.Equals(type, "production_order", StringComparison.OrdinalIgnoreCase))
        {
            return $"/manufacturing/orders?entity={entry.LegalEntityId}&order={id}";
        }

        if (string.Equals(module, "Procurement", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(type, "goods_receipt", StringComparison.OrdinalIgnoreCase))
            {
                return $"/procurement/receipts?entity={entry.LegalEntityId}&receipt={id}";
            }

            if (string.Equals(type, "purchase_return", StringComparison.OrdinalIgnoreCase))
            {
                return $"/procurement/returns?entity={entry.LegalEntityId}";
            }
        }

        if (string.Equals(module, "Inventory", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(type, "stock_adjustment", StringComparison.OrdinalIgnoreCase))
            {
                return $"/stock/adjustments?entity={entry.LegalEntityId}";
            }

            if (string.Equals(type, "stock_transfer", StringComparison.OrdinalIgnoreCase))
            {
                return $"/stock/transfers?entity={entry.LegalEntityId}";
            }

            if (string.Equals(type, "stock_disposition", StringComparison.OrdinalIgnoreCase))
            {
                return $"/stock/moves?entity={entry.LegalEntityId}";
            }
        }

        if (string.Equals(module, "Quality", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(type, "inspection", StringComparison.OrdinalIgnoreCase))
            {
                return $"/quality/inspections?entity={entry.LegalEntityId}&inspection={id}";
            }

            if (string.Equals(type, "nonconformance", StringComparison.OrdinalIgnoreCase))
            {
                return $"/quality/nonconformances?entity={entry.LegalEntityId}&nonconformance={id}";
            }
        }

        return "";
    }

    private string? LedgerReverseHref(StockLedgerEntry entry)
    {
        if (entry.ReversalOf is not null || !CanAdjust || entry.StockStatus is not ("available" or "quality_hold" or "blocked" or "scrap"))
        {
            return null;
        }

        var quantity = (-entry.Quantity.Amount).ToString("0.000000", CultureInfo.InvariantCulture);
        var query = $"entity={entry.LegalEntityId}&warehouse={entry.WarehouseId}&location={entry.StorageLocationId}&item={entry.ItemId}&status={entry.StockStatus}&quantity={Uri.EscapeDataString(quantity)}&reversalOf={entry.Id}";

        if (entry.LotId is { } lotId)
        {
            query += $"&lot={lotId}";
        }

        if (entry.SerialId is { } serialId)
        {
            query += $"&serial={serialId}";
        }

        return $"/stock/adjustments?{query}";
    }

    private void SortAvailabilityBy(string field)
    {
        if (string.Equals(_availabilitySort, field, StringComparison.Ordinal))
        {
            _availabilitySortDescending = !_availabilitySortDescending;
            return;
        }

        _availabilitySort = field;
        _availabilitySortDescending = false;
    }

    private void SortBalancesBy(string field)
    {
        if (string.Equals(_balanceSort, field, StringComparison.Ordinal))
        {
            _balanceSortDescending = !_balanceSortDescending;
            return;
        }

        _balanceSort = field;
        _balanceSortDescending = false;
    }

    private void SortLedgerBy(string field)
    {
        if (string.Equals(_ledgerSort, field, StringComparison.Ordinal))
        {
            _ledgerSortDescending = !_ledgerSortDescending;
            return;
        }

        _ledgerSort = field;
        _ledgerSortDescending = false;
    }

    private async Task ExportLedgerAsync()
    {
        if (_entityId is not { } entityId || _exporting)
        {
            return;
        }

        _pageProblem = null;
        _exporting = true;
        _exportNote = null;
        var path = $"stock-ledger-entries?legalEntityId={entityId}{LedgerFilterQuery()}";

        var result = await Api.GetAllAsync<StockLedgerEntry>(path, ApiClient.MaxExportRows);
        _exporting = false;

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        var entries = result.Value.Rows;
        _exportNote = result.Value.Truncated
            ? UiText.T("Exported the newest {0} entries. Filter by item to export the rest.", entries.Count.ToString("N0", CultureInfo.InvariantCulture))
            : null;
        var headers = new[]
        {
            UiText.T("Occurred (UTC)"),
            UiText.T("Item"),
            UiText.T("Warehouse"),
            UiText.T("Location"),
            UiText.T("Lot"),
            UiText.T("Serial"),
            UiText.T("Status"),
            UiText.T("Quantity"),
            UiText.T("Unit cost"),
            UiText.T("Value"),
            UiText.T("Source module"),
            UiText.T("Source type"),
            UiText.T("Source number"),
            UiText.T("Source document ID"),
            UiText.T("Actor email"),
            UiText.T("Actor user ID"),
        };

        var rows = entries
            .Select(entry => (IReadOnlyList<string>)new[]
            {
                entry.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
                ItemLabel(entry.ItemId),
                WarehouseCode(entry.WarehouseId),
                LocationCode(entry.StorageLocationId),
                entry.LotId?.ToString() ?? "",
                entry.SerialId?.ToString() ?? "",
                entry.StockStatus,
                Display.Quantity(entry.Quantity),
                Display.Money(entry.UnitCost),
                Display.Money(entry.Value),
                entry.Source.Module,
                entry.Source.DocumentType,
                entry.Source.DocumentNumber ?? "",
                entry.Source.DocumentId.ToString(),
                entry.ActorEmail ?? "",
                entry.ActorUserId.ToString(),
            })
            .ToList();

        var fileName = $"stock-ledger-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        await JS.InvokeVoidAsync("mwShell.downloadText", fileName, CsvExport.Build(headers, rows), "text/csv;charset=utf-8");
    }

    private async Task LoadReservationsAsync()
    {
        _reservations = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<Reservation>($"reservations?legalEntityId={entityId}&{OwnershipQuery()}");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _reservations = result.Value.OrderByDescending(x => x.CreatedAt).ToList();
    }

    private async Task LoadTransfersAsync()
    {
        _transfers = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var path = $"stock-transfers?legalEntityId={entityId}";

        if (_transfersOverdueOnly)
        {
            path += "&overdue=true";
        }

        var result = await Api.GetAllAsync<StockTransfer>(path);

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _transfers = result.Value.OrderByDescending(x => x.IssuedAt).ToList();
    }

    private async Task LoadCycleCountsAsync()
    {
        _cycleCounts = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<CycleCount>($"cycle-counts?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _cycleCounts = result.Value.OrderByDescending(x => x.CountedAt).ToList();
    }

    private async Task LoadAdjustmentsAsync()
    {
        _adjustments = [];

        if (_entityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StockAdjustment>($"stock-adjustments?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _adjustments = result.Value.OrderByDescending(x => x.PostedAt).ToList();
        await LoadAdjustmentTrackingCodesAsync(_adjustments);
    }

    private async Task LoadInventorySettingsAsync()
    {
        _inventorySettings = null;
        _settingsTransitDays = "";
        _settingsReservationDays = "";
        _settingsValuationMethod = "moving_average";

        if (_entityId is not { } entityId)
        {
            return;
        }

        _settingsLoading = true;
        var result = await Api.GetAsync<InventorySettings>($"inventory-settings?legalEntityId={entityId}");
        _settingsLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        ApplyInventorySettings(result.Value);
    }

    private void ApplyInventorySettings(InventorySettings settings)
    {
        _inventorySettings = settings;
        _settingsTransitDays = settings.TransitTimeoutDays.ToString(CultureInfo.InvariantCulture);
        _settingsReservationDays = settings.ReservationExpiryDays.ToString(CultureInfo.InvariantCulture);
        _settingsValuationMethod = string.IsNullOrWhiteSpace(settings.ValuationMethod)
            ? "moving_average"
            : settings.ValuationMethod;
    }

    private async Task SaveInventorySettingsAsync()
    {
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();

        if (_entityId is not { } entityId || _inventorySettings is null || !CanAdjust)
        {
            return;
        }

        if (!int.TryParse(_settingsTransitDays.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var transit)
            || transit < 1 || transit > 365)
        {
            await ShowFieldErrorAsync("settings-transit", UiText.T("Enter a transit timeout between 1 and 365 days."));
            return;
        }

        if (!int.TryParse(_settingsReservationDays.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var reservationExpiry)
            || reservationExpiry < 1 || reservationExpiry > 365)
        {
            await ShowFieldErrorAsync("settings-reservation", UiText.T("Enter a reservation expiry between 1 and 365 days."));
            return;
        }

        var valuationMethod = _settingsValuationMethod is "fifo" or "standard_cost"
            ? _settingsValuationMethod
            : "moving_average";
        _savingSettings = true;
        var result = await Api.PutAsync<InventorySettings>("inventory-settings", new
        {
            legalEntityId = entityId,
            transitTimeoutDays = transit,
            reservationExpiryDays = reservationExpiry,
            valuationMethod,
        });
        _savingSettings = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;

            if (result.Problem?.Fields.TryGetValue("valuationMethod", out var valuationError) == true)
            {
                await ShowFieldErrorAsync("settings-valuation", valuationError);
            }

            return;
        }

        ApplyInventorySettings(result.Value);
        await LoadCostLayersAsync();
        await LoadStandardCostsAsync();
        _success = UiText.T("Inventory settings saved for {0} (version {1}).", EntityLabel, result.Value.Version);
    }

    private async Task LoadAdjustmentTrackingCodesAsync(IReadOnlyList<StockAdjustment> adjustments)
    {
        var itemIds = adjustments
            .Where(adjustment => adjustment.LotId is not null || adjustment.SerialId is not null)
            .Select(adjustment => adjustment.ItemId)
            .Distinct()
            .ToArray();

        foreach (var itemId in itemIds)
        {
            foreach (var lot in await Api.GetLotsAsync(itemId))
            {
                _lotCodes[lot.Id] = lot.Code;
            }

            foreach (var serial in await Api.GetSerialsAsync(itemId))
            {
                _serialCodes[serial.Id] = serial.Code;
            }
        }
    }

    private async Task TransfersOverdueChangedAsync()
    {
        if (_scopeBusy)
        {
            return;
        }

        _scopeBusy = true;
        _actionProblem = null;

        try
        {
            await LoadTransfersAsync();
        }
        finally
        {
            _scopeBusy = false;
        }
    }

    private async Task LoadDemandOptionsAsync()
    {
        _demandProblem = null;

        if (!CanReserve || _entityId is not { } entityId)
        {
            _demandOptions = [];
            return;
        }

        _demandLoading = true;
        var path = $"reservation-demands?legalEntityId={entityId}&limit=50";

        if (!string.IsNullOrWhiteSpace(_demandSearch))
        {
            path += $"&query={Uri.EscapeDataString(_demandSearch.Trim())}";
        }

        var result = await Api.GetAsync<Page<ReservationDemand>>(path);
        _demandLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _demandProblem = result.Problem;
            _demandOptions = [];
            return;
        }

        _demandOptions = result.Value.Items.ToList();

        if (_selectedDemand is { } selected)
        {
            if (selected.LegalEntityId != entityId)
            {
                _selectedDemand = null;
                _demandKey = "";
            }
            else if (!_demandOptions.Any(option => DemandKey(option) == DemandKey(selected)))
            {
                _demandOptions.Insert(0, selected);
            }
        }
    }

    private async Task DemandSearchChangedAsync()
    {
        _demandSearchCts?.Cancel();
        _demandSearchCts?.Dispose();
        var source = new CancellationTokenSource();
        _demandSearchCts = source;

        try
        {
            await Task.Delay(250, source.Token);
            await LoadDemandOptionsAsync();
        }
        catch (TaskCanceledException)
        {
            return;
        }
    }

    private void DemandSelected()
    {
        _selectedDemand = DemandOptionsForDisplay.FirstOrDefault(option => DemandKey(option) == _demandKey);

        if (_selectedDemand is null)
        {
            _demandKey = "";
        }
        else
        {
            _fieldErrors.Remove("reservation-demand");
        }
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

    private Task EntityScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        Scope.Remember(_entityId);
        _itemFilterId = null;
        _success = null;
        _actionProblem = null;
        ResetTransientFormState();

        if (CanAdjust)
        {
            await LoadInventorySettingsAsync();
        }
        else
        {
            _inventorySettings = null;
            _settingsTransitDays = "";
            _settingsReservationDays = "";
        }

        await LoadEntityLocationsAsync();
        _warehouseId = WarehousesForEntity.FirstOrDefault()?.Id;
        _toWarehouseId = WarehousesForEntity.FirstOrDefault(x => x.Id != _warehouseId)?.Id;
        await LoadLocationsAsync();
        await ToWarehouseChangedAsync();
        await LoadViewsAsync();
        await LoadDemandOptionsAsync();
        await PersistScopeAsync();
    });

    private Task WarehouseScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        _success = null;
        _actionProblem = null;
        ResetTransientFormState();
        await LoadLocationsAsync();
        _toWarehouseId = WarehousesForEntity.FirstOrDefault(x => x.Id != _warehouseId)?.Id;
        await ToWarehouseChangedAsync();
        await LoadViewsAsync();
        await LoadDemandOptionsAsync();
        await PersistScopeAsync();
    });

    private Task LocationScopeChangedAsync() => RunScopeChangeAsync(async () =>
    {
        _success = null;
        _actionProblem = null;
        ResetTransientFormState();
        await LoadAvailabilityAsync();
        await LoadLedgerAsync();
        await LoadDemandOptionsAsync();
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

        await LoadViewsAsync();
        await LoadDemandOptionsAsync();
    });

    private Task ItemFilterChangedAsync() => RunScopeChangeAsync(async () =>
    {
        await LoadLedgerAsync();
        await LoadBalancesAsync();
        await PersistScopeAsync();
    });

    private async Task FocusEntityScopeAsync()
    {
        await _entitySelect.FocusAsync();
    }

    private string ScopeValidationFieldId =>
        _entityId is null ? "scope-entity" : _warehouseId is null ? "scope-warehouse" : "scope-location";

    private string? ScopeError =>
        FieldError("scope-entity") ?? FieldError("scope-warehouse") ?? FieldError("scope-location");

    private string? FieldError(string fieldId) =>
        _fieldErrors.TryGetValue(fieldId, out var message) ? message : null;

    private string? FieldAriaInvalid(string fieldId) =>
        FieldError(fieldId) is null ? null : "true";

    private string? FieldAriaDescribedBy(string fieldId) =>
        FieldError(fieldId) is null ? null : $"{fieldId}-error";

    private async Task ShowFieldErrorAsync(string fieldId, string message)
    {
        _fieldErrors.Clear();
        _fieldErrors[fieldId] = message;

        await CircuitClosed.IgnoreInteropAsync(
            () => JS.InvokeVoidAsync("mwShell.focusById", fieldId).AsTask());
    }

    private void ClearFieldErrors() => _fieldErrors.Clear();

    private void ClearAvailabilitySearch() => _availabilitySearch = "";

    private void ClearBalanceSearch() => _balanceSearch = "";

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
            ResetTransientFormState();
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

        _toWarehouseId = WarehousesForEntity.FirstOrDefault(x => x.Id != _warehouseId)?.Id;
        await ToWarehouseChangedAsync();

        if (saved.ItemId is { } savedItem && _items.Any(x => x.Id == savedItem))
        {
            _itemFilterId = savedItem;
        }

        await LoadViewsAsync();
        await LoadDemandOptionsAsync();
        _preselectSignature = PreselectSignature;
        return true;
    }

    private async Task ApplyFormPreselectsAsync()
    {
        if (ItemPreselect is not { } itemId || _items.All(item => item.Id != itemId))
        {
            return;
        }

        var status = StatusPreselect is { } requestedStatus && StockStatuses.Contains(requestedStatus, StringComparer.Ordinal)
            ? requestedStatus
            : "available";

        _adjustItemId = itemId;
        _adjustStatus = status;
        _adjustReview = false;
        _adjustKey = null;
        _adjustReversalOf = ReversalOfPreselect;
        await AdjustmentItemChangedAsync();

        if (!string.IsNullOrWhiteSpace(QuantityPreselect))
        {
            _adjustQuantity = QuantityPreselect.Trim();
        }

        if (LotPreselect is { } lotId && _adjustLots.Any(lot => lot.Id == lotId))
        {
            _adjustLotId = lotId;
        }

        if (SerialPreselect is { } serialId && _adjustSerials.Any(serial => serial.Id == serialId))
        {
            _adjustSerialId = serialId;
        }

        var line = new CountLineDraft
        {
            ItemId = itemId,
            StockStatus = status,
        };
        _countLines = [line];
        _countReview = false;
        _countKey = null;
        await CountLineItemChangedAsync(line);

        if (LotPreselect is { } countLotId && line.Lots.Any(lot => lot.Id == countLotId))
        {
            line.LotId = countLotId;
        }

        if (SerialPreselect is { } countSerialId && line.Serials.Any(serial => serial.Id == countSerialId))
        {
            line.SerialId = countSerialId;
        }

        if (CanAdjust && IsSection("adjustments"))
        {
            _pendingPanelId = "create-inventory-adjustment";
        }
        else if (CanAdjust && IsSection("cycle-counts"))
        {
            _pendingPanelId = "create-cycle-count";
        }
    }

    private async Task AdjustmentItemChangedAsync()
    {
        _adjustLotId = null;
        _adjustSerialId = null;

        if (_adjustItemId is { } itemId)
        {
            _adjustLots = await Api.GetLotsAsync(itemId);
            _adjustSerials = await Api.GetSerialsAsync(itemId);
        }
        else
        {
            _adjustLots = [];
            _adjustSerials = [];
        }
    }

    private async Task CountLineItemChangedAsync(CountLineDraft line)
    {
        line.LotId = null;
        line.SerialId = null;
        line.Lots = [];
        line.Serials = [];

        if (line.ItemId is { } itemId)
        {
            line.Lots = await Api.GetLotsAsync(itemId);
            line.Serials = await Api.GetSerialsAsync(itemId);
        }
    }

    private void AddCountLine()
    {
        _countLines.Add(new CountLineDraft());
    }

    private void RemoveCountLine(CountLineDraft line)
    {
        if (_countLines.Count > 1)
        {
            _countLines.Remove(line);
        }
    }

    private decimal CountLineProjected(CountLineDraft line) =>
        StockKeyQuantity(
            line.ItemId,
            line.StockStatus,
            line.LotId,
            line.SerialId,
            NormalizedOwnership(line.Ownership),
            NormalizedOwnerPartyId(line.Ownership, line.OwnerPartyId));

    private string CountLineUom(CountLineDraft line) =>
        _items.FirstOrDefault(item => item.Id == line.ItemId)?.BaseUom ?? "";

    private decimal? CountLineCounted(CountLineDraft line) =>
        TryParseDecimal(line.CountedQuantity, out var counted) && counted >= 0 ? counted : null;

    private void AdjustmentOwnershipChanged()
    {
        _adjustOwnerPartyId = NormalizedOwnership(_adjustOwnership) == "consignment"
            ? _adjustOwnerPartyId ?? _consignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private void TransferFromOwnershipChanged()
    {
        _transferFromOwnerPartyId = NormalizedOwnership(_transferFromOwnership) == "consignment"
            ? _transferFromOwnerPartyId ?? _consignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private void TransferToOwnershipChanged()
    {
        _transferToOwnerPartyId = NormalizedOwnership(_transferToOwnership) == "consignment"
            ? _transferToOwnerPartyId ?? _consignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private void ReservationOwnershipChanged()
    {
        _reservationOwnerPartyId = NormalizedOwnership(_reservationOwnership) == "consignment"
            ? _reservationOwnerPartyId ?? _consignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private void CountLineOwnershipChanged(CountLineDraft line)
    {
        line.OwnerPartyId = NormalizedOwnership(line.Ownership) == "consignment"
            ? line.OwnerPartyId ?? _consignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private decimal? CountLineDifference(CountLineDraft line) =>
        CountLineCounted(line) is { } counted ? counted - CountLineProjected(line) : null;

    private async Task TransferItemChangedAsync()
    {
        _transferLotId = null;
        _transferSerialId = null;

        if (_transferItemId is { } itemId)
        {
            _transferLots = await Api.GetLotsAsync(itemId);
            _transferSerials = await Api.GetSerialsAsync(itemId);
        }
        else
        {
            _transferLots = [];
            _transferSerials = [];
        }
    }

    private async Task ReservationItemChangedAsync()
    {
        _reservationLotId = null;
        _reservationSerialId = null;

        if (_reservationItemId is { } itemId)
        {
            _reservationLots = await Api.GetLotsAsync(itemId);
            _reservationSerials = await Api.GetSerialsAsync(itemId);
        }
        else
        {
            _reservationLots = [];
            _reservationSerials = [];
        }
    }

    private async Task PrepareAdjustmentReviewAsync()
    {
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();

        if (!ScopeReady)
        {
            await ShowFieldErrorAsync(ScopeValidationFieldId, UiText.T("Choose a legal entity, warehouse, and storage location."));
            return;
        }

        if (_adjustItemId is not { } itemId || _items.All(x => x.Id != itemId))
        {
            await ShowFieldErrorAsync("adjust-item", UiText.T("Choose an item."));
            return;
        }

        if (NormalizedOwnership(_adjustOwnership) == "consignment"
            && NormalizedOwnerPartyId(_adjustOwnership, _adjustOwnerPartyId) is null)
        {
            await ShowFieldErrorAsync("adjust-owner", UiText.T("Choose the consignment owner."));
            return;
        }

        if (!TryParseDecimal(_adjustQuantity, out var delta) || delta == 0m)
        {
            await ShowFieldErrorAsync("adjust-quantity", UiText.T("Enter a non-zero quantity delta."));
            return;
        }

        if (_adjustReason.Length == 0 || !ReasonOptions.Any(option => option.Code == _adjustReason))
        {
            await ShowFieldErrorAsync("adjust-reason", UiText.T("Choose a reason code."));
            return;
        }

        if (_adjustReason == "other" && (string.IsNullOrWhiteSpace(_adjustReasonOther) || _adjustReasonOther.Trim().Length > 48))
        {
            await ShowFieldErrorAsync("adjust-reason-other", UiText.T("Enter a short reason code of at most 48 characters."));
            return;
        }

        if (AdjustCurrentQuantity + delta < 0m)
        {
            await ShowFieldErrorAsync("adjust-quantity", UiText.T("The resulting on-hand quantity cannot be negative."));
            return;
        }

        _adjustReview = true;
    }

    private void CancelAdjustmentReview()
    {
        _adjustReview = false;
        _actionProblem = null;
    }

    private async Task ConfirmAdjustmentAsync()
    {
        _actionProblem = null;
        _success = null;

        if (!ScopeReady || _adjustItemId is not { } itemId)
        {
            return;
        }

        var item = _items.FirstOrDefault(x => x.Id == itemId);

        if (item is null || !TryParseDecimal(_adjustQuantity, out var delta) || delta == 0m)
        {
            return;
        }

        _busy = true;
        _adjustKey ??= NewKey("stock_adjustment");

        var result = await Api.PostAsync<StockAdjustment>("stock-adjustments", new
        {
            legalEntityId = _entityId,
            itemId,
            warehouseId = _warehouseId,
            storageLocationId = _locationId,
            stockStatus = _adjustStatus,
            quantityDelta = new { value = delta.ToString("0.000000", CultureInfo.InvariantCulture), uom = item.BaseUom },
            reasonCode = AdjustReasonResolved,
            lotId = _adjustLotId,
            serialId = _adjustSerialId,
            reversalOf = _adjustReversalOf,
            ownership = NormalizedOwnership(_adjustOwnership),
            ownerPartyId = NormalizedOwnerPartyId(_adjustOwnership, _adjustOwnerPartyId),
        }, idempotencyKey: _adjustKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = string.Equals(result.Value.Status, "pending_approval", StringComparison.Ordinal)
            ? UiText.T("Adjustment {0} recorded and awaits approval.", result.Value.Number)
            : UiText.T("Adjustment {0} posted.", result.Value.Number);
        ResetAdjustmentForm();
        _adjustPanel?.Close();
        await LoadViewsAsync();
    }

    private void ResetAdjustmentForm()
    {
        ClearFieldErrors();
        _adjustOwnership = DefaultFormOwnership();
        _adjustOwnerPartyId = DefaultFormOwnerPartyId();
        _adjustQuantity = "";
        _adjustReason = "";
        _adjustReasonOther = "";
        _adjustLotId = null;
        _adjustSerialId = null;
        _adjustKey = null;
        _adjustReview = false;
        _adjustReversalOf = null;
    }

    private async Task PrepareCountReviewAsync()
    {
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();

        if (!ScopeReady)
        {
            await ShowFieldErrorAsync(ScopeValidationFieldId, UiText.T("Choose a legal entity, warehouse, and storage location."));
            return;
        }

        if (_countLines.Count == 0)
        {
            await ShowFieldErrorAsync("count-item-0", UiText.T("Add at least one count line."));
            return;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index < _countLines.Count; index++)
        {
            var line = _countLines[index];

            if (line.ItemId is not { } itemId || _items.All(item => item.Id != itemId))
            {
                await ShowFieldErrorAsync($"count-item-{index}", UiText.T("Choose an item for every count line."));
                return;
            }

            if (!TryParseDecimal(line.CountedQuantity, out var counted) || counted < 0m)
            {
                await ShowFieldErrorAsync($"count-quantity-{index}", UiText.T("Enter a counted quantity of zero or more."));
                return;
            }

            if (NormalizedOwnership(line.Ownership) == "consignment"
                && NormalizedOwnerPartyId(line.Ownership, line.OwnerPartyId) is null)
            {
                await ShowFieldErrorAsync($"count-owner-{index}", UiText.T("Choose the consignment owner."));
                return;
            }

            var key = $"{itemId}:{line.StockStatus}:{line.LotId}:{line.SerialId}:{NormalizedOwnership(line.Ownership)}:{NormalizedOwnerPartyId(line.Ownership, line.OwnerPartyId)}";

            if (!keys.Add(key))
            {
                await ShowFieldErrorAsync($"count-quantity-{index}", UiText.T("This stock key is already on another line."));
                return;
            }
        }

        _countReview = true;
    }

    private void CancelCountReview()
    {
        _countReview = false;
        _actionProblem = null;
    }

    private async Task ConfirmCycleCountAsync()
    {
        _actionProblem = null;
        _success = null;

        if (!ScopeReady)
        {
            return;
        }

        var lines = new List<object>();
        var valid = true;

        foreach (var line in _countLines)
        {
            if (line.ItemId is not { } itemId)
            {
                valid = false;
                break;
            }

            var item = _items.FirstOrDefault(x => x.Id == itemId);

            if (item is null || !TryParseDecimal(line.CountedQuantity, out var counted) || counted < 0m)
            {
                valid = false;
                break;
            }

            lines.Add(new
            {
                itemId,
                stockStatus = line.StockStatus,
                countedQuantity = new { value = counted.ToString("0.000000", CultureInfo.InvariantCulture), uom = item.BaseUom },
                lotId = line.LotId,
                serialId = line.SerialId,
                ownership = NormalizedOwnership(line.Ownership),
                ownerPartyId = NormalizedOwnerPartyId(line.Ownership, line.OwnerPartyId),
            });
        }

        if (!valid || lines.Count == 0)
        {
            return;
        }

        _busy = true;
        _countKey ??= NewKey("cycle_count");

        var result = await Api.PostAsync<CycleCount>("cycle-counts", new
        {
            legalEntityId = _entityId,
            warehouseId = _warehouseId,
            storageLocationId = _locationId,
            countedAt = DateTimeOffset.UtcNow,
            lines,
        }, idempotencyKey: _countKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = result.Value.Status switch
        {
            "posted" => UiText.T("Cycle count {0} posted.", result.Value.Number),
            "pending_approval" => UiText.T("Cycle count {0} recorded and awaits approval.", result.Value.Number),
            _ => UiText.T("Cycle count {0} recorded as {1}.", result.Value.Number, Display.Label(result.Value.Status)),
        };
        ResetCountForm();
        _countPanel?.Close();
        await LoadViewsAsync();
    }

    private void ResetCountForm()
    {
        ClearFieldErrors();
        _countLines = [new CountLineDraft { Ownership = DefaultFormOwnership(), OwnerPartyId = DefaultFormOwnerPartyId() }];
        _countKey = null;
        _countReview = false;
    }

    private async Task PostCycleCountAsync(CycleCount count)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<CycleCount>(
            $"cycle-counts/{count.Id}/post",
            new { },
            idempotencyKey: NewKey("cycle_count_post"),
            ifMatch: count.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            await LoadCycleCountsAsync();
            return;
        }

        _success = UiText.T("Cycle count {0} posted.", result.Value.Number);
        await LoadViewsAsync();
    }

    private async Task PostAdjustmentAsync(StockAdjustment adjustment)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<StockAdjustment>(
            $"stock-adjustments/{adjustment.Id}/post",
            new { },
            idempotencyKey: NewKey("stock_adjustment_post"),
            ifMatch: adjustment.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            await LoadAdjustmentsAsync();
            return;
        }

        _success = UiText.T("Adjustment {0} posted.", result.Value.Number);
        await LoadViewsAsync();
    }

    private async Task CreateTransferAsync()
    {
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();

        if (!ScopeReady)
        {
            await ShowFieldErrorAsync(ScopeValidationFieldId, UiText.T("Choose the source legal entity, warehouse, and storage location."));
            return;
        }

        if (_transferItemId is null)
        {
            await ShowFieldErrorAsync("transfer-item", UiText.T("Choose an item."));
            return;
        }

        if (!TryParseQuantity(_transferQuantity, out var quantity, positiveOnly: true))
        {
            await ShowFieldErrorAsync("transfer-quantity", UiText.T("Enter a quantity greater than zero."));
            return;
        }

        if (_toWarehouseId is null)
        {
            await ShowFieldErrorAsync("transfer-to-warehouse", UiText.T("Choose a destination warehouse."));
            return;
        }

        if (_toLocationId is null)
        {
            await ShowFieldErrorAsync("transfer-to-location", UiText.T("Choose a destination location."));
            return;
        }

        if (NormalizedOwnership(_transferFromOwnership) == "consignment"
            && NormalizedOwnerPartyId(_transferFromOwnership, _transferFromOwnerPartyId) is null)
        {
            await ShowFieldErrorAsync("transfer-from-owner", UiText.T("Choose the source consignment owner."));
            return;
        }

        if (NormalizedOwnership(_transferToOwnership) == "consignment"
            && NormalizedOwnerPartyId(_transferToOwnership, _transferToOwnerPartyId) is null)
        {
            await ShowFieldErrorAsync("transfer-to-owner", UiText.T("Choose the destination consignment owner."));
            return;
        }

        if (_warehouseId == _toWarehouseId && _locationId == _toLocationId)
        {
            await ShowFieldErrorAsync("transfer-to-location", UiText.T("The source and destination are the same."));
            return;
        }

        var item = _items.FirstOrDefault(x => x.Id == _transferItemId);

        if (item is null)
        {
            await ShowFieldErrorAsync("transfer-item", UiText.T("The item is no longer in this list."));
            return;
        }

        _busy = true;
        _transferKey ??= NewKey("stock_transfer");

        var result = await Api.PostAsync<StockTransfer>("stock-transfers", new
        {
            legalEntityId = _entityId,
            itemId = _transferItemId,
            quantity = new { value = quantity, uom = item.BaseUom },
            fromWarehouseId = _warehouseId,
            fromStorageLocationId = _locationId,
            toWarehouseId = _toWarehouseId,
            toStorageLocationId = _toLocationId,
            lotId = _transferLotId,
            serialId = _transferSerialId,
            fromOwnership = NormalizedOwnership(_transferFromOwnership),
            fromOwnerPartyId = NormalizedOwnerPartyId(_transferFromOwnership, _transferFromOwnerPartyId),
            toOwnership = NormalizedOwnership(_transferToOwnership),
            toOwnerPartyId = NormalizedOwnerPartyId(_transferToOwnership, _transferToOwnerPartyId),
        }, idempotencyKey: _transferKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Transfer {0} issued.", result.Value.Reference);
        ResetTransferForm();
        _transferPanel?.Close();
        await LoadViewsAsync();
    }

    private void ResetTransferForm()
    {
        ClearFieldErrors();
        _transferKey = null;
        _transferFromOwnership = DefaultFormOwnership();
        _transferFromOwnerPartyId = DefaultFormOwnerPartyId();
        _transferToOwnership = DefaultFormOwnership();
        _transferToOwnerPartyId = DefaultFormOwnerPartyId();
        _transferLotId = null;
        _transferSerialId = null;
        _transferQuantity = "";
    }

    private async Task ReceiveTransferAsync(StockTransfer transfer)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<StockTransfer>(
            $"stock-transfers/{transfer.Id}/receive",
            idempotencyKey: NewKey("stock_transfer_receipt"),
            ifMatch: transfer.Version);

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Transfer {0} received.", transfer.Reference);
        await LoadViewsAsync();
    }

    private async Task CreateReservationAsync()
    {
        _actionProblem = null;
        _success = null;
        ClearFieldErrors();

        if (!ScopeReady)
        {
            await ShowFieldErrorAsync(ScopeValidationFieldId, UiText.T("Choose a legal entity, warehouse, and storage location."));
            return;
        }

        if (_reservationItemId is not { } itemId)
        {
            await ShowFieldErrorAsync("reservation-item", UiText.T("Choose an item."));
            return;
        }

        if (_selectedDemand is not { } demand)
        {
            await ShowFieldErrorAsync("reservation-demand", UiText.T("Choose a demand document."));
            return;
        }

        if (NormalizedOwnership(_reservationOwnership) == "consignment"
            && NormalizedOwnerPartyId(_reservationOwnership, _reservationOwnerPartyId) is null)
        {
            await ShowFieldErrorAsync("reservation-owner", UiText.T("Choose the consignment owner."));
            return;
        }

        if (!TryParseQuantity(_reservationQuantity, out var quantity, positiveOnly: true))
        {
            await ShowFieldErrorAsync("reservation-quantity", UiText.T("Enter a quantity greater than zero."));
            return;
        }

        var item = _items.FirstOrDefault(x => x.Id == itemId);

        if (item is null)
        {
            await ShowFieldErrorAsync("reservation-item", UiText.T("The item is no longer in this list."));
            return;
        }

        _busy = true;
        _reservationKey ??= NewKey("stock_reservation");

        var result = await Api.PostAsync<Reservation>("reservations", new
        {
            legalEntityId = _entityId,
            itemId,
            warehouseId = _warehouseId,
            storageLocationId = _locationId,
            quantity = new { value = quantity, uom = item.BaseUom },
            demandRef = new
            {
                module = demand.Module,
                documentType = demand.DocumentType,
                documentId = demand.DocumentId,
                documentNumber = demand.DocumentNumber,
            },
            lotId = _reservationLotId,
            serialId = _reservationSerialId,
            ownership = NormalizedOwnership(_reservationOwnership),
            ownerPartyId = NormalizedOwnerPartyId(_reservationOwnership, _reservationOwnerPartyId),
        }, idempotencyKey: _reservationKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Reservation created for {0}.", demand.DocumentNumber);
        ResetReservationForm();
        _reservationPanel?.Close();
        await LoadViewsAsync();
    }

    private void ResetReservationForm()
    {
        ClearFieldErrors();
        _reservationKey = null;
        _reservationOwnership = DefaultFormOwnership();
        _reservationOwnerPartyId = DefaultFormOwnerPartyId();
        _reservationQuantity = "";
        _reservationLotId = null;
        _reservationSerialId = null;
        _selectedDemand = null;
        _demandKey = "";
        _demandSearch = "";
    }

    private async Task SearchGenealogyLotsAsync()
    {
        _genealogyProblem = null;
        _genealogySearchError = "";
        _genealogyGraph = null;

        var code = _genealogyCode.Trim();

        if (code.Length == 0)
        {
            _genealogySearchError = UiText.T("Enter part of a lot code to find lots.");
            _genealogySearched = false;
            ClearGenealogyLots();
            return;
        }

        if (_genealogySearching)
        {
            return;
        }

        _genealogySearching = true;
        _genealogySearched = false;
        var result = await Api.GetAllAsync<LotView>($"lots?code={Uri.EscapeDataString(code)}");
        _genealogySearching = false;
        _genealogySearched = true;

        if (!result.Ok || result.Value is null)
        {
            ClearGenealogyLots();
            _genealogyProblem = result.Problem;
            return;
        }

        _genealogyLots = result.Value
            .OrderBy(lot => lot.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _genealogyLotCodes.Clear();

        foreach (var lot in _genealogyLots)
        {
            _genealogyLotCodes[lot.Id] = lot.Code;
        }

        _genealogyLotId = _genealogyLotId is { } selected && _genealogyLots.Any(lot => lot.Id == selected)
            ? selected
            : _genealogyLots.Count == 1
                ? _genealogyLots[0].Id
                : null;
    }

    private async Task OpenGenealogyForRowAsync(StockAvailabilityRow row)
    {
        if (row.LotId is not { } lotId || _genealogyLoading)
        {
            return;
        }

        _genealogyProblem = null;
        _genealogySearchError = "";
        _genealogyGraph = null;
        _genealogySearched = true;
        _genealogyCode = row.LotCode ?? "";
        _genealogyLots = await Api.GetLotsAsync(row.ItemId);
        _genealogyLotCodes.Clear();

        foreach (var lot in _genealogyLots)
        {
            _genealogyLotCodes[lot.Id] = lot.Code;
        }

        _genealogyLotId = _genealogyLots.Any(lot => lot.Id == lotId) ? lotId : null;

        if (_genealogyLotId is null)
        {
            _genealogySearchError = UiText.T("The lot is no longer listed for this item.");
        }

        _pendingPanelId = "lot-genealogy";
        StateHasChanged();
    }

    private async Task TraceGenealogyAsync()
    {
        _genealogyProblem = null;
        _genealogySearchError = "";

        if (_genealogyLotId is not { } lotId)
        {
            _genealogySearchError = _genealogyLots.Count == 0
                ? UiText.T("Find a lot first.")
                : UiText.T("Choose a lot to trace.");
            _genealogyGraph = null;
            return;
        }

        if (_genealogyLoading)
        {
            return;
        }

        _genealogyLoading = true;
        var genealogyPath = $"lot-genealogy?lotId={lotId}&direction={_genealogyDirection}";

        if (_entityId is { } genealogyEntityId)
        {
            genealogyPath += $"&legalEntityId={genealogyEntityId}";
        }

        var result = await Api.GetAsync<LotGenealogyGraph>(genealogyPath);
        _genealogyLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _genealogyProblem = result.Problem;
            _genealogyGraph = null;
            return;
        }

        _genealogyGraph = result.Value;

        foreach (var lot in _genealogyLots)
        {
            _genealogyLotCodes[lot.Id] = lot.Code;
        }

        var itemIds = result.Value.Nodes
            .Select(node => node.ItemId)
            .Where(itemId => itemId != Guid.Empty)
            .Distinct();

        foreach (var itemId in itemIds)
        {
            if (result.Value.Nodes
                .Where(node => node.ItemId == itemId)
                .All(node => _genealogyLotCodes.ContainsKey(node.LotId)))
            {
                continue;
            }

            foreach (var lot in await Api.GetLotsAsync(itemId))
            {
                _genealogyLotCodes[lot.Id] = lot.Code;
            }
        }
    }

    private void ClearGenealogyLots()
    {
        _genealogyLots = [];
        _genealogyLotId = null;
    }

    private string GenealogyLotLabel(Guid lotId) =>
        _genealogyLotCodes.TryGetValue(lotId, out var code) ? code : UiText.T("Lot not resolved");

    private string GenealogyLotOptionLabel(LotView lot)
    {
        var item = _items.FirstOrDefault(candidate => candidate.Id == lot.ItemId);
        var itemLabel = item is null ? UiText.T("Unknown item") : $"{item.Code} · {item.Name}";

        return lot.ExpiresAt is { } expiresAt
            ? LotExpired(expiresAt)
                ? UiText.T("{0} · {1} · expires {2} (expired)", lot.Code, itemLabel, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : UiText.T("{0} · {1} · expires {2}", lot.Code, itemLabel, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : UiText.T("{0} · {1} · no expiry", lot.Code, itemLabel);
    }

    private string? GenealogyProductionHref(Guid? productionOrderId) =>
        productionOrderId is { } orderId && _entityId is { } entityId
            ? $"/manufacturing/orders?entity={entityId}&order={orderId}"
            : null;

    private string? GenealogyDeliveryHref(Guid? deliveryId) =>
        deliveryId is { } delivery && _entityId is { } entityId
            ? $"/sales/deliveries?entity={entityId}&delivery={delivery}"
            : null;

    private async Task ConsumeReservationAsync(Reservation reservation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Reservation>(
            $"reservations/{reservation.Id}/consume",
            new
            {
                warehouseId = reservation.WarehouseId,
                storageLocationId = reservation.StorageLocationId,
                quantity = reservation.OpenQuantity.Value,
                uom = reservation.OpenQuantity.Uom,
                source = new
                {
                    module = reservation.DemandRef.Module,
                    documentType = reservation.DemandRef.DocumentType,
                    documentId = reservation.DemandRef.DocumentId,
                    documentNumber = reservation.DemandRef.DocumentNumber,
                    version = reservation.DemandRef.Version,
                },
            },
            idempotencyKey: NewKey("reservation_consume"),
            ifMatch: reservation.Version);

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Reservation consumed.");
        await LoadViewsAsync();
    }

    private async Task ReleaseReservationAsync(Reservation reservation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Reservation>(
            $"reservations/{reservation.Id}/release",
            new { },
            idempotencyKey: NewKey("reservation_release"),
            ifMatch: reservation.Version);

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Reservation released.");
        await LoadViewsAsync();
    }

    private void ResetTransientFormState()
    {
        ClearFieldErrors();
        _adjustItemId = null;
        _adjustStatus = "available";
        _adjustOwnership = DefaultFormOwnership();
        _adjustOwnerPartyId = DefaultFormOwnerPartyId();
        _adjustLots = [];
        _adjustSerials = [];
        _adjustLotId = null;
        _adjustSerialId = null;
        _adjustQuantity = "";
        _adjustReason = "";
        _adjustReasonOther = "";
        _adjustReview = false;
        _adjustKey = null;
        _adjustReversalOf = null;
        _countLines = [new CountLineDraft { Ownership = DefaultFormOwnership(), OwnerPartyId = DefaultFormOwnerPartyId() }];
        _countReview = false;
        _countKey = null;
        _transferItemId = null;
        _transferFromOwnership = DefaultFormOwnership();
        _transferFromOwnerPartyId = DefaultFormOwnerPartyId();
        _transferToOwnership = DefaultFormOwnership();
        _transferToOwnerPartyId = DefaultFormOwnerPartyId();
        _transferLots = [];
        _transferSerials = [];
        _transferLotId = null;
        _transferSerialId = null;
        _transferQuantity = "";
        _transferKey = null;
        _reservationItemId = null;
        _reservationOwnership = DefaultFormOwnership();
        _reservationOwnerPartyId = DefaultFormOwnerPartyId();
        _reservationLots = [];
        _reservationSerials = [];
        _reservationLotId = null;
        _reservationSerialId = null;
        _reservationQuantity = "";
        _reservationKey = null;
        _selectedDemand = null;
        _demandKey = "";
        _demandOptions = [];
        _demandSearch = "";
        _toLocationId = null;
        _genealogyCode = "";
        _genealogySearchError = "";
        _genealogyLots = [];
        _genealogyLotId = null;
        _genealogyGraph = null;
        _genealogyProblem = null;
        _genealogySearched = false;
        _genealogyLotCodes.Clear();
        _standardCostItemId = null;
        _standardCostAmount = "";
        _standardCostVersion = 0;
    }

    private decimal StockKeyQuantity(Guid? itemId, string status, Guid? lotId, Guid? serialId, string ownership = "owned", Guid? ownerPartyId = null)
    {
        if (itemId is null || !ScopeReady)
        {
            return 0m;
        }

        return _balances
            .Where(balance => balance.ItemId == itemId
                && balance.WarehouseId == _warehouseId
                && balance.StorageLocationId == _locationId
                && balance.StockStatus == status
                && balance.LotId == lotId
                && balance.SerialId == serialId
                && string.Equals(balance.Ownership, ownership, StringComparison.OrdinalIgnoreCase)
                && balance.OwnerPartyId == ownerPartyId)
            .Sum(balance => balance.Quantity.Amount);
    }

    private decimal AvailableQuantity(Guid? itemId, Guid? lotId, Guid? serialId)
    {
        if (itemId is null || !ScopeReady)
        {
            return 0m;
        }

        return _availability
            .Where(row => row.ItemId == itemId
                && (lotId is null || row.LotId == lotId)
                && (serialId is null || row.SerialId == serialId))
            .Sum(row => row.Available.Amount);
    }

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString() : $"{item.Code} · {item.Name}";
    }

    private string ItemCode(Guid itemId) =>
        _items.FirstOrDefault(x => x.Id == itemId)?.Code ?? "";

    private string WarehouseCode(Guid? warehouseId) =>
        warehouseId is null
            ? "—"
            : _warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? "—";

    private string LocationCode(Guid locationId) =>
        _entityLocationCodes.TryGetValue(locationId, out var code) ? code : "—";

    private string LotCode(Guid? lotId, string? code) =>
        !string.IsNullOrWhiteSpace(code) ? code : lotId is null ? "—" : "—";

    private string SerialCode(Guid? serialId, string? code) =>
        !string.IsNullOrWhiteSpace(code) ? code : serialId is null ? "—" : "—";

    private string LotCodeById(Guid? lotId) =>
        lotId is { } id && _lotCodes.TryGetValue(id, out var code) ? code : "—";

    private static bool LotExpired(DateTimeOffset? expiresAt) =>
        expiresAt is { } value && value < DateTimeOffset.UtcNow;

    private static string LotExpiryLabel(DateTimeOffset? expiresAt) =>
        expiresAt is { } value
            ? LotExpired(value)
                ? UiText.T("Expired {0}", value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : UiText.T("Expires {0}", value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : UiText.T("No expiry");

    private static string LotExpiryBadgeClass(DateTimeOffset? expiresAt) =>
        expiresAt is not null && LotExpired(expiresAt)
            ? Display.BadgeClass("expired")
            : "border-line bg-surface-2 text-muted";

    private static string LotOptionLabel(LotView lot) =>
        lot.ExpiresAt is { } expiresAt
            ? LotExpired(expiresAt)
                ? UiText.T("{0} · expires {1} (expired)", lot.Code, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : UiText.T("{0} · expires {1}", lot.Code, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : UiText.T("{0} · no expiry", lot.Code);

    private string MobileLotLabel(Guid? lotId, string? lotCode, DateTimeOffset? expiresAt) =>
        lotId is null
            ? LotCode(lotId, lotCode)
            : $"{LotCode(lotId, lotCode)} · {LotExpiryLabel(expiresAt)}";

    private string SerialCodeById(Guid? serialId) =>
        serialId is { } id && _serialCodes.TryGetValue(id, out var code) ? code : "—";

    private string DemandTypeLabel(string documentType) => documentType switch
    {
        "sales_order" => UiText.T("Sales order"),
        "production_order" => UiText.T("Production order"),
        _ => Display.Label(documentType),
    };

    private CycleCountLine? CycleCountPrimaryLine(CycleCount count) =>
        _itemFilterId is { } filter
            ? count.Lines.FirstOrDefault(line => line.ItemId == filter) ?? count.Lines.FirstOrDefault()
            : count.Lines.FirstOrDefault();

    private static string DemandKey(ReservationDemand demand) =>
        $"{demand.Module}:{demand.DocumentType}:{demand.DocumentId}";

    private string DemandOptionLabel(ReservationDemand demand) =>
        $"{demand.Module} · {DemandTypeLabel(demand.DocumentType)} · {demand.DocumentNumber} ({Display.Label(demand.Status)})";

    private string DemandLabel(Reservation reservation) =>
        !string.IsNullOrWhiteSpace(reservation.DemandRef.DocumentNumber)
            ? reservation.DemandRef.DocumentNumber
            : $"{reservation.DemandRef.Module} · {DemandTypeLabel(reservation.DemandRef.DocumentType)}";

    private string DemandHref(Reservation reservation) => reservation.DemandRef.Module switch
    {
        "Sales" when string.Equals(reservation.DemandRef.DocumentType, "sales_order", StringComparison.OrdinalIgnoreCase)
            => $"/sales/orders?entity={reservation.LegalEntityId}&order={reservation.DemandRef.DocumentId}",
        "Manufacturing" when string.Equals(reservation.DemandRef.DocumentType, "production_order", StringComparison.OrdinalIgnoreCase)
            => $"/manufacturing/orders?entity={reservation.LegalEntityId}&order={reservation.DemandRef.DocumentId}",
        _ => "",
    };

    private string AvailabilityAdjustHref(StockAvailabilityRow row) =>
        $"/stock/adjustments?entity={_entityId}&warehouse={_warehouseId}&location={row.StorageLocationId}&item={row.ItemId}{AvailabilityRowQuery(row)}";

    private string AvailabilityCountHref(StockAvailabilityRow row) =>
        $"/stock/cycle-counts?entity={_entityId}&warehouse={_warehouseId}&location={row.StorageLocationId}&item={row.ItemId}{AvailabilityRowQuery(row)}";

    private static string AvailabilityRowQuery(StockAvailabilityRow row)
    {
        var status = row.QualityHeld.Amount > 0
            ? "quality_hold"
            : row.Blocked.Amount > 0
                ? "blocked"
                : "available";
        var lot = row.LotId is { } lotId ? $"&lot={lotId}" : "";
        var serial = row.SerialId is { } serialId ? $"&serial={serialId}" : "";
        return $"&status={status}{lot}{serial}";
    }

    private string ReasonLabel(string code) =>
        ReasonOptions.FirstOrDefault(option => option.Code == code) is { } option ? UiText.T(option.Label) : code;

    private string QuantityWithUom(decimal amount, string uom) =>
        string.IsNullOrWhiteSpace(uom) ? Display.Number(amount) : $"{Display.Number(amount)} {uom}";

    private static string TimestampZone(DateTimeOffset? value, string timeZone) =>
        Display.TimestampInZoneWithOffset(value, timeZone);

    private string NormalizedOwnership(string ownership) =>
        CanUseConsignment && string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase)
            ? "consignment"
            : "owned";

    private Guid? NormalizedOwnerPartyId(string ownership, Guid? ownerPartyId) =>
        NormalizedOwnership(ownership) == "consignment"
            ? ownerPartyId ?? _consignmentPartners.FirstOrDefault()?.Id
            : null;

    private string DefaultFormOwnership() => NormalizedOwnership(_ownershipFilter);

    private Guid? DefaultFormOwnerPartyId() =>
        NormalizedOwnerPartyId(_ownershipFilter, _ownerPartyFilterId);

    private bool MatchesOwnershipFilter(string ownership, Guid? ownerPartyId)
    {
        if (!string.Equals(ownership, _ownershipFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !string.Equals(_ownershipFilter, "consignment", StringComparison.OrdinalIgnoreCase)
            || _ownerPartyFilterId is null
            || ownerPartyId == _ownerPartyFilterId;
    }

    private string OwnershipQuery()
    {
        var ownership = NormalizedOwnership(_ownershipFilter);
        var query = $"ownership={ownership}";

        if (ownership == "consignment" && NormalizedOwnerPartyId(ownership, _ownerPartyFilterId) is { } owner)
        {
            query += $"&ownerPartyId={owner}";
        }

        return query;
    }

    private string OwnershipLabel(string? ownership, Guid? ownerPartyId)
    {
        if (!string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase))
        {
            return UiText.T("Owned");
        }

        var partner = ownerPartyId is { } id
            ? _consignmentPartners.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        return partner is null
            ? UiText.T("Consignment · {0}", ShortId(ownerPartyId ?? Guid.Empty))
            : UiText.T("Consignment · {0} · {1}", partner.Code, partner.Name);
    }

    private static string OwnershipBadgeClass(string? ownership) =>
        Display.BadgeToneClass(string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase) ? "info" : "neutral");

    private string OwnerOptionLabel(BusinessPartner partner) => $"{partner.Code} · {partner.Name}";

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryParseDecimal(string? raw, out decimal value) =>
        decimal.TryParse(
            raw?.Trim(),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);

    private static bool TryParseQuantity(string raw, out string formatted, bool positiveOnly = false)
    {
        formatted = "";

        if (!TryParseDecimal(raw, out var value) || (positiveOnly ? value <= 0 : value == 0))
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }


    private sealed record ReasonOption(string Code, string Label, string Description);

    private sealed record SavedScope(Guid? EntityId, Guid? WarehouseId, Guid? LocationId, Guid? ItemId);

    private sealed class CountLineDraft
    {
        public Guid? ItemId { get; set; }
        public string StockStatus { get; set; } = "available";
        public string Ownership { get; set; } = "owned";
        public Guid? OwnerPartyId { get; set; }
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public string CountedQuantity { get; set; } = "";
        public List<LotView> Lots { get; set; } = [];
        public List<SerialView> Serials { get; set; } = [];
    }
}
