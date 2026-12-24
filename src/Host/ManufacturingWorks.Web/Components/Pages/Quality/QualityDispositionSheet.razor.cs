using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Quality;

public partial class QualityDispositionSheet
{
    [Parameter, EditorRequired] public Inspection Inspection { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public EventCallback<string> OnCompleted { get; set; }

    [Parameter] public EventCallback OnCancel { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private static readonly (string Value, string Label)[] Decisions =
    [
        ("rework", "Rework to blocked stock"),
        ("accept", "Accept to available"),
        ("reject", "Reject to blocked"),
        ("return_to_supplier", "Return to supplier"),
        ("scrap", "Scrap")
    ];

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private List<DispositionRow> _rows = [];
    private string? _contextProblem;
    private List<StockBalanceRow> _stockRows = [];
    private Dictionary<Guid, string> _warehouseCodes = [];
    private Dictionary<Guid, string> _locationCodes = [];
    private List<Facility> _facilities = [];

    protected override async Task OnInitializedAsync()
    {
        var nonconformances = await Api.GetAllAsync<Nonconformance>(
            $"nonconformances?legalEntityId={Inspection.LegalEntityId}");

        if (!nonconformances.Ok || nonconformances.Value is null)
        {
            _problem = nonconformances.Problem;
            _loading = false;
            return;
        }

        var facilities = await Api.GetAllAsync<Facility>("facilities");
        _facilities = facilities.Ok && facilities.Value is not null
            ? facilities.Value
                .Where(x => x.LegalEntityId == Inspection.LegalEntityId && x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ToList()
            : [];

        _rows = nonconformances.Value
            .Where(row => row.InspectionId == Inspection.Id
                && row.Status == "open"
                && row.RemainingQuantity.Amount > 0)
            .Select(row => new DispositionRow(
                row.Id,
                row.NonconformanceNumber,
                ItemName(row.ItemId),
                row.ItemId,
                row.LotId ?? Inspection.LotId,
                row.RemainingQuantity.Amount,
                row.RemainingQuantity.Uom,
                row.Version)
            {
                Quantity = SheetInputs.Quantity(row.RemainingQuantity.Amount)
            })
            .ToList();

        await LoadStockContextAsync();
        _loading = false;
    }

    private async Task LoadStockContextAsync()
    {
        _contextProblem = null;
        _stockRows = [];
        _warehouseCodes = [];
        _locationCodes = [];

        if (_rows.Count == 0)
        {
            return;
        }

        try
        {
            foreach (var itemId in _rows.Select(row => row.ItemId).Distinct())
            {
                var balances = await Api.GetAllAsync<StockBalanceRow>(
                    $"stock-balances?legalEntityId={Inspection.LegalEntityId}&itemId={itemId}");

                if (!balances.Ok || balances.Value is null)
                {
                    _contextProblem = UiText.T("Stock context unavailable.");
                    return;
                }

                _stockRows.AddRange(balances.Value);
            }

            var warehouses = await Api.GetAllAsync<Warehouse>(
                $"warehouses?legalEntityId={Inspection.LegalEntityId}");

            if (warehouses.Ok && warehouses.Value is not null)
            {
                _warehouseCodes = warehouses.Value.ToDictionary(x => x.Id, x => x.Code);
                var warehouseIds = _stockRows.Select(row => row.WarehouseId).Distinct().ToArray();

                foreach (var warehouseId in warehouseIds)
                {
                    var locations = await Api.GetAllAsync<StorageLocation>(
                        $"warehouses/{warehouseId}/storage-locations");

                    if (locations.Ok && locations.Value is not null)
                    {
                        foreach (var location in locations.Value)
                        {
                            _locationCodes[location.Id] = location.Code;
                        }
                    }
                }
            }
        }
        catch
        {
            _contextProblem = UiText.T("Stock context unavailable.");
        }
    }

    private IReadOnlyList<string> LotContextLines(DispositionRow row)
    {
        if (row.LotId is not { } lotId)
        {
            return [UiText.T("No lot recorded")];
        }

        var matching = _stockRows
            .Where(balance => balance.ItemId == row.ItemId && balance.LotId == lotId)
            .OrderBy(balance => balance.WarehouseId)
            .ThenBy(balance => balance.StorageLocationId)
            .ThenBy(balance => balance.StockStatus, StringComparer.Ordinal)
            .ToList();

        if (matching.Count == 0)
        {
            return [UiText.T("Lot {0} · no stock on hand", QualitySupport.ShortId(lotId))];
        }

        return matching
            .Select(balance =>
            {
                var warehouse = _warehouseCodes.GetValueOrDefault(balance.WarehouseId)
                    ?? QualitySupport.ShortId(balance.WarehouseId);
                var location = _locationCodes.GetValueOrDefault(balance.StorageLocationId)
                    ?? QualitySupport.ShortId(balance.StorageLocationId);
                return UiText.T("{0} · {1} · {2} · on hand {3}", warehouse, location, Display.Label(balance.StockStatus), Display.Quantity(balance.Quantity));
            })
            .ToList();
    }

    private string ItemName(Guid itemId) =>
        Items.FirstOrDefault(item => item.Id == itemId)?.Name
        ?? Items.FirstOrDefault(item => item.Id == itemId)?.Code
        ?? UiText.T("Item");

    private bool TryReworkDates(DispositionRow row, out DateOnly start, out DateOnly finish)
    {
        start = default;
        finish = default;

        if (row.Decision != "rework" || !row.CreateRework)
        {
            return true;
        }

        return DateOnly.TryParse(row.ReworkStart, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out start)
            && DateOnly.TryParse(row.ReworkFinish, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out finish)
            && start <= finish;
    }

    private async Task DisposeAsync()
    {
        if (_busy)
        {
            return;
        }

        _problem = null;

        foreach (var row in _rows.Where(row => !row.Posted))
        {
            if (!SheetInputs.TryQuantity(row.Quantity, out var quantity) || quantity > row.Remaining)
            {
                _problem = new ApiProblem(
                    "WEB_DISPOSITION_QUANTITY_INVALID",
                    UiText.T("{0}: enter a quantity between 0 and the remaining {1} {2}.", row.Number, SheetInputs.Quantity(row.Remaining), row.Uom),
                    422,
                    new Dictionary<string, string> { ["quantity"] = UiText.T("Out of range.") });
                return;
            }
        }

        _busy = true;
        var reworkOrderNumbers = new List<string>();

        foreach (var row in _rows.Where(row => !row.Posted))
        {
            if (!TryReworkDates(row, out var reworkStart, out var reworkFinish))
            {
                _problem = new ApiProblem(
                    "WEB_REWORK_DATES_INVALID",
                    UiText.T("{0}: enter rework planned start and finish dates with finish on or after start.", row.Number),
                    422,
                    new Dictionary<string, string> { ["plannedStart"] = UiText.T("A valid date range is required.") });
                return;
            }
        }

        foreach (var row in _rows.Where(row => !row.Posted))
        {
            var quantity = decimal.Parse(row.Quantity, System.Globalization.CultureInfo.InvariantCulture);
            var createRework = row.Decision == "rework" && row.CreateRework;
            _ = TryReworkDates(row, out var reworkStart, out var reworkFinish);
            object payload = createRework
                ? new
                {
                    decision = row.Decision,
                    quantity = new { value = SheetInputs.Quantity(quantity), uom = row.Uom },
                    appliesToStockStatus = TargetFor(row.Decision),
                    inspectionId = Inspection.Id,
                    reworkProductionOrder = new
                    {
                        plannedStart = reworkStart.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        plannedFinish = reworkFinish.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        facilityId = row.ReworkFacilityId,
                        outputItemId = row.ItemId,
                        quantity = new { value = SheetInputs.Quantity(quantity), uom = row.Uom },
                    },
                }
                : new
                {
                    decision = row.Decision,
                    quantity = new { value = SheetInputs.Quantity(quantity), uom = row.Uom },
                    appliesToStockStatus = TargetFor(row.Decision),
                    inspectionId = Inspection.Id,
                };
            var result = await Api.PostAsync<Disposition>(
                $"nonconformances/{row.Id}/dispositions",
                payload,
                idempotencyKey: createRework
                    ? $"playground:disposition:{Inspection.Id}:{row.Id}:{row.Version}:{row.Decision}:{SheetInputs.Quantity(quantity)}:rework:{reworkStart:yyyy-MM-dd}:{reworkFinish:yyyy-MM-dd}:{row.ReworkFacilityId?.ToString("N") ?? "default"}"
                    : $"playground:disposition:{Inspection.Id}:{row.Id}:{row.Version}:{row.Decision}:{SheetInputs.Quantity(quantity)}",
                ifMatch: row.Version);

            if (!result.Ok || result.Value is null)
            {
                _busy = false;
                _problem = result.Problem;
                return;
            }

            if (!string.IsNullOrWhiteSpace(result.Value.ReworkProductionOrderNumber))
            {
                reworkOrderNumbers.Add(result.Value.ReworkProductionOrderNumber);
            }

            row.Posted = true;
        }

        _busy = false;
        var message = UiText.T("Disposed {0} nonconformance(s) from {1}.", _rows.Count, Inspection.InspectionNumber);

        if (reworkOrderNumbers.Count > 0)
        {
            message += " " + UiText.T("Rework order(s): {0}.", string.Join(", ", reworkOrderNumbers));
        }

        await OnCompleted.InvokeAsync(message);
    }

    private async Task CancelAsync()
    {
        if (_busy)
        {
            return;
        }

        await OnCancel.InvokeAsync();
    }

    private static string TargetFor(string decision) => decision switch
    {
        "accept" => "available",
        "scrap" => "scrap",
        _ => "blocked"
    };

    private sealed class DispositionRow(
        Guid id,
        string number,
        string item,
        Guid itemId,
        Guid? lotId,
        decimal remaining,
        string uom,
        int version)
    {
        public Guid Id { get; } = id;

        public string Number { get; } = number;

        public string Item { get; } = item;

        public Guid ItemId { get; } = itemId;

        public Guid? LotId { get; } = lotId;

        public decimal Remaining { get; } = remaining;

        public string Uom { get; } = uom;

        public int Version { get; } = version;

        public string Quantity { get; set; } = "";

        public string Decision { get; set; } = "rework";

        public bool CreateRework { get; set; }

        public string ReworkStart { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");

        public string ReworkFinish { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");

        public Guid? ReworkFacilityId { get; set; }

        public bool Posted { get; set; }
    }
}
