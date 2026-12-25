using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Adjustments;

public partial class AdjustmentsPanel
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

    [Parameter] public Guid? ItemPreselect { get; set; }

    [Parameter] public Guid? LotPreselect { get; set; }

    [Parameter] public Guid? SerialPreselect { get; set; }

    [Parameter] public string? StatusPreselect { get; set; }

    [Parameter] public string? QuantityPreselect { get; set; }

    [Parameter] public Guid? ReversalOfPreselect { get; set; }

    [Parameter] public EventCallback<string> OnOpenPanelRequested { get; set; }

    [Parameter] public IReadOnlyList<StockBalanceRow> Balances { get; set; } = [];

    private string ApprovalThresholdLabel => UiText.T("1% of the on-hand value of the affected stock key");

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";

    private static readonly string[] StockStatuses =
    [
        "available", "quality_hold", "blocked", "scrap"
    ];

    private static readonly ReasonOption[] ReasonOptions =
    [
        new("cycle_count", "Cycle count correction", "Use after a physical count found a difference."),
        new("damaged", "Damaged or spoiled", "Stock is no longer usable."),
        new("found", "Stock found", "Unrecorded stock was located."),
        new("lost", "Stock lost or missing", "Stock cannot be located."),
        new("receiving_error", "Receiving correction", "Correct a goods receipt quantity."),
        new("issue_error", "Issue correction", "Correct an issue or consumption quantity."),
        new("recount", "Recount correction", "Correct an earlier count entry."),
        new("other", "Other", "Enter a short reason code.")
    ];

    private sealed record ReasonOption(string Code, string Label, string Description);

    private List<StockAdjustment> _adjustments = [];
    private bool _busy;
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
    private readonly Dictionary<Guid, string> _lotCodes = [];
    private readonly Dictionary<Guid, string> _serialCodes = [];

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

    private bool CanAdjust => Session.HasPermission("inventory.adjust.manage");

    private bool CanApproveAdjustments => Session.HasPermission("inventory.adjust.approve");

    private bool ScopeReady => EntityId is not null && WarehouseId is not null && LocationId is not null;

    private string ScopeValidationFieldId =>
        EntityId is null ? "scope-entity" : WarehouseId is null ? "scope-warehouse" : "scope-location";

    private IEnumerable<Item> ActiveItems => Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IReadOnlyList<StockAdjustment> DisplayedAdjustments =>
        !ScopeReady
            ? []
            : _adjustments
                .Where(adjustment => adjustment.WarehouseId == WarehouseId
                    && adjustment.StorageLocationId == LocationId
                    && (ItemFilterId is null || adjustment.ItemId == ItemFilterId)
                    && MatchesOwnershipFilter(adjustment.Ownership, adjustment.OwnerPartyId))
                .OrderByDescending(adjustment => adjustment.PostedAt)
                .ToList();

    private async Task LoadAdjustmentsAsync()
    {
        _adjustments = [];

        if (EntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StockAdjustment>($"stock-adjustments?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
            return;
        }

        _adjustments = result.Value.OrderByDescending(x => x.PostedAt).ToList();
        await LoadAdjustmentTrackingCodesAsync(_adjustments);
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

    private void AdjustmentOwnershipChanged()
    {
        _adjustOwnerPartyId = NormalizedOwnership(_adjustOwnership) == "consignment"
            ? _adjustOwnerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private async Task PrepareAdjustmentReviewAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
        ClearFieldErrors();

        if (!ScopeReady)
        {
            await ShowFieldErrorAsync(ScopeValidationFieldId, UiText.T("Choose a legal entity, warehouse, and storage location."));
            return;
        }

        if (_adjustItemId is not { } itemId || Items.All(x => x.Id != itemId))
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
        SetActionProblem(null);
    }

    private async Task ConfirmAdjustmentAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);

        if (!ScopeReady || _adjustItemId is not { } itemId)
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null || !TryParseDecimal(_adjustQuantity, out var delta) || delta == 0m)
        {
            return;
        }

        _busy = true;
        _adjustKey ??= NewKey("stock_adjustment");

        var result = await Api.PostAsync<StockAdjustment>("stock-adjustments", new
        {
            legalEntityId = EntityId,
            itemId,
            warehouseId = WarehouseId,
            storageLocationId = LocationId,
            stockStatus = _adjustStatus,
            quantityDelta = new { value = delta.ToString("0.000000", CultureInfo.InvariantCulture), uom = item.BaseUom },
            reasonCode = AdjustReasonResolved,
            lotId = _adjustLotId,
            serialId = _adjustSerialId,
            reversalOf = _adjustReversalOf,
            ownership = NormalizedOwnership(_adjustOwnership),
            ownerPartyId = NormalizedOwnerPartyId(_adjustOwnership, _adjustOwnerPartyId)
        }, idempotencyKey: _adjustKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(string.Equals(result.Value.Status, "pending_approval", StringComparison.Ordinal)
            ? UiText.T("Adjustment {0} recorded and awaits approval.", result.Value.Number)
            : UiText.T("Adjustment {0} posted.", result.Value.Number));
        ResetAdjustmentForm();
        _adjustPanel?.Close();
        await RefreshAllViewsAsync();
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

    private async Task PostAdjustmentAsync(StockAdjustment adjustment)
    {
        SetActionProblem(null);
        SetSuccess(null);
        _busy = true;

        var result = await Api.PostAsync<StockAdjustment>(
            $"stock-adjustments/{adjustment.Id}/post",
            new { },
            idempotencyKey: NewKey("stock_adjustment_post"),
            ifMatch: adjustment.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            await LoadAdjustmentsAsync();
            return;
        }

        SetSuccess(UiText.T("Adjustment {0} posted.", result.Value.Number));
        await RefreshAllViewsAsync();
    }

    private Item? SelectedAdjustItem => Items.FirstOrDefault(x => x.Id == _adjustItemId);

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

    private string LotCodeById(Guid? lotId) =>
        lotId is { } id && _lotCodes.TryGetValue(id, out var code) ? code : "—";

    private string SerialCodeById(Guid? serialId) =>
        serialId is { } id && _serialCodes.TryGetValue(id, out var code) ? code : "—";

    private static string LotOptionLabel(LotView lot) =>
        lot.ExpiresAt is { } expiresAt
            ? LotExpired(expiresAt)
                ? UiText.T("{0} · expires {1} (expired)", lot.Code, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : UiText.T("{0} · expires {1}", lot.Code, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : UiText.T("{0} · no expiry", lot.Code);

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

    private decimal StockKeyQuantity(Guid? itemId, string status, Guid? lotId, Guid? serialId, string ownership = "owned", Guid? ownerPartyId = null)
    {
        if (itemId is null || !ScopeReady)
        {
            return 0m;
        }

        return Balances
            .Where(balance => balance.ItemId == itemId
                && balance.WarehouseId == WarehouseId
                && balance.StorageLocationId == LocationId
                && balance.StockStatus == status
                && balance.LotId == lotId
                && balance.SerialId == serialId
                && string.Equals(balance.Ownership, ownership, StringComparison.OrdinalIgnoreCase)
                && balance.OwnerPartyId == ownerPartyId)
            .Sum(balance => balance.Quantity.Amount);
    }

    private static bool TryParseDecimal(string? raw, out decimal value) =>
        decimal.TryParse(
            raw?.Trim(),
            NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,
            out value);

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool LotExpired(DateTimeOffset? expiresAt) =>
        expiresAt is { } value && value < DateTimeOffset.UtcNow;

    private static string ShortId(Guid id) => id.ToString()[..8];

    private string? _loadedScopeSignature;
    private string? _loadedSignature;
    private string? _appliedPreselectSignature;

    protected override async Task OnParametersSetAsync()
    {
        var scopeSignature = $"{ "${EntityId}|${WarehouseId}|${LocationId}" }";
        var scopeChanged = _loadedScopeSignature is not null && _loadedScopeSignature != scopeSignature;
        _loadedScopeSignature = scopeSignature;

        if (scopeChanged)
        {
            ResetFormState();
        }

        await ApplyPreselectAsync();

        var signature = $"{ "${EntityId}|${WarehouseId}|${OwnershipFilter}|${OwnerPartyFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadAdjustmentsAsync();
    }

    private void ResetFormState()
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
    }

    private async Task ApplyPreselectAsync()
    {
        var signature = $"{ "${ItemPreselect}|${LotPreselect}|${SerialPreselect}|${StatusPreselect}|${QuantityPreselect}|${ReversalOfPreselect}" }";

        if (signature == _appliedPreselectSignature)
        {
            return;
        }

        _appliedPreselectSignature = signature;

        if (ItemPreselect is not { } itemId || Items.All(item => item.Id != itemId))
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

        if (CanAdjust && Active)
        {
            _ = OnOpenPanelRequested.InvokeAsync("create-inventory-adjustment");
        }
    }
}
