using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class ReceiveSheet
{
    [Parameter, EditorRequired] public PurchaseOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public DateOnly Today { get; set; }

    [Parameter] public EventCallback<string> OnCompleted { get; set; }

    [Parameter] public EventCallback OnCancel { get; set; }

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private List<Warehouse> _warehouses = [];
    private List<StorageLocation> _locations = [];
    private Guid? _warehouseId;
    private Guid? _locationId;
    private string _receivedDate = "";
    private string _receiptKey = SheetInputs.NewKey("goods-receipt");
    private List<ReceiveLine> _lines = [];
    private Dictionary<Guid, Item> _itemById = [];

    protected override async Task OnInitializedAsync()
    {
        _receivedDate = (Today == default ? DateOnly.FromDateTime(DateTime.UtcNow) : Today).ToString("yyyy-MM-dd");
        _itemById = Items.ToDictionary(item => item.Id);
        var needsItems = Order.Lines.Any(line => !_itemById.ContainsKey(line.ItemId));

        if (needsItems)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (!items.Ok || items.Value is null)
            {
                _problem = items.Problem;
                _loading = false;
                return;
            }

            _itemById = items.Value.ToDictionary(item => item.Id);
        }

        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={Order.LegalEntityId}");

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _problem = warehouses.Problem;
            _loading = false;
            return;
        }

        _warehouses = warehouses.Value
            .Where(warehouse => warehouse.Status == "active")
            .OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal)
            .ToList();
        _warehouseId = _warehouses.FirstOrDefault()?.Id;

        await LoadWarehouseAsync();
        BuildLines();
        _loading = false;
    }

    private async Task LoadWarehouseAsync()
    {
        _locations = [];

        if (_warehouseId is not { } warehouseId)
        {
            return;
        }

        var locations = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!locations.Ok || locations.Value is null)
        {
            _problem = locations.Problem;
            return;
        }

        _locations = locations.Value
            .Where(location => location.Status == "active")
            .OrderBy(location => location.Code, StringComparer.Ordinal)
            .ToList();

        _locationId = _locations.FirstOrDefault(location => location.IsDefault)?.Id ?? _locations.FirstOrDefault()?.Id;
    }

    private void BuildLines()
    {
        _lines = Order.Lines
            .Where(line => line.RemainingQuantity.Amount > 0)
            .Select(line =>
            {
                var item = _itemById.GetValueOrDefault(line.ItemId);
                var lotTracked = string.Equals(item?.TrackingPolicy, "lot", StringComparison.Ordinal);
                var serialTracked = string.Equals(item?.TrackingPolicy, "serial", StringComparison.Ordinal);

                return new ReceiveLine(
                    line.Id,
                    line.LineNumber,
                    item?.Name ?? item?.Code ?? UiText.T("Item"),
                    line.Uom,
                    line.RemainingQuantity.Amount,
                    lotTracked,
                    serialTracked)
                {
                    Quantity = SheetInputs.Quantity(line.RemainingQuantity.Amount),
                    LotCode = lotTracked ? $"{Order.DocumentNumber}-{line.LineNumber}" : ""
                };
            })
            .ToList();
    }

    private async Task WarehouseChangedAsync()
    {
        _problem = null;

        if (_busy)
        {
            return;
        }

        _receiptKey = SheetInputs.NewKey("goods-receipt");
        await LoadWarehouseAsync();
    }

    private async Task ReceiveAsync()
    {
        if (_busy)
        {
            return;
        }

        _problem = null;

        if (_warehouseId is not { } warehouseId || _locationId is not { } locationId)
        {
            _problem = Problem("FLOW_RECEIVE_LOCATION_REQUIRED", UiText.T("Choose the warehouse and storage location that receive the goods."), "storageLocationId");
            return;
        }

        if (!SheetInputs.TryDate(_receivedDate, out var receivedDate))
        {
            _problem = Problem("FLOW_RECEIVE_DATE_INVALID", UiText.T("Enter the received date as yyyy-MM-dd."), "receivedAt");
            return;
        }

        var lines = new List<object>();

        foreach (var line in _lines)
        {
            if (!TryNonNegative(line.Quantity, out var quantity) || quantity > line.Remaining)
            {
                _problem = Problem(
                    "FLOW_RECEIVE_QUANTITY_INVALID",
                    UiText.T("{0}: enter a quantity between 0 and the remaining {1} {2}.", line.Item, SheetInputs.Quantity(line.Remaining), line.Uom),
                    "lines.quantity");
                return;
            }

            if (quantity == 0)
            {
                continue;
            }

            if (line.SerialTracked)
            {
                var serials = line.SerialCodes
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                if (quantity != Math.Truncate(quantity) || serials.Length != (int)quantity)
                {
                    _problem = Problem(
                        "FLOW_RECEIVE_SERIALS_INVALID",
                        UiText.T("{0}: enter one serial code per unit, separated by commas.", line.Item),
                        "lines.serialCode");
                    return;
                }

                if (serials.Distinct(StringComparer.OrdinalIgnoreCase).Count() != serials.Length)
                {
                    _problem = Problem("FLOW_RECEIVE_SERIALS_INVALID", UiText.T("{0}: serial codes must be unique.", line.Item), "lines.serialCode");
                    return;
                }

                foreach (var serial in serials)
                {
                    lines.Add(new
                    {
                        purchaseOrderLineId = line.PurchaseOrderLineId,
                        quantity = new { value = "1", uom = line.Uom },
                        lotCode = line.LotTracked ? line.LotCode.Trim() : null,
                        serialCode = serial
                    });
                }

                continue;
            }

            if (line.LotTracked && string.IsNullOrWhiteSpace(line.LotCode))
            {
                _problem = Problem("FLOW_RECEIVE_LOT_REQUIRED", UiText.T("{0} is lot-tracked; enter a lot code.", line.Item), "lines.lotCode");
                return;
            }

            lines.Add(new
            {
                purchaseOrderLineId = line.PurchaseOrderLineId,
                quantity = new { value = SheetInputs.Quantity(quantity), uom = line.Uom },
                lotCode = line.LotTracked ? line.LotCode.Trim() : null,
                serialCode = (string?)null
            });
        }

        if (lines.Count == 0)
        {
            _problem = Problem("FLOW_RECEIVE_LINES_REQUIRED", UiText.T("There is nothing left to receive."), "lines");
            return;
        }

        _busy = true;
        var receipt = await Api.PostAsync<GoodsReceipt>(
            "goods-receipts",
            new
            {
                legalEntityId = Order.LegalEntityId,
                purchaseOrderId = Order.Id,
                warehouseId,
                storageLocationId = locationId,
                receivedAt = new DateTimeOffset(receivedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc)),
                lines
            },
            idempotencyKey: _receiptKey);
        _busy = false;

        if (!receipt.Ok || receipt.Value is null)
        {
            _problem = receipt.Problem;
            return;
        }

        await OnCompleted.InvokeAsync(UiText.T("Goods receipt {0} posted for {1}.", receipt.Value.Number, Order.DocumentNumber));
    }

    private async Task CancelAsync()
    {
        if (_busy)
        {
            return;
        }

        await OnCancel.InvokeAsync();
    }

    private static bool TryNonNegative(string? raw, out decimal value) =>
        decimal.TryParse(raw?.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0;

    private static ApiProblem Problem(string code, string detail, string field) =>
        new(code, detail, 422, new Dictionary<string, string> { [field] = detail });

    private sealed class ReceiveLine(
        Guid purchaseOrderLineId,
        int lineNumber,
        string item,
        string uom,
        decimal remaining,
        bool lotTracked,
        bool serialTracked)
    {
        public Guid PurchaseOrderLineId { get; } = purchaseOrderLineId;

        public int LineNumber { get; } = lineNumber;

        public string Item { get; } = item;

        public string Uom { get; } = uom;

        public decimal Remaining { get; } = remaining;

        public bool LotTracked { get; } = lotTracked;

        public bool SerialTracked { get; } = serialTracked;

        public string Quantity { get; set; } = "";

        public string LotCode { get; set; } = "";

        public string SerialCodes { get; set; } = "";
    }
}
