using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Reservations;

public partial class ReservationsPanel : IDisposable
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

    [Parameter] public IReadOnlyList<StockAvailabilityRow> Availability { get; set; } = [];

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private List<Reservation> _reservations = [];
    private bool _busy;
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

    private bool CanReserve => Session.HasPermission("inventory.reservation.manage");

    private bool ScopeReady => EntityId is not null && WarehouseId is not null && LocationId is not null;

    private string ScopeValidationFieldId =>
        EntityId is null ? "scope-entity" : WarehouseId is null ? "scope-warehouse" : "scope-location";

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IReadOnlyList<Reservation> DisplayedReservations =>
        !ScopeReady
            ? []
            : _reservations
                .Where(reservation => reservation.WarehouseId == WarehouseId
                    && reservation.StorageLocationId == LocationId
                    && (ItemFilterId is null || reservation.ItemId == ItemFilterId)
                    && MatchesOwnershipFilter(reservation.Ownership, reservation.OwnerPartyId))
                .OrderByDescending(reservation => reservation.CreatedAt)
                .ToList();

    private async Task LoadReservationsAsync()
    {
        _reservations = [];

        if (EntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<Reservation>($"reservations?legalEntityId={entityId}&{OwnershipQuery()}");

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
            return;
        }

        _reservations = result.Value.OrderByDescending(x => x.CreatedAt).ToList();
    }

    private async Task LoadDemandOptionsAsync()
    {
        _demandProblem = null;

        if (!CanReserve || EntityId is not { } entityId)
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

    private void ReservationOwnershipChanged()
    {
        _reservationOwnerPartyId = NormalizedOwnership(_reservationOwnership) == "consignment"
            ? _reservationOwnerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private async Task CreateReservationAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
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

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null)
        {
            await ShowFieldErrorAsync("reservation-item", UiText.T("The item is no longer in this list."));
            return;
        }

        _busy = true;
        _reservationKey ??= NewKey("stock_reservation");

        var result = await Api.PostAsync<Reservation>("reservations", new
        {
            legalEntityId = EntityId,
            itemId,
            warehouseId = WarehouseId,
            storageLocationId = LocationId,
            quantity = new { value = quantity, uom = item.BaseUom },
            demandRef = new
            {
                module = demand.Module,
                documentType = demand.DocumentType,
                documentId = demand.DocumentId,
                documentNumber = demand.DocumentNumber
            },
            lotId = _reservationLotId,
            serialId = _reservationSerialId,
            ownership = NormalizedOwnership(_reservationOwnership),
            ownerPartyId = NormalizedOwnerPartyId(_reservationOwnership, _reservationOwnerPartyId)
        }, idempotencyKey: _reservationKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Reservation created for {0}.", demand.DocumentNumber));
        ResetReservationForm();
        _reservationPanel?.Close();
        await RefreshAllViewsAsync();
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

    private async Task ConsumeReservationAsync(Reservation reservation)
    {
        SetActionProblem(null);
        SetSuccess(null);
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
                    version = reservation.DemandRef.Version
                }
            },
            idempotencyKey: NewKey("reservation_consume"),
            ifMatch: reservation.Version);

        _busy = false;

        if (!result.Ok)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Reservation consumed."));
        await RefreshAllViewsAsync();
    }

    private async Task ReleaseReservationAsync(Reservation reservation)
    {
        SetActionProblem(null);
        SetSuccess(null);
        _busy = true;

        var result = await Api.PostAsync<Reservation>(
            $"reservations/{reservation.Id}/release",
            new { },
            idempotencyKey: NewKey("reservation_release"),
            ifMatch: reservation.Version);

        _busy = false;

        if (!result.Ok)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(UiText.T("Reservation released."));
        await RefreshAllViewsAsync();
    }

    private Item? SelectedReservationItem => Items.FirstOrDefault(x => x.Id == _reservationItemId);

    private string ReservationUom => SelectedReservationItem?.BaseUom ?? "";

    private decimal ReservationAvailable =>
        AvailableQuantity(_reservationItemId, _reservationLotId, _reservationSerialId);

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

    private string OwnershipQuery()
    {
        var ownership = NormalizedOwnership(OwnershipFilter);
        var query = $"ownership={ownership}";

        if (ownership == "consignment" && NormalizedOwnerPartyId(ownership, OwnerPartyFilterId) is { } owner)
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
            ? ConsignmentPartners.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        return partner is null
            ? UiText.T("Consignment · {0}", ShortId(ownerPartyId ?? Guid.Empty))
            : UiText.T("Consignment · {0} · {1}", partner.Code, partner.Name);
    }

    private static string OwnershipBadgeClass(string? ownership) =>
        Display.BadgeToneClass(string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase) ? "info" : "neutral");

    private string OwnerOptionLabel(BusinessPartner partner) => $"{partner.Code} · {partner.Name}";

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
        _ => ""
    };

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

    private string DemandTypeLabel(string documentType) => documentType switch
    {
        "sales_order" => UiText.T("Sales order"),
        "production_order" => UiText.T("Production order"),
        _ => Display.Label(documentType)
    };

    private static bool TryParseDecimal(string? raw, out decimal value) =>
        decimal.TryParse(
            raw?.Trim(),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);

    private string? _loadedScopeSignature;
    private string? _loadedListSignature;
    private string? _loadedDemandSignature;

    protected override async Task OnParametersSetAsync()
    {
        var scopeSignature = $"{ "${EntityId}|${WarehouseId}|${LocationId}" }";
        var scopeChanged = _loadedScopeSignature is not null && _loadedScopeSignature != scopeSignature;
        _loadedScopeSignature = scopeSignature;

        if (scopeChanged)
        {
            ClearFieldErrors();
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
        }

        var demandSignature = $"{ "${EntityId}|${WarehouseId}|${LocationId}|${OwnershipFilter}|${OwnerPartyFilterId}" }";

        if (demandSignature != _loadedDemandSignature)
        {
            _loadedDemandSignature = demandSignature;
            await LoadDemandOptionsAsync();
        }

        var listSignature = $"{ "${EntityId}|${WarehouseId}|${OwnershipFilter}|${OwnerPartyFilterId}|${RefreshVersion}" }";

        if (listSignature == _loadedListSignature)
        {
            return;
        }

        _loadedListSignature = listSignature;
        await LoadReservationsAsync();
    }

    public void Dispose()
    {
        _demandSearchCts?.Cancel();
        _demandSearchCts?.Dispose();
    }
}
