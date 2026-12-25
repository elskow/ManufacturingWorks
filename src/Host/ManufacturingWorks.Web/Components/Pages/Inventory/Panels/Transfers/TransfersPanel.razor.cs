using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Transfers;

public partial class TransfersPanel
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

    [Parameter] public Guid? DefaultToWarehouseId { get; set; }

    [Parameter] public IReadOnlyList<StockAvailabilityRow> Availability { get; set; } = [];

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private List<StockTransfer> _transfers = [];
    private bool _transfersOverdueOnly;
    private bool _busy;
    private bool _scopeBusy;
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
    private Guid? _toWarehouseId;
    private Guid? _toLocationId;
    private List<StorageLocation> _toLocations = [];

    private void SetPageProblem(ApiProblem? problem)
    {
        _ = OnPageProblemChanged.InvokeAsync(problem);
    }

    private ApiProblem? _actionProblem;

    private void SetActionProblem(ApiProblem? problem)
    {
        _actionProblem = problem;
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
            () => Js.InvokeVoidAsync("mwShell.focusById", fieldId).AsTask());
    }

    private void ClearFieldErrors() => _fieldErrors.Clear();

    private bool CanTransfer => Session.HasPermission("inventory.transfer.manage");

    private bool ScopeReady => EntityId is not null && WarehouseId is not null && LocationId is not null;

    private string ScopeValidationFieldId =>
        EntityId is null ? "scope-entity" : WarehouseId is null ? "scope-warehouse" : "scope-location";

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private List<Warehouse> WarehousesForEntity =>
        Warehouses
            .Where(x => x.LegalEntityId == EntityId && x.Status == "active")
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();

    private IReadOnlyList<StockTransfer> DisplayedTransfers =>
        !ScopeReady
            ? []
            : _transfers
                .Where(transfer =>
                    ((transfer.FromWarehouseId == WarehouseId && transfer.FromStorageLocationId == LocationId)
                        || (transfer.ToWarehouseId == WarehouseId && transfer.ToStorageLocationId == LocationId))
                    && (ItemFilterId is null || transfer.ItemId == ItemFilterId)
                    && (MatchesOwnershipFilter(transfer.FromOwnership, transfer.FromOwnerPartyId)
                        || MatchesOwnershipFilter(transfer.ToOwnership, transfer.ToOwnerPartyId)))
                .OrderByDescending(transfer => transfer.IssuedAt)
                .ToList();

    private async Task LoadTransfersAsync()
    {
        _transfers = [];

        if (EntityId is not { } entityId)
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
            SetPageProblem(result.Problem);
            return;
        }

        _transfers = result.Value.OrderByDescending(x => x.IssuedAt).ToList();
    }

    private async Task TransfersOverdueChangedAsync()
    {
        if (_scopeBusy)
        {
            return;
        }

        _scopeBusy = true;
        SetActionProblem(null);

        try
        {
            await LoadTransfersAsync();
        }
        finally
        {
            _scopeBusy = false;
        }
    }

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

    private void TransferFromOwnershipChanged()
    {
        _transferFromOwnerPartyId = NormalizedOwnership(_transferFromOwnership) == "consignment"
            ? _transferFromOwnerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private void TransferToOwnershipChanged()
    {
        _transferToOwnerPartyId = NormalizedOwnership(_transferToOwnership) == "consignment"
            ? _transferToOwnerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private async Task CreateTransferAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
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

        if (WarehouseId == _toWarehouseId && LocationId == _toLocationId)
        {
            await ShowFieldErrorAsync("transfer-to-location", UiText.T("The source and destination are the same."));
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == _transferItemId);

        if (item is null)
        {
            await ShowFieldErrorAsync("transfer-item", UiText.T("The item is no longer in this list."));
            return;
        }

        _busy = true;
        _transferKey ??= NewKey("stock_transfer");

        var result = await Api.PostAsync<StockTransfer>("stock-transfers", new
        {
            legalEntityId = EntityId,
            itemId = _transferItemId,
            quantity = new { value = quantity, uom = item.BaseUom },
            fromWarehouseId = WarehouseId,
            fromStorageLocationId = LocationId,
            toWarehouseId = _toWarehouseId,
            toStorageLocationId = _toLocationId,
            lotId = _transferLotId,
            serialId = _transferSerialId,
            fromOwnership = NormalizedOwnership(_transferFromOwnership),
            fromOwnerPartyId = NormalizedOwnerPartyId(_transferFromOwnership, _transferFromOwnerPartyId),
            toOwnership = NormalizedOwnership(_transferToOwnership),
            toOwnerPartyId = NormalizedOwnerPartyId(_transferToOwnership, _transferToOwnerPartyId)
        }, idempotencyKey: _transferKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Transfer {0} issued.", result.Value.Reference));
        ResetTransferForm();
        _transferPanel?.Close();
        await RefreshAllViewsAsync();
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
        SetActionProblem(null);
        SetSuccess(null);
        _busy = true;

        var result = await Api.PostAsync<StockTransfer>(
            $"stock-transfers/{transfer.Id}/receive",
            idempotencyKey: NewKey("stock_transfer_receipt"),
            ifMatch: transfer.Version);

        _busy = false;

        if (!result.Ok)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Transfer {0} received.", transfer.Reference));
        await RefreshAllViewsAsync();
    }

    private Item? SelectedTransferItem => Items.FirstOrDefault(x => x.Id == _transferItemId);

    private string TransferUom => SelectedTransferItem?.BaseUom ?? "";

    private decimal TransferAvailable =>
        AvailableQuantity(_transferItemId, _transferLotId, _transferSerialId);

    private decimal AvailableQuantity(Guid? itemId, Guid? lotId, Guid? serialId)
    {
        if (itemId is null || !ScopeReady)
        {
            return 0m;
        }

        return Availability
            .Where(row => row.ItemId == itemId
                && (lotId is null || row.LotId == lotId)
                && (serialId is null || row.SerialId == serialId))
            .Sum(row => row.Available.Amount);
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
            SetActionProblem(result.Problem);
            return;
        }

        foreach (var location in result.Value)
        {
            EntityLocationCodes[location.Id] = location.Code;
        }

        _toLocations = result.Value
            .Where(x => x.Status == "active")
            .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();
        _toLocationId = _toLocations.FirstOrDefault(x => x.IsDefault)?.Id ?? _toLocations.FirstOrDefault()?.Id;
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString() : $"{item.Code} · {item.Name}";
    }

    private string WarehouseCode(Guid? warehouseId) =>
        warehouseId is null
            ? "—"
            : Warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? "—";

    private string LocationCode(Guid locationId) =>
        EntityLocationCodes.TryGetValue(locationId, out var code) ? code : "—";

    private static string LotOptionLabel(LotView lot) =>
        lot.ExpiresAt is { } expiresAt
            ? LotExpired(expiresAt)
                ? UiText.T("{0} · expires {1} (expired)", lot.Code, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : UiText.T("{0} · expires {1}", lot.Code, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : UiText.T("{0} · no expiry", lot.Code);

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
            ? ownerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;

    private string DefaultFormOwnership() => NormalizedOwnership(OwnershipFilter);

    private Guid? DefaultFormOwnerPartyId() =>
        NormalizedOwnerPartyId(OwnershipFilter, OwnerPartyFilterId);

    private bool MatchesOwnershipFilter(string ownership, Guid? ownerPartyId)
    {
        if (!string.Equals(ownership, OwnershipFilter, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return !string.Equals(OwnershipFilter, "consignment", StringComparison.OrdinalIgnoreCase)
            || OwnerPartyFilterId is null
            || ownerPartyId == OwnerPartyFilterId;
    }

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

    private string OwnerOptionLabel(BusinessPartner partner) => $"{partner.Code} · {partner.Name}";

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

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool LotExpired(DateTimeOffset? expiresAt) =>
        expiresAt is { } value && value < DateTimeOffset.UtcNow;

    private static string ShortId(Guid id) => id.ToString()[..8];

    private static bool TryParseDecimal(string? raw, out decimal value) =>
        decimal.TryParse(
            raw?.Trim(),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);

    private string? _loadedScopeSignature;
    private string? _loadedSignature;
    private Guid? _loadedWarehouseId;

    protected override async Task OnParametersSetAsync()
    {
        var scopeSignature = $"{ "${EntityId}|${WarehouseId}|${LocationId}" }";
        var scopeChanged = _loadedScopeSignature is not null && _loadedScopeSignature != scopeSignature;
        var warehouseChanged = _loadedWarehouseId is not null && _loadedWarehouseId != WarehouseId;
        var firstLoad = _loadedScopeSignature is null;
        _loadedScopeSignature = scopeSignature;
        _loadedWarehouseId = WarehouseId;

        if (scopeChanged)
        {
            ClearFieldErrors();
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
        }

        if (firstLoad || warehouseChanged)
        {
            _toWarehouseId = DefaultToWarehouseId;
            await ToWarehouseChangedAsync();
        }
        else if (scopeChanged)
        {
            _toLocationId = null;
        }

        var signature = $"{ "${EntityId}|${WarehouseId}|${OwnershipFilter}|${OwnerPartyFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadTransfersAsync();
    }
}
