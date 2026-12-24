using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Inventory.Panels.Ledger;

public partial class LedgerPanel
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


    private static readonly string[] StockStatuses =
    [
        "available", "quality_hold", "blocked", "scrap",
    ];

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private const string TableClass =
        "w-full border-collapse text-[0.8125rem] tabular-nums [&_thead_th]:h-10 [&_thead_th]:px-3 [&_thead_th]:bg-surface [&_thead_th]:border-b [&_thead_th]:border-line-strong [&_thead_th]:text-xs [&_thead_th]:font-semibold [&_thead_th]:text-muted [&_thead_th]:whitespace-nowrap [&_td]:h-10 [&_td]:px-3 [&_td]:align-middle [&_td]:border-b [&_td]:border-line [&_tbody_tr:last-child_td]:border-b-0 [&_tbody_tr:hover]:bg-row-hover [&_tbody_tr:focus-within]:bg-selected [&_th:first-child]:min-w-36 [&_td:first-child]:font-medium";


    private List<StockLedgerEntry> _ledger = [];
    private string? _ledgerCursor;
    private bool _ledgerTruncated;
    private bool _ledgerLoading;
    private bool _ledgerLoadingMore;
    private int _ledgerPageSize = 20;
    private DateTime? _ledgerFromDate;
    private DateTime? _ledgerToDate;
    private string _ledgerStatus = "";
    private string _ledgerSort = "occurred";
    private bool _ledgerSortDescending = true;
    private bool _exporting;
    private string? _exportNote;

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


    private bool CanAdjust => Session.HasPermission("inventory.adjust.manage");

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

    private async Task LoadLedgerAsync()
    {
        if (EntityId is not { } entityId)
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
                SetPageProblem(result.Problem);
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
        if (EntityId is not { } entityId || _ledgerCursor is not { } cursor || _ledgerLoadingMore)
        {
            return;
        }

        SetPageProblem(null);
        _ledgerLoadingMore = true;
        var result = await Api.GetAsync<Page<StockLedgerEntry>>(LedgerPath(entityId, cursor));
        _ledgerLoadingMore = false;

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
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

        if (ItemFilterId is { } itemId)
        {
            query += $"&itemId={itemId}";
        }

        if (WarehouseId is { } warehouseId)
        {
            query += $"&warehouseId={warehouseId}";
        }

        if (LocationId is { } locationId)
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
        SetPageProblem(null);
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
        if (EntityId is not { } entityId || _exporting)
        {
            return;
        }

        SetPageProblem(null);
        _exporting = true;
        _exportNote = null;
        var path = $"stock-ledger-entries?legalEntityId={entityId}{LedgerFilterQuery()}";

        var result = await Api.GetAllAsync<StockLedgerEntry>(path, ApiClient.MaxExportRows);
        _exporting = false;

        if (!result.Ok || result.Value is null)
        {
            SetPageProblem(result.Problem);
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

    private string DemandTypeLabel(string documentType) => documentType switch
    {
        "sales_order" => UiText.T("Sales order"),
        "production_order" => UiText.T("Production order"),
        _ => Display.Label(documentType),
    };

    private static string ShortId(Guid id) => id.ToString()[..8];

    private string? _loadedSignature;

    protected override async Task OnParametersSetAsync()
    {
        var signature = $"{ "${EntityId}|${WarehouseId}|${LocationId}|${ItemFilterId}|${RefreshVersion}" }";

        if (signature == _loadedSignature)
        {
            return;
        }

        _loadedSignature = signature;
        await LoadLedgerAsync();
    }
}
