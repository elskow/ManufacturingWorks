using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Returns;

public partial class ReturnCreate
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<SalesReturn> Returns { get; set; } = [];

    [Parameter] public EventCallback<SalesReturn> OnCreated { get; set; }

    private Guid? _returnDeliveryId;
    private string _returnReason = "";
    private List<ReturnLineDraft> _returnLines = [];
    private bool _busy;
    private ApiProblem? _problem;

    private IEnumerable<DeliveryRequest> ReturnableDeliveries =>
        Deliveries
            .Where(delivery => SalesPanelHelpers.IsReturnable(Returns, delivery))
            .OrderBy(delivery => delivery.DeliveryRequestNumber);

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(Orders, orderId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private async Task ReturnDeliveryChangedAsync()
    {
        _problem = null;
        _returnLines = [];
        await Task.CompletedTask;

        var delivery = Deliveries.FirstOrDefault(x => x.Id == _returnDeliveryId);

        if (delivery is null)
        {
            return;
        }

        _returnLines = delivery.Lines
            .Select(x => new
            {
                Line = x,
                Delivered = x.DeliveredQuantity.Amount,
                Returned = SalesPanelHelpers.ReturnedQuantity(Returns, x.Id),
                Returnable = SalesPanelHelpers.ReturnableQuantity(Returns, x),
            })
            .Where(x => x.Returnable > 0)
            .Select(x => new ReturnLineDraft
            {
                DeliveryRequestLineId = x.Line.Id,
                SalesOrderLineId = x.Line.SalesOrderLineId,
                ItemId = x.Line.ItemId,
                StorageLocationId = x.Line.StorageLocationId,
                Uom = x.Line.RequestedQuantity.Uom,
                Delivered = x.Delivered.ToString("0.######", CultureInfo.InvariantCulture),
                Returned = x.Returned.ToString("0.######", CultureInfo.InvariantCulture),
                Returnable = x.Returnable.ToString("0.######", CultureInfo.InvariantCulture),
                Quantity = "",
            })
            .ToList();
    }

    private async Task CreateReturnAsync()
    {
        _problem = null;

        var delivery = Deliveries.FirstOrDefault(x => x.Id == _returnDeliveryId);

        if (delivery is null)
        {
            _problem = SalesPanelHelpers.Missing("deliveryRequestId", "Choose a confirmed delivery.");
            return;
        }

        if (string.IsNullOrWhiteSpace(_returnReason))
        {
            _problem = SalesPanelHelpers.Missing("reason", "Enter a return reason.");
            return;
        }

        if (_returnLines.Count == 0)
        {
            _problem = SalesPanelHelpers.Missing("lines", "The delivery has no delivered quantity to return.");
            return;
        }

        var lines = new List<object>();

        foreach (var draft in _returnLines)
        {
            if (!SalesPanelHelpers.TryPositive(draft.Quantity, out var quantity))
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", "Enter a quantity greater than zero on every return line.");
                return;
            }

            if (!SalesPanelHelpers.TryNonNegative(draft.Returnable, out var returnable) || quantity > returnable)
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", "A return quantity cannot exceed the returnable quantity.");
                return;
            }

            lines.Add(new
            {
                salesOrderLineId = draft.SalesOrderLineId,
                itemId = draft.ItemId,
                quantity = new { value = draft.Quantity, uom = draft.Uom },
                deliveryRequestLineId = draft.DeliveryRequestLineId,
                storageLocationId = draft.StorageLocationId,
            });
        }

        _busy = true;
        var result = await Api.PostAsync<SalesReturn>("sales-returns", new
        {
            salesOrderId = delivery.SalesOrderId,
            deliveryRequestId = delivery.Id,
            reason = _returnReason,
            lines,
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
    }
}
