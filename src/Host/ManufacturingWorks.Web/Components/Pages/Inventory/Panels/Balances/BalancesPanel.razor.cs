using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Balances;

public partial class BalancesPanel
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

    [Parameter] public EventCallback<IReadOnlyList<StockBalanceRow>> OnBalancesChanged { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;


    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private List<StockBalanceRow> _balances = [];
    private string _balanceSearch = "";
    private bool _showZeroBalances;
    private string _balanceSort = "item";
    private bool _balanceSortDescending;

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


    private bool ScopeReady => EntityId is not null && WarehouseId is not null && LocationId is not null;

    private IReadOnlyList<StockBalanceRow> DisplayedBalances
    {
        get
        {
            if (!ScopeReady)
            {
                return [];
            }

            var query = _balances
                .Where(balance => balance.WarehouseId == WarehouseId
                    && balance.StorageLocationId == LocationId
                    && (ItemFilterId is null || balance.ItemId == ItemFilterId));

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

    private async Task LoadBalancesAsync()
    {
        _balances = [];
        _ = OnBalancesChanged.InvokeAsync(_balances);

        if (EntityId is not { } entityId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StockBalanceRow>($"stock-balances?legalEntityId={entityId}&{OwnershipQuery()}");

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
            return;
        }

        _balances = result.Value;
        _ = OnBalancesChanged.InvokeAsync(_balances);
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

    private void ClearBalanceSearch() => _balanceSearch = "";

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString() : $"{item.Code} · {item.Name}";
    }

    private string ItemCode(Guid itemId) =>
        Items.FirstOrDefault(x => x.Id == itemId)?.Code ?? "";

    private string WarehouseCode(Guid? warehouseId) =>
        warehouseId is null
            ? "—"
            : Warehouses.FirstOrDefault(x => x.Id == warehouseId)?.Code ?? "—";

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

    private static bool LotExpired(DateTimeOffset? expiresAt) =>
        expiresAt is { } value && value < DateTimeOffset.UtcNow;

    private string NormalizedOwnership(string ownership) =>
        CanUseConsignment && string.Equals(ownership, "consignment", StringComparison.OrdinalIgnoreCase)
            ? "consignment"
            : "owned";

    private Guid? NormalizedOwnerPartyId(string ownership, Guid? ownerPartyId) =>
        NormalizedOwnership(ownership) == "consignment"
            ? ownerPartyId ?? ConsignmentPartners.FirstOrDefault()?.Id
            : null;

    private static string ShortId(Guid id) => id.ToString()[..8];

    private string? _loadedSignature;

    protected override async Task OnParametersSetAsync()
    {
        var signature = $"{ "${EntityId}|${OwnershipFilter}|${OwnerPartyFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadBalancesAsync();
    }
}
