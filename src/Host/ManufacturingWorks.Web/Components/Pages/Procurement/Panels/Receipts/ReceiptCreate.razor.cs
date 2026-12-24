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

    private sealed class ReceiptLineDraft
    {
        public Guid? LineId;
        public string Quantity = "";
        public string RejectedQuantity = "0.000000";
        public string UnitCost = "";
        public string LandedCost = "0";
        public string Ownership = "owned";
        public string LotChoice = "";
        public string NewLotCode = "";
        public string LotExpiresAt = "";
        public string SerialChoice = "";
        public string NewSerialCode = "";
        public List<LotView> Lots = [];
        public List<SerialView> Serials = [];
        public ItemCompanySettings? Settings;
    }

    private ApiProblem? _actionProblem;
    private bool _busy;
    private Guid? _receiptOrderId;
    private Guid? _receiptWarehouseId;
    private Guid? _receiptLocationId;
    private List<StorageLocation> _receiptLocations = [];
    private string _receiptCurrency = "";
    private List<ReceiptLineDraft> _drafts = [new()];
    private string? _receiptKey;
    private Guid? _appliedReceiptPreselect;
    private bool _openPanel;
    private bool _warehouseTouched;

    private PurchaseOrder? SelectedOrder =>
        Orders.FirstOrDefault(x => x.Id == _receiptOrderId);

    private List<PurchaseOrderLine> ReceiptLines =>
        SelectedOrder?.Lines
            .Where(x => x.RemainingQuantity.Amount > 0)
            .OrderBy(x => x.LineNumber)
            .ToList() ?? [];

    private bool HasUnchosenLine =>
        ReceiptLines.Any(line => _drafts.All(draft => draft.LineId != line.Id));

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
        _drafts = [new()];
        _receiptCurrency = SelectedOrder?.Currency ?? "";

        var first = ReceiptLines.FirstOrDefault();

        if (first is not null)
        {
            await SelectDraftLineAsync(_drafts[0], first);
        }

        await ReceiptWarehouseChangedAsync();
    }

    private async Task DraftLineChangedAsync(ReceiptLineDraft draft)
    {
        var line = ReceiptLines.FirstOrDefault(x => x.Id == draft.LineId);

        if (line is null)
        {
            draft.Quantity = "";
            draft.RejectedQuantity = "0.000000";
            draft.UnitCost = "";
            draft.LandedCost = "0";
            draft.Ownership = "owned";
            draft.LotChoice = "";
            draft.NewLotCode = "";
            draft.SerialChoice = "";
            draft.NewSerialCode = "";
            draft.Lots = [];
            draft.Serials = [];
            draft.Settings = null;
            return;
        }

        await SelectDraftLineAsync(draft, line);
    }

    private async Task SelectDraftLineAsync(ReceiptLineDraft draft, PurchaseOrderLine line)
    {
        draft.LineId = line.Id;
        draft.LotChoice = "";
        draft.NewLotCode = "";
        draft.LotExpiresAt = "";
        draft.SerialChoice = "";
        draft.NewSerialCode = "";
        draft.RejectedQuantity = "0.000000";

        var item = Items.FirstOrDefault(x => x.Id == line.ItemId);
        draft.Quantity = item?.TrackingPolicy == "serial"
            ? "1.000000"
            : line.RemainingQuantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture);
        draft.UnitCost = line.UnitPrice.AmountValue.ToString("0.0000", CultureInfo.InvariantCulture);

        draft.Lots = await Api.GetLotsAsync(line.ItemId);
        draft.Serials = await Api.GetSerialsAsync(line.ItemId);
        draft.Settings = await LoadSettingsAsync(line.ItemId);
        await ApplySettingsDefaultsAsync(draft.Settings);
    }

    private async Task<ItemCompanySettings?> LoadSettingsAsync(Guid itemId)
    {
        var result = await Api.GetAsync<ItemCompanySettings>(
            $"items/{itemId}/company-settings/{EntityId}");

        return result.Ok ? result.Value : null;
    }

    private async Task ApplySettingsDefaultsAsync(ItemCompanySettings? settings)
    {
        if (settings is null || _warehouseTouched)
        {
            return;
        }

        if (settings.DefaultWarehouseId is { } defaultWarehouse
            && defaultWarehouse != Guid.Empty
            && Warehouses.Any(x => x.Id == defaultWarehouse)
            && _receiptWarehouseId != defaultWarehouse)
        {
            _receiptWarehouseId = defaultWarehouse;
            await ReceiptWarehouseChangedAsync();
        }

        if (settings.DefaultStorageLocationId is { } defaultLocation
            && _receiptLocations.Any(x => x.Id == defaultLocation))
        {
            _receiptLocationId = defaultLocation;
        }
    }

    private async Task ApplyScanAsync(ItemScanMatch match)
    {
        _actionProblem = null;

        var line = ReceiptLines.FirstOrDefault(candidate =>
            candidate.ItemId == match.Item.Id
            && _drafts.All(draft => draft.LineId != candidate.Id));

        if (line is null)
        {
            _actionProblem = new ApiProblem(
                "WEB_SCAN_NO_OPEN_LINE",
                UiText.T("No open PO line needs {0} {1}.", match.Item.Code, match.Item.Name),
                409,
                new Dictionary<string, string> { ["itemId"] = match.Item.Code });
            return;
        }

        var draft = _drafts.FirstOrDefault(candidate => candidate.LineId is null);

        if (draft is null)
        {
            draft = new ReceiptLineDraft();
            _drafts.Add(draft);
        }

        await SelectDraftLineAsync(draft, line);
    }

    private async Task AddDraftLineAsync()
    {
        var next = ReceiptLines.FirstOrDefault(line => _drafts.All(draft => draft.LineId != line.Id));

        if (next is null)
        {
            return;
        }

        var draft = new ReceiptLineDraft();
        _drafts.Add(draft);
        await SelectDraftLineAsync(draft, next);
    }

    private void RemoveDraftLine(ReceiptLineDraft draft)
    {
        if (_drafts.Count > 1)
        {
            _drafts.Remove(draft);
        }
    }

    private bool LineChosenElsewhere(Guid lineId, ReceiptLineDraft except) =>
        _drafts.Any(draft => !ReferenceEquals(draft, except) && draft.LineId == lineId);

    private static string ReceiptStatusHint(ReceiptLineDraft draft) =>
        draft.Settings?.ReceiptStockStatus switch
        {
            "quality_hold" => UiText.T("Receives into quality hold; the inspection gate decides release."),
            "blocked" => UiText.T("Receives into blocked stock per item settings."),
            "scrap" => UiText.T("Receives into scrap per item settings."),
            _ => UiText.T("Receives into available stock unless an inspection plan holds it."),
        };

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

    private async Task SuggestLocationAsync()
    {
        _actionProblem = null;

        if (_receiptWarehouseId is not { } warehouseId)
        {
            _actionProblem = Missing("warehouseId", UiText.T("Choose a warehouse first."));
            return;
        }

        var firstLine = _drafts.FirstOrDefault(x => x.LineId is not null);
        var quantityText = firstLine is null ? "" : firstLine.Quantity.Trim();

        if (!decimal.TryParse(quantityText, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var quantity)
            || quantity < 0)
        {
            quantity = 1m;
        }

        var result = await Api.GetAsync<PutawaySuggestion>(
            $"warehouses/{warehouseId}/putaway-suggestion?quantity={quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var top = result.Value.Suggestions.FirstOrDefault();

        if (top is null)
        {
            _actionProblem = Missing("storageLocationId", UiText.T("No storage location has capacity for this receipt."));
            return;
        }

        _receiptLocationId = top.StorageLocationId;
    }

    private async Task PostReceiptAsync()
    {
        _actionProblem = null;

        if (_receiptOrderId is not { } orderId || _receiptWarehouseId is not { } warehouseId)
        {
            _actionProblem = Missing("receipt", UiText.T("Choose a purchase order and warehouse."));
            return;
        }

        var payloadLines = new List<object>();

        for (var index = 0; index < _drafts.Count; index++)
        {
            var draft = _drafts[index];
            var field = $"lines[{index}]";

            if (draft.LineId is not { } lineId)
            {
                _actionProblem = Missing($"{field}.purchaseOrderLineId", UiText.T("Choose a purchase order line for every receipt line."));
                return;
            }

            var line = ReceiptLines.FirstOrDefault(x => x.Id == lineId);

            if (line is null)
            {
                _actionProblem = Missing($"{field}.purchaseOrderLineId", UiText.T("The line is no longer receivable."));
                return;
            }

            if (!TryQuantity(draft.Quantity, out var quantity))
            {
                _actionProblem = Missing($"{field}.quantity", UiText.T("Enter a quantity greater than zero."));
                return;
            }

            if (!TryNonNegativeQuantity(draft.RejectedQuantity, out var rejectedQuantity))
            {
                _actionProblem = Missing($"{field}.rejectedQuantity", UiText.T("Enter a rejected quantity of zero or more."));
                return;
            }

            if (decimal.Parse(rejectedQuantity, CultureInfo.InvariantCulture) > decimal.Parse(quantity, CultureInfo.InvariantCulture))
            {
                _actionProblem = Missing($"{field}.rejectedQuantity", UiText.T("The rejected quantity must not exceed the received quantity."));
                return;
            }

            if (!TryMoney(draft.UnitCost, out var unitCost))
            {
                _actionProblem = Missing($"{field}.unitCost", UiText.T("Enter a unit cost of zero or more."));
                return;
            }

            var landedCost = 0m;

            if (!string.IsNullOrWhiteSpace(draft.LandedCost))
            {
                if (!TryMoney(draft.LandedCost, out var landedText))
                {
                    _actionProblem = Missing($"{field}.landedCostAmount", UiText.T("Enter a landed cost of zero or more."));
                    return;
                }

                landedCost = decimal.Parse(landedText, CultureInfo.InvariantCulture);
            }

            object? landedPayload = landedCost > 0
                ? new { amount = landedCost, currency = _receiptCurrency.Trim().ToUpperInvariant() }
                : null;

            if ((!string.IsNullOrWhiteSpace(draft.SerialChoice) || !string.IsNullOrWhiteSpace(draft.NewSerialCode))
                && (!decimal.TryParse(quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var serialQuantity) || serialQuantity != 1m))
            {
                _actionProblem = Missing($"{field}.quantity", UiText.T("A receipt that names a serial carries a quantity of exactly one."));
                return;
            }

            var lotId = Guid.TryParse(draft.LotChoice, out var selectedLotId) ? selectedLotId : (Guid?)null;
            var newLotCode = draft.LotChoice == "new" && !string.IsNullOrWhiteSpace(draft.NewLotCode)
                ? draft.NewLotCode.Trim()
                : null;

            if (draft.LotChoice == "new" && newLotCode is null)
            {
                _actionProblem = Missing($"{field}.lotCode", UiText.T("Enter the new lot code."));
                return;
            }

            var serialIds = Guid.TryParse(draft.SerialChoice, out var selectedSerialId)
                ? new[] { selectedSerialId }
                : null;
            var newSerialCode = draft.SerialChoice == "new" && !string.IsNullOrWhiteSpace(draft.NewSerialCode)
                ? draft.NewSerialCode.Trim()
                : null;

            if (draft.SerialChoice == "new" && newSerialCode is null)
            {
                _actionProblem = Missing($"{field}.serialCode", UiText.T("Enter the new serial code."));
                return;
            }

            DateTimeOffset? lotExpiresAt = null;

            if (draft.LotChoice == "new" && !string.IsNullOrWhiteSpace(draft.LotExpiresAt))
            {
                if (!DateOnly.TryParseExact(draft.LotExpiresAt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
                {
                    _actionProblem = Missing($"{field}.lotExpiresAt", UiText.T("Enter a valid expiry date."));
                    return;
                }

                lotExpiresAt = new DateTimeOffset(expiry.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
            }

            payloadLines.Add(new
            {
                purchaseOrderLineId = lineId,
                quantity = new { value = quantity, uom = line.Uom },
                rejectedQuantity = new { value = rejectedQuantity, uom = line.Uom },
                unitCost = new { amount = unitCost, currency = _receiptCurrency.Trim().ToUpperInvariant() },
                landedCostAmount = landedPayload,
                ownership = string.IsNullOrWhiteSpace(draft.Ownership) ? "owned" : draft.Ownership,
                lotId,
                lotCode = newLotCode,
                lotExpiresAt,
                serialIds,
                serialCode = newSerialCode,
            });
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
                storageLocationId = _receiptLocationId,
                receivedAt = DateTimeOffset.UtcNow,
                lines = payloadLines,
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
        _drafts = [new()];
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
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
