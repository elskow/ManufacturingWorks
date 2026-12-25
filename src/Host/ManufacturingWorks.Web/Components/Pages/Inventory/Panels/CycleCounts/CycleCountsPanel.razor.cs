using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.CycleCounts;

public partial class CycleCountsPanel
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

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";

    private static readonly string[] StockStatuses =
    [
        "available", "quality_hold", "blocked", "scrap"
    ];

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

    private List<CycleCount> _cycleCounts = [];
    private bool _busy;
    private CreatePanel? _countPanel;
    private List<CountLineDraft> _countLines = [new()];
    private string? _countKey;
    private bool _countReview;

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

    private IReadOnlyList<CycleCount> DisplayedCycleCounts =>
        !ScopeReady
            ? []
            : _cycleCounts
                .Where(count => count.WarehouseId == WarehouseId
                    && count.StorageLocationId == LocationId
                    && (ItemFilterId is null || count.Lines.Any(line => line.ItemId == ItemFilterId))
                    && count.Lines.Any(line => MatchesOwnershipFilter(line.Ownership, line.OwnerPartyId)))
                .OrderByDescending(count => count.CountedAt)
                .ToList();

    private async Task LoadCycleCountsAsync()
    {
        _cycleCounts = [];

        if (EntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<CycleCount>($"cycle-counts?legalEntityId={entityId}");

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
            return;
        }

        _cycleCounts = result.Value.OrderByDescending(x => x.CountedAt).ToList();
    }

    private async Task ApplyCountScanAsync(ItemScanMatch match)
    {
        SetActionProblem(null);
        var line = _countLines.FirstOrDefault(candidate => candidate.ItemId is null);

        if (line is null)
        {
            line = new CountLineDraft { Ownership = DefaultFormOwnership(), OwnerPartyId = DefaultFormOwnerPartyId() };
            _countLines.Add(line);
        }

        line.ItemId = match.Item.Id;
        await CountLineItemChangedAsync(line);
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
        Items.FirstOrDefault(item => item.Id == line.ItemId)?.BaseUom ?? "";

    private decimal? CountLineCounted(CountLineDraft line) =>
        TryParseDecimal(line.CountedQuantity, out var counted) && counted >= 0 ? counted : null;

    private void CountLineOwnershipChanged(CountLineDraft line)
    {
        line.OwnerPartyId = NormalizedOwnership(line.Ownership) == "consignment"
            ? line.OwnerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;
    }

    private decimal? CountLineDifference(CountLineDraft line) =>
        CountLineCounted(line) is { } counted ? counted - CountLineProjected(line) : null;

    private async Task PrepareCountReviewAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);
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

            if (line.ItemId is not { } itemId || Items.All(item => item.Id != itemId))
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
        SetActionProblem(null);
    }

    private async Task ConfirmCycleCountAsync()
    {
        SetActionProblem(null);
        SetSuccess(null);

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

            var item = Items.FirstOrDefault(x => x.Id == itemId);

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
                ownerPartyId = NormalizedOwnerPartyId(line.Ownership, line.OwnerPartyId)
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
            legalEntityId = EntityId,
            warehouseId = WarehouseId,
            storageLocationId = LocationId,
            countedAt = DateTimeOffset.UtcNow,
            lines
        }, idempotencyKey: _countKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            return;
        }

        SetSuccess(result.Value.Status switch
        {
            "posted" => UiText.T("Cycle count {0} posted.", result.Value.Number),
            "pending_approval" => UiText.T("Cycle count {0} recorded and awaits approval.", result.Value.Number),
            _ => UiText.T("Cycle count {0} recorded as {1}.", result.Value.Number, Display.Label(result.Value.Status))
        });
        ResetCountForm();
        _countPanel?.Close();
        await RefreshAllViewsAsync();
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
        SetActionProblem(null);
        SetSuccess(null);
        _busy = true;

        var result = await Api.PostAsync<CycleCount>(
            $"cycle-counts/{count.Id}/post",
            new { },
            idempotencyKey: NewKey("cycle_count_post"),
            ifMatch: count.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetActionProblem(result.Problem);
            await LoadCycleCountsAsync();
            return;
        }

        SetSuccess(UiText.T("Cycle count {0} posted.", result.Value.Number));
        await RefreshAllViewsAsync();
    }

    private CycleCountLine? CycleCountPrimaryLine(CycleCount count) =>
        ItemFilterId is { } filter
            ? count.Lines.FirstOrDefault(line => line.ItemId == filter) ?? count.Lines.FirstOrDefault()
            : count.Lines.FirstOrDefault();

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
            ClearFieldErrors();
            _countLines = [new CountLineDraft { Ownership = DefaultFormOwnership(), OwnerPartyId = DefaultFormOwnerPartyId() }];
            _countReview = false;
            _countKey = null;
        }

        await ApplyPreselectAsync();

        var signature = $"{ "${EntityId}|${WarehouseId}|${OwnershipFilter}|${OwnerPartyFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadCycleCountsAsync();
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

        var line = new CountLineDraft
        {
            ItemId = itemId,
            StockStatus = status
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

        if (CanAdjust && Active)
        {
            _ = OnOpenPanelRequested.InvokeAsync("create-cycle-count");
        }
    }
}
