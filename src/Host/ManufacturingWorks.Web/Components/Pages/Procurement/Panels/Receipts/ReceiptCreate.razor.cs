using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Procurement.Panels.Receipts;

public partial class ReceiptCreate
{
    [Parameter] public Guid EntityId { get; set; }

    [Parameter, EditorRequired] public IReadOnlyList<PurchaseOrder> Orders { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public Guid? OrderPreselect { get; set; }

    [Parameter] public EventCallback<GoodsReceipt> OnCreated { get; set; }

    [Parameter] public EventCallback OnRefresh { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _receiptOrderId;
    private Guid? _receiptLineId;
    private Guid? _receiptWarehouseId;
    private Guid? _receiptLocationId;
    private List<StorageLocation> _receiptLocations = [];
    private string _receiptQuantity = "";
    private string _receiptRejectedQuantity = "0.000000";
    private string _receiptUnitCost = "";
    private string _receiptCurrency = "";
    private string _receiptLotChoice = "";
    private string _receiptNewLotCode = "";
    private List<LotView> _receiptLots = [];
    private string _receiptLotExpiresAt = "";
    private string _receiptSerialChoice = "";
    private string _receiptNewSerialCode = "";
    private List<SerialView> _receiptSerials = [];
    private string? _receiptKey;
    private Guid? _appliedReceiptPreselect;
    private bool _openPanel;

    private List<PurchaseOrderLine> ReceiptLines =>
        Orders.FirstOrDefault(x => x.Id == _receiptOrderId)?.Lines
            .Where(x => x.RemainingQuantity.Amount > 0)
            .OrderBy(x => x.LineNumber)
            .ToList() ?? [];

    protected override async Task OnInitializedAsync()
    {
        _receiptWarehouseId = Warehouses.FirstOrDefault()?.Id;
        await ReceiptWarehouseChangedAsync();
    }

    protected override async Task OnParametersSetAsync()
    {
        if (OrderPreselect is not { } orderId || _appliedReceiptPreselect == orderId)
        {
            return;
        }

        _appliedReceiptPreselect = orderId;
        _receiptOrderId = orderId;
        await ReceiptOrderChangedAsync();
        _openPanel = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_openPanel)
        {
            return;
        }

        _openPanel = false;
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.openCreatePanel", "create-goods-receipt").AsTask());
    }

    private async Task ReceiptOrderChangedAsync()
    {
        _receiptLineId = null;
        _receiptQuantity = "";
        _receiptRejectedQuantity = "0.000000";
        _receiptLotChoice = "";
        _receiptNewLotCode = "";
        _receiptLots = [];
        _receiptLotExpiresAt = "";
        _receiptSerialChoice = "";
        _receiptNewSerialCode = "";
        _receiptSerials = [];

        var order = Orders.FirstOrDefault(x => x.Id == _receiptOrderId);

        if (order is not null)
        {
            _receiptCurrency = order.Currency;
            var line = order.Lines.FirstOrDefault(x => x.RemainingQuantity.Amount > 0);
            _receiptLineId = line?.Id;
            ApplyReceiptLine(line);
            await LoadReceiptTrackingAsync(line);
        }

        await ReceiptWarehouseChangedAsync();
    }

    private async Task ReceiptLineChangedAsync()
    {
        var line = ReceiptLines.FirstOrDefault(x => x.Id == _receiptLineId);
        ApplyReceiptLine(line);
        await LoadReceiptTrackingAsync(line);
    }

    private async Task LoadReceiptTrackingAsync(PurchaseOrderLine? line)
    {
        _receiptLotChoice = "";
        _receiptNewLotCode = "";
        _receiptSerialChoice = "";
        _receiptNewSerialCode = "";

        if (line is null)
        {
            _receiptLots = [];
            _receiptSerials = [];
            return;
        }

        _receiptLots = await Api.GetLotsAsync(line.ItemId);
        _receiptSerials = await Api.GetSerialsAsync(line.ItemId);
    }

    private void ApplyReceiptLine(PurchaseOrderLine? line)
    {
        if (line is null)
        {
            _receiptQuantity = "";
            _receiptRejectedQuantity = "0.000000";
            _receiptUnitCost = "";
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == line.ItemId);
        _receiptQuantity = item?.TrackingPolicy == "serial"
            ? "1.000000"
            : line.RemainingQuantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture);
        _receiptUnitCost = line.UnitPrice.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture);
        _receiptCurrency = line.UnitPrice.Currency;
    }

    private async Task ReceiptWarehouseChangedAsync()
    {
        _receiptLocationId = null;
        _receiptLocations = [];

        if (_receiptWarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _receiptLocations = result.Value.Where(x => x.Status == "active").ToList();
        _receiptLocationId = _receiptLocations.FirstOrDefault(x => x.IsDefault)?.Id ?? _receiptLocations.FirstOrDefault()?.Id;
    }

    private async Task PostReceiptAsync()
    {
        _actionProblem = null;

        if (_receiptOrderId is not { } orderId
            || _receiptLineId is not { } lineId
            || _receiptWarehouseId is not { } warehouseId)
        {
            _actionProblem = Missing("receipt", "Choose a purchase order, line, and warehouse.");
            return;
        }

        Guid? locationId = _receiptLocationId;

        var line = ReceiptLines.FirstOrDefault(x => x.Id == lineId);

        if (line is null)
        {
            _actionProblem = Missing("lines.purchaseOrderLineId", "The line is no longer receivable.");
            return;
        }

        if (!TryQuantity(_receiptQuantity, out var quantity))
        {
            _actionProblem = Missing("quantity", "Enter a quantity greater than zero.");
            return;
        }

        if (!TryNonNegativeQuantity(_receiptRejectedQuantity, out var rejectedQuantity))
        {
            _actionProblem = Missing("rejectedQuantity", "Enter a rejected quantity of zero or more.");
            return;
        }

        if (decimal.Parse(rejectedQuantity, CultureInfo.InvariantCulture) > decimal.Parse(quantity, CultureInfo.InvariantCulture))
        {
            _actionProblem = Missing("rejectedQuantity", "The rejected quantity must not exceed the received quantity.");
            return;
        }

        if (!TryMoney(_receiptUnitCost, out var unitCost))
        {
            _actionProblem = Missing("unitCost", "Enter a unit cost of zero or more.");
            return;
        }

        if ((!string.IsNullOrWhiteSpace(_receiptSerialChoice) || !string.IsNullOrWhiteSpace(_receiptNewSerialCode))
            && (!decimal.TryParse(quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var serialQuantity) || serialQuantity != 1m))
        {
            _actionProblem = Missing("quantity", "A receipt that names a serial carries a quantity of exactly one.");
            return;
        }

        var lotId = Guid.TryParse(_receiptLotChoice, out var selectedLotId) ? selectedLotId : (Guid?)null;
        var newLotCode = _receiptLotChoice == "new" && !string.IsNullOrWhiteSpace(_receiptNewLotCode)
            ? _receiptNewLotCode.Trim()
            : null;

        if (_receiptLotChoice == "new" && newLotCode is null)
        {
            _actionProblem = Missing("lotCode", "Enter the new lot code.");
            return;
        }

        var serialIds = Guid.TryParse(_receiptSerialChoice, out var selectedSerialId)
            ? new[] { selectedSerialId }
            : null;
        var newSerialCode = _receiptSerialChoice == "new" && !string.IsNullOrWhiteSpace(_receiptNewSerialCode)
            ? _receiptNewSerialCode.Trim()
            : null;

        if (_receiptSerialChoice == "new" && newSerialCode is null)
        {
            _actionProblem = Missing("serialCode", "Enter the new serial code.");
            return;
        }

        DateTimeOffset? lotExpiresAt = null;

        if (_receiptLotChoice == "new" && !string.IsNullOrWhiteSpace(_receiptLotExpiresAt))
        {
            if (!DateOnly.TryParseExact(_receiptLotExpiresAt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
            {
                _actionProblem = Missing("lotExpiresAt", "Enter a valid expiry date.");
                return;
            }

            lotExpiresAt = new DateTimeOffset(expiry.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
        }

        _busy = true;
        _receiptKey ??= NewKey("goods_receipt");

        var result = await Api.PostAsync<GoodsReceipt>(
            "goods-receipts",
            new
            {
                legalEntityId = EntityId,
                purchaseOrderId = orderId,
                warehouseId,
                storageLocationId = locationId,
                receivedAt = DateTimeOffset.UtcNow,
                lines = new object[]
                {
                    new
                    {
                        purchaseOrderLineId = lineId,
                        quantity = new { value = quantity, uom = line.Uom },
                        rejectedQuantity = new { value = rejectedQuantity, uom = line.Uom },
                        unitCost = new { amount = unitCost, currency = _receiptCurrency.Trim().ToUpperInvariant() },
                        lotId,
                        lotCode = newLotCode,
                        lotExpiresAt,
                        serialIds,
                        serialCode = newSerialCode,
                    },
                },
            },
            idempotencyKey: _receiptKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            await OnRefresh.InvokeAsync();
            return;
        }

        _receiptKey = null;
        _receiptLotChoice = "";
        _receiptNewLotCode = "";
        _receiptLotExpiresAt = "";
        _receiptSerialChoice = "";
        _receiptNewSerialCode = "";
        await OnCreated.InvokeAsync(result.Value);
        _receiptOrderId = null;
        await ReceiptOrderChangedAsync();
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];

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

    private static bool TryNonNegativeQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryMoney(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return false;
        }

        formatted = value.ToString("0.0000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });
}
