using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Returns;

public partial class PurchaseReturnCreate
{
    [Parameter, EditorRequired] public IReadOnlyList<PurchaseOrder> Orders { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public Guid? OrderPreselect { get; set; }

    [Parameter] public IReadOnlyDictionary<Guid, decimal> ReturnedQuantities { get; set; } = new Dictionary<Guid, decimal>();

    [Parameter] public EventCallback<PurchaseReturn> OnCreated { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _returnOrderId;
    private Guid? _returnLineId;
    private Guid? _returnWarehouseId;
    private Guid? _returnLocationId;
    private List<StorageLocation> _returnLocations = [];
    private string _returnQuantity = "";
    private string _returnReason = "";
    private Guid? _returnLotId;
    private List<LotView> _returnLots = [];
    private HashSet<Guid> _returnSerialIds = [];
    private List<SerialView> _returnSerials = [];
    private string? _returnKey;

    private Item? SelectedItem =>
        ReturnLines.FirstOrDefault(x => x.Id == _returnLineId) is { } line
            ? Items.FirstOrDefault(x => x.Id == line.ItemId)
            : null;

    private string TrackingPolicy => SelectedItem?.TrackingPolicy ?? "none";

    private decimal Returned(Guid purchaseOrderLineId) =>
        ReturnedQuantities.TryGetValue(purchaseOrderLineId, out var quantity) ? quantity : 0m;

    private decimal Returnable(PurchaseOrderLine line) =>
        Math.Max(0m, line.ReceivedQuantity.Amount - Returned(line.Id));

    private List<PurchaseOrderLine> ReturnLines =>
        Orders.FirstOrDefault(x => x.Id == _returnOrderId)?.Lines
            .Where(x => Returnable(x) > 0)
            .OrderBy(x => x.LineNumber)
            .ToList() ?? [];

    protected override async Task OnInitializedAsync()
    {
        _returnWarehouseId = Warehouses.FirstOrDefault()?.Id;

        if (OrderPreselect is { } orderId && Orders.Any(x => x.Id == orderId))
        {
            _returnOrderId = orderId;
            await ReturnOrderChangedAsync();
            return;
        }

        await ReturnWarehouseChangedAsync();
    }

    private async Task ReturnOrderChangedAsync()
    {
        _returnLineId = null;
        _returnQuantity = "";

        var order = Orders.FirstOrDefault(x => x.Id == _returnOrderId);

        if (order is not null)
        {
            var line = ReturnLines.FirstOrDefault();
            _returnLineId = line?.Id;
            await ReturnLineChangedAsync();
        }

        await ReturnWarehouseChangedAsync();
    }

    private async Task ReturnLineChangedAsync()
    {
        var line = ReturnLines.FirstOrDefault(x => x.Id == _returnLineId);
        _returnQuantity = line is null ? "" : Returnable(line).ToString("0.000000", CultureInfo.InvariantCulture);
        _returnLotId = null;
        _returnLots = [];
        _returnSerialIds.Clear();
        _returnSerials = [];

        if (line is null)
        {
            return;
        }

        _returnLots = await Api.GetLotsAsync(line.ItemId);
        _returnSerials = await Api.GetSerialsAsync(line.ItemId);
    }

    private async Task ReturnWarehouseChangedAsync()
    {
        _returnLocationId = null;
        _returnLocations = [];

        if (_returnWarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _returnLocations = result.Value.Where(x => x.Status == "active").ToList();
        _returnLocationId = _returnLocations.FirstOrDefault(x => x.IsDefault)?.Id ?? _returnLocations.FirstOrDefault()?.Id;
    }

    private async Task CreateReturnAsync()
    {
        _actionProblem = null;

        if (_returnOrderId is not { } orderId
            || _returnLineId is not { } lineId
            || _returnWarehouseId is not { } warehouseId
            || _returnLocationId is not { } locationId)
        {
            _actionProblem = Missing("return", UiText.T("Choose a purchase order, line, warehouse, and storage location."));
            return;
        }

        var line = ReturnLines.FirstOrDefault(x => x.Id == lineId);

        if (line is null)
        {
            _actionProblem = Missing("purchaseOrderLineId", UiText.T("The line is no longer returnable."));
            return;
        }

        if (!TryQuantity(_returnQuantity, out var quantity)
            || !decimal.TryParse(quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsedQuantity)
            || parsedQuantity > Returnable(line))
        {
            _actionProblem = Missing("quantity", UiText.T("The return quantity exceeds the received quantity minus the quantity already returned."));
            return;
        }

        var tracking = Items.FirstOrDefault(x => x.Id == line.ItemId)?.TrackingPolicy ?? "none";

        if (tracking == "lot" && _returnLotId is null)
        {
            _actionProblem = Missing("lotId", UiText.T("Choose the lot for this lot-tracked item."));
            return;
        }

        if (tracking == "serial")
        {
            if (_returnSerialIds.Count == 0)
            {
                _actionProblem = Missing("serialIds", UiText.T("Choose at least one serial number for this serial-tracked item."));
                return;
            }

            if (parsedQuantity != _returnSerialIds.Count)
            {
                _actionProblem = Missing("quantity", UiText.T("Choose one serial number per returned unit."));
                return;
            }
        }

        _busy = true;
        _returnKey ??= NewKey("purchase_return");

        var result = await Api.PostAsync<PurchaseReturn>(
            "purchase-returns",
            new
            {
                purchaseOrderId = orderId,
                purchaseOrderLineId = lineId,
                quantity = new { value = quantity, uom = line.Uom },
                reasonCode = _returnReason.Trim(),
                warehouseId,
                storageLocationId = locationId,
                lotId = tracking == "lot" ? _returnLotId : null,
                serialIds = tracking == "serial" ? _returnSerialIds.ToArray() : null,
            },
            idempotencyKey: _returnKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _returnKey = null;
        _returnReason = "";
        _returnLotId = null;
        _returnLots = [];
        _returnSerialIds.Clear();
        _returnSerials = [];
        await OnCreated.InvokeAsync(result.Value);
        _returnOrderId = null;
        _returnLineId = null;
    }

    private void ToggleReturnSerial(Guid serialId, object? value)
    {
        if (value is true)
        {
            _returnSerialIds.Add(serialId);
        }
        else
        {
            _returnSerialIds.Remove(serialId);
        }
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
