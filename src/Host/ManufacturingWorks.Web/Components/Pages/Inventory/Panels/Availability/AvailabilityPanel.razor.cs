using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Availability;

public partial class AvailabilityPanel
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

    [Parameter] public EventCallback<IReadOnlyList<StockAvailabilityRow>> OnAvailabilityChanged { get; set; }

    [Parameter] public EventCallback<string> OnOpenPanelRequested { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;


    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private List<StockAvailabilityRow> _availability = [];
    private bool _availabilityTruncated;
    private string _availabilitySearch = "";
    private string _availabilitySort = "item";
    private bool _availabilitySortDescending;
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



    private IReadOnlyList<StockAvailabilityRow> DisplayedAvailability
    {
        get
        {
            var query = _availability.AsEnumerable();

            if (ItemFilterId is { } itemId)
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

    private async Task LoadAvailabilityAsync()
    {
        _availability = [];
        _ = OnAvailabilityChanged.InvokeAsync(_availability);
        _availabilityTruncated = false;

        if (EntityId is not { } entityId || LocationId is not { } locationId)
        {
            return;
        }

        var path = $"stock-availability?legalEntityId={entityId}&storageLocationId={locationId}&limit=200&{OwnershipQuery()}";

        if (WarehouseId is { } warehouseId)
        {
            path += $"&warehouseId={warehouseId}";
        }

        var result = await Api.GetAsync<Page<StockAvailabilityRow>>(path);

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
            return;
        }

        _availability = result.Value.Items.ToList();
        _ = OnAvailabilityChanged.InvokeAsync(_availability);
        _availabilityTruncated = result.Value.Meta.HasMore;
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

    private void ClearAvailabilitySearch() => _availabilitySearch = "";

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

        _ = OnOpenPanelRequested.InvokeAsync("lot-genealogy");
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

        if (EntityId is { } genealogyEntityId)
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
        var item = Items.FirstOrDefault(candidate => candidate.Id == lot.ItemId);
        var itemLabel = item is null ? UiText.T("Unknown item") : $"{item.Code} · {item.Name}";

        return lot.ExpiresAt is { } expiresAt
            ? LotExpired(expiresAt)
                ? UiText.T("{0} · {1} · expires {2} (expired)", lot.Code, itemLabel, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                : UiText.T("{0} · {1} · expires {2}", lot.Code, itemLabel, expiresAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
            : UiText.T("{0} · {1} · no expiry", lot.Code, itemLabel);
    }

    private string? GenealogyProductionHref(Guid? productionOrderId) =>
        productionOrderId is { } orderId && EntityId is { } entityId
            ? $"/manufacturing/orders?entity={entityId}&order={orderId}"
            : null;

    private string? GenealogyDeliveryHref(Guid? deliveryId) =>
        deliveryId is { } delivery && EntityId is { } entityId
            ? $"/sales/deliveries?entity={entityId}&delivery={delivery}"
            : null;

    private string AvailabilityAdjustHref(StockAvailabilityRow row) =>
        $"/stock/adjustments?entity={EntityId}&warehouse={WarehouseId}&location={row.StorageLocationId}&item={row.ItemId}{AvailabilityRowQuery(row)}";

    private string AvailabilityCountHref(StockAvailabilityRow row) =>
        $"/stock/cycle-counts?entity={EntityId}&warehouse={WarehouseId}&location={row.StorageLocationId}&item={row.ItemId}{AvailabilityRowQuery(row)}";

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

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString() : $"{item.Code} · {item.Name}";
    }

    private string ItemCode(Guid itemId) =>
        Items.FirstOrDefault(x => x.Id == itemId)?.Code ?? "";

    private string LocationCode(Guid locationId) =>
        EntityLocationCodes.TryGetValue(locationId, out var code) ? code : "—";

    private string LotCode(Guid? lotId, string? code) =>
        !string.IsNullOrWhiteSpace(code) ? code : lotId is null ? "—" : "—";

    private string SerialCode(Guid? serialId, string? code) =>
        !string.IsNullOrWhiteSpace(code) ? code : serialId is null ? "—" : "—";

    private string MobileLotLabel(Guid? lotId, string? lotCode, DateTimeOffset? expiresAt) =>
        lotId is null
            ? LotCode(lotId, lotCode)
            : $"{LotCode(lotId, lotCode)} · {LotExpiryLabel(expiresAt)}";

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

    private static string TimestampZone(DateTimeOffset? value, string timeZone) =>
        Display.TimestampInZoneWithOffset(value, timeZone);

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

    private string NormalizedOwnership(string ownership) =>
        CanUseConsignment && string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase)
            ? "consignment"
            : "owned";

    private Guid? NormalizedOwnerPartyId(string ownership, Guid? ownerPartyId) =>
        NormalizedOwnership(ownership) == "consignment"
            ? ownerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;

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
            ResetGenealogy();
        }

        var signature = $"{ "${EntityId}|${WarehouseId}|${LocationId}|${OwnershipFilter}|${OwnerPartyFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadAvailabilityAsync();
    }

    private void ResetGenealogy()
    {
        _genealogyCode = "";
        _genealogySearchError = "";
        _genealogyLots = [];
        _genealogyLotId = null;
        _genealogyGraph = null;
        _genealogyProblem = null;
        _genealogySearched = false;
        _genealogyLotCodes.Clear();
    }
}
