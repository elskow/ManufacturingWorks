using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Returns;

public partial class ReturnCreate
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<SalesReturn> Returns { get; set; } = [];

    [Parameter] public EventCallback<SalesReturn> OnCreated { get; set; }

    private readonly Dictionary<Guid, List<LotView>> _lotCache = [];
    private readonly Dictionary<Guid, List<SerialView>> _serialCache = [];
    private Guid? _returnDeliveryId;
    private string _returnReason = "";
    private List<ReturnLineDraft> _returnLines = [];
    private bool _busy;
    private ApiProblem? _problem;

    private IEnumerable<DeliveryRequest> ReturnableDeliveries =>
        Deliveries
            .Where(delivery => SalesPanelHelpers.IsReturnable(Returns, delivery))
            .OrderBy(delivery => delivery.DeliveryRequestNumber, StringComparer.Ordinal);

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(Orders, orderId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private async Task<List<LotView>> LotsForAsync(Guid itemId)
    {
        if (_lotCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var lots = await Api.GetLotsAsync(itemId);
        _lotCache[itemId] = lots;
        return lots;
    }

    private async Task<List<SerialView>> SerialsForAsync(Guid itemId)
    {
        if (_serialCache.TryGetValue(itemId, out var cached))
        {
            return cached;
        }

        var serials = await Api.GetSerialsAsync(itemId);
        _serialCache[itemId] = serials;
        return serials;
    }

    private async Task ReturnDeliveryChangedAsync()
    {
        _problem = null;
        _returnLines = [];

        var delivery = Deliveries.FirstOrDefault(x => x.Id == _returnDeliveryId);

        if (delivery is null)
        {
            return;
        }

        var drafts = new List<ReturnLineDraft>();

        foreach (var line in delivery.Lines)
        {
            var returned = SalesPanelHelpers.ReturnedQuantity(Returns, line.Id);
            var returnable = SalesPanelHelpers.ReturnableQuantity(Returns, line);

            if (returnable <= 0)
            {
                continue;
            }

            var item = Items.FirstOrDefault(x => x.Id == line.ItemId);
            var lotTracked = SalesPanelHelpers.IsLotTracked(item);
            var serialTracked = SalesPanelHelpers.IsSerialTracked(item);
            var draft = new ReturnLineDraft
            {
                DeliveryRequestLineId = line.Id,
                SalesOrderLineId = line.SalesOrderLineId,
                ItemId = line.ItemId,
                StorageLocationId = line.StorageLocationId,
                Uom = line.RequestedQuantity.Uom,
                Delivered = line.DeliveredQuantity.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                Returned = returned.ToString("0.######", CultureInfo.InvariantCulture),
                Returnable = returnable.ToString("0.######", CultureInfo.InvariantCulture),
                Quantity = "",
                LotTracked = lotTracked,
                SerialTracked = serialTracked,
                LotId = line.LotId,
                SerialId = line.SerialId
            };

            if (lotTracked && line.LotId is { } lotId)
            {
                var lot = (await LotsForAsync(line.ItemId)).FirstOrDefault(x => x.Id == lotId);
                draft.LotCode = lot?.Code ?? SalesPanelHelpers.ShortId(lotId);
            }

            if (serialTracked)
            {
                var serials = await SerialsForAsync(line.ItemId);

                if (line.SerialId is { } deliveredSerial)
                {
                    var serial = serials.FirstOrDefault(x => x.Id == deliveredSerial);
                    var code = serial?.Code ?? SalesPanelHelpers.ShortId(deliveredSerial);
                    draft.SerialOptions = [new StockOption(deliveredSerial, code, null, 1m, false)];
                    draft.SerialId = deliveredSerial;
                }
                else
                {
                    draft.SerialOptions = serials
                        .OrderBy(x => x.Code, StringComparer.Ordinal)
                        .Select(serial => new StockOption(serial.Id, serial.Code, null, 1m, false))
                        .ToList();
                }
            }

            drafts.Add(draft);
        }

        _returnLines = drafts;
    }

    private async Task CreateReturnAsync()
    {
        _problem = null;

        var delivery = Deliveries.FirstOrDefault(x => x.Id == _returnDeliveryId);

        if (delivery is null)
        {
            _problem = SalesPanelHelpers.Missing("deliveryRequestId", UiText.T("Choose a confirmed delivery."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_returnReason))
        {
            _problem = SalesPanelHelpers.Missing("reason", UiText.T("Enter a return reason."));
            return;
        }

        if (_returnLines.Count == 0)
        {
            _problem = SalesPanelHelpers.Missing("lines", UiText.T("The delivery has no delivered quantity to return."));
            return;
        }

        var lines = new List<object>();

        foreach (var draft in _returnLines)
        {
            var quantityText = draft.Quantity.Trim();

            if (quantityText.Length == 0)
            {
                continue;
            }

            if (!decimal.TryParse(quantityText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity < 0m)
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", UiText.T("Enter a positive quantity or leave a line blank to omit it."));
                return;
            }

            if (quantity == 0m)
            {
                continue;
            }

            if (!SalesPanelHelpers.TryNonNegative(draft.Returnable, out var returnable) || quantity > returnable)
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", UiText.T("A return quantity cannot exceed the returnable quantity."));
                return;
            }

            if (draft.LotTracked && draft.LotId is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.lotId", UiText.T("The delivered lot is missing for a lot-tracked return line."));
                return;
            }

            if (draft.SerialTracked && draft.SerialId is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.serialId", UiText.T("Choose a serial number for every included serial-tracked return line."));
                return;
            }

            var payload = new Dictionary<string, object?>
            {
                ["salesOrderLineId"] = draft.SalesOrderLineId,
                ["itemId"] = draft.ItemId,
                ["quantity"] = new { value = quantityText, uom = draft.Uom },
                ["deliveryRequestLineId"] = draft.DeliveryRequestLineId,
                ["storageLocationId"] = draft.StorageLocationId
            };

            if (draft.LotId is { } lotId)
            {
                payload["lotId"] = lotId;
            }

            if (draft.SerialId is { } serialId)
            {
                payload["serialId"] = serialId;
            }

            lines.Add(payload);
        }

        if (lines.Count == 0)
        {
            _problem = SalesPanelHelpers.Missing("lines", UiText.T("Enter a positive quantity on at least one return line."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<SalesReturn>("sales-returns", new
        {
            salesOrderId = delivery.SalesOrderId,
            deliveryRequestId = delivery.Id,
            reason = _returnReason,
            lines
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _returnDeliveryId = null;
        _returnReason = "";
        _returnLines = [];
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class ReturnLineDraft
    {
        public Guid DeliveryRequestLineId { get; set; }
        public Guid SalesOrderLineId { get; set; }
        public Guid ItemId { get; set; }
        public Guid StorageLocationId { get; set; }
        public string Uom { get; set; } = "";
        public string Delivered { get; set; } = "";
        public string Returned { get; set; } = "";
        public string Returnable { get; set; } = "";
        public string Quantity { get; set; } = "";
        public bool LotTracked { get; set; }
        public bool SerialTracked { get; set; }
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public string? LotCode { get; set; }
        public List<StockOption> SerialOptions { get; set; } = [];
    }
}
