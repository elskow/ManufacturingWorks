using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Orders;

public partial class SalesOrdersPanel
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "USD";

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public Guid? PreselectOrderId { get; set; }

    [Parameter] public Guid? PreselectSourceQuotationId { get; set; }

    private List<SalesOrder> _orders = [];
    private List<Quotation> _quotations = [];
    private List<DeliveryRequest> _deliveries = [];
    private List<Shipment> _shipments = [];
    private List<CustomerInvoiceRequest> _invoiceRequests = [];
    private List<Item> _items = [];
    private List<BusinessPartner> _partners = [];
    private List<Warehouse> _warehouses = [];
    private readonly Dictionary<Guid, List<StorageLocation>> _locations = [];

    private string _orderFilter = "";
    private string? _orderStatusFilter;
    private string _orderSort = "date";
    private bool _orderSortDescending = true;
    private SalesOrder? _selectedOrder;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadedRefreshVersion;
    private Guid? _appliedOrderPreselect;
    private bool _loaded;

    private bool CanOrderManage => Session.HasPermission("sales.order.manage");

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(_partners, customerId);

    private void HandleRowKeyDown(KeyboardEventArgs e, Action select) => SalesPanelHelpers.HandleRowKeyDown(e, select);

    private IEnumerable<Warehouse> WarehousesForEntity =>
        _warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private List<(string Status, int Count)> OrderStatusGroups =>
        _orders.GroupBy(order => order.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<SalesOrder> FilteredOrders
    {
        get
        {
            var scoped = _orderStatusFilter is { } status
                ? _orders.Where(order => order.Status == status)
                : _orders;
            var query = _orderFilter.Trim();
            var orders = query.Length == 0
                ? scoped
                : scoped.Where(order => MatchesOrder(order, query));
            return SortOrders(orders);
        }
    }

    private int SelectedOrderIndex =>
        _selectedOrder is null ? -1 : FilteredOrders.FindIndex(order => order.Id == _selectedOrder.Id);

    private string OrderPosition =>
        SelectedOrderIndex is var index && index >= 0
            ? $"{index + 1} / {FilteredOrders.Count}"
            : "";

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        if (!_loaded || entityId != _loadedEntityId)
        {
            ResetState();
            _loaded = true;
            _loadedEntityId = entityId;
            _loadedRefreshVersion = RefreshVersion;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }

            ApplyPreselect();
            return;
        }

        if (RefreshVersion != _loadedRefreshVersion)
        {
            _loadedRefreshVersion = RefreshVersion;
            _pageProblem = null;
            _actionProblem = null;
            _success = null;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }

            ApplyPreselect();
            return;
        }

        ApplyPreselect();
    }

    private void ResetState()
    {
        _orders = [];
        _quotations = [];
        _deliveries = [];
        _shipments = [];
        _invoiceRequests = [];
        _items = [];
        _partners = [];
        _warehouses = [];
        _locations.Clear();
        _orderStatusFilter = null;
        _selectedOrder = null;
        _busy = false;
        _pageProblem = null;
        _actionProblem = null;
        _success = null;
        _appliedOrderPreselect = null;
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var orders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");
        var quotations = await Api.GetAllAsync<Quotation>($"quotations?legalEntityId={entityId}");
        var deliveries = await Api.GetAllAsync<DeliveryRequest>($"delivery-requests?legalEntityId={entityId}");
        var shipments = await Api.GetAllAsync<Shipment>($"shipments?legalEntityId={entityId}");
        var invoiceRequests = await Api.GetAllAsync<CustomerInvoiceRequest>($"customer-invoice-requests?legalEntityId={entityId}");
        var items = await Api.GetAllAsync<Item>($"items?legalEntityId={entityId}&sellable=true");
        var partners = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&customer=true");
        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!quotations.Ok || quotations.Value is null)
        {
            _pageProblem = quotations.Problem;
            return;
        }

        if (!deliveries.Ok || deliveries.Value is null)
        {
            _pageProblem = deliveries.Problem;
            return;
        }

        if (!shipments.Ok || shipments.Value is null)
        {
            _pageProblem = shipments.Problem;
            return;
        }

        if (!invoiceRequests.Ok || invoiceRequests.Value is null)
        {
            _pageProblem = invoiceRequests.Problem;
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!partners.Ok || partners.Value is null)
        {
            _pageProblem = partners.Problem;
            return;
        }

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        _orders = orders.Value.OrderByDescending(x => x.OrderDate).ToList();
        _quotations = quotations.Value.OrderByDescending(x => x.QuotationDate).ToList();
        _deliveries = deliveries.Value.Where(x => x.LegalEntityId == entityId).OrderByDescending(x => x.ShipDate).ToList();
        _shipments = shipments.Value.Where(x => x.LegalEntityId == entityId).OrderByDescending(x => x.CreatedAt).ToList();
        _invoiceRequests = invoiceRequests.Value.OrderByDescending(x => x.RequestedAt).ToList();
        _items = items.Value;
        _partners = partners.Value;
        _warehouses = warehouses.Value;
    }

    private void ApplyPreselect()
    {
        if (PreselectOrderId is not { } orderId
            || _appliedOrderPreselect == orderId
            || _orders.Count == 0)
        {
            return;
        }

        var order = _orders.FirstOrDefault(x => x.Id == orderId);

        if (order is null)
        {
            return;
        }

        _appliedOrderPreselect = orderId;
        _selectedOrder = order;
    }

    private void SelectOrder(SalesOrder order) =>
        _selectedOrder = _selectedOrder?.Id == order.Id ? null : order;

    private void StepOrder(int delta)
    {
        var orders = FilteredOrders;
        var index = SelectedOrderIndex;

        if (index < 0)
        {
            return;
        }

        var next = Math.Clamp(index + delta, 0, orders.Count - 1);

        if (next != index)
        {
            _selectedOrder = orders[next];
        }
    }

    private void SortOrdersBy(string field)
    {
        if (_orderSort == field)
        {
            _orderSortDescending = !_orderSortDescending;
        }
        else
        {
            _orderSort = field;
            _orderSortDescending = field is "date" or "requested" or "total";
        }
    }

    private List<SalesOrder> SortOrders(IEnumerable<SalesOrder> orders)
    {
        Func<SalesOrder, IComparable> key = _orderSort switch
        {
            "number" => order => order.OrderNumber,
            "customer" => order => CustomerLabel(order.CustomerId),
            "status" => order => order.Status,
            "requested" => order => order.RequestedDeliveryDate,
            "total" => order => order.TotalAmount.AmountValue,
            _ => order => order.OrderDate
        };

        return _orderSortDescending
            ? orders.OrderByDescending(key).ToList()
            : orders.OrderBy(key).ToList();
    }

    private bool MatchesOrder(SalesOrder order, string query) =>
        order.OrderNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || CustomerLabel(order.CustomerId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(order.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || order.OrderDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || order.RequestedDeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || (order.CustomerPurchaseOrderNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || Display.Money(order.TotalAmount).Contains(query, StringComparison.OrdinalIgnoreCase);

    private Task ConfirmOrderAsync(SalesOrder order) => ConfirmOrderWithOverrideAsync(order, null);

    private Task ConfirmOverrideAsync((SalesOrder Order, string? OverrideReason) args) =>
        ConfirmOrderWithOverrideAsync(args.Order, args.OverrideReason);

    private async Task ConfirmOrderWithOverrideAsync(SalesOrder order, string? overrideReason)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<SalesOrder>(
            $"sales-orders/{order.Id}/confirm",
            new { overrideReason },
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Sales order {0} confirmed.", result.Value.OrderNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task ReserveOrderAsync(SalesOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var lines = new List<object>();

        foreach (var line in order.Lines)
        {
            var remaining = line.OrderedQuantity.Amount
                - line.ReservedQuantity.Amount
                - line.DeliveredQuantity.Amount
                - line.CancelledQuantity.Amount;

            if (remaining <= 0)
            {
                continue;
            }

            var locationId = line.StorageLocationId ?? await DefaultLocationAsync(line.WarehouseId);

            if (locationId is null)
            {
                _busy = false;
                _actionProblem = SalesPanelHelpers.Missing("storageLocationId", UiText.T("Warehouse {0} has no default storage location.", SalesPanelHelpers.WarehouseLabel(_warehouses, line.WarehouseId)));
                return;
            }

            lines.Add(new
            {
                salesOrderLineId = line.Id,
                storageLocationId = locationId,
                lotId = line.LotId,
                serialId = line.SerialId
            });
        }

        var result = await Api.PostAsync<SalesOrder>(
            $"sales-orders/{order.Id}/reserve",
            new { lines },
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Sales order {0} is {1}.", result.Value.OrderNumber, Display.Label(result.Value.Status));
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task ReserveOrderWithSelectionsAsync(IReadOnlyList<ReserveSelection> selections)
    {
        if (_selectedOrder is not { } order)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _busy = true;

        var lines = selections
            .Select(selection => new
            {
                salesOrderLineId = selection.SalesOrderLineId,
                storageLocationId = selection.StorageLocationId,
                lotId = selection.LotId,
                serialId = selection.SerialId
            })
            .ToList();

        var result = await Api.PostAsync<SalesOrder>(
            $"sales-orders/{order.Id}/reserve",
            new { lines },
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Sales order {0} is {1}.", result.Value.OrderNumber, Display.Label(result.Value.Status));
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task CancelLineAsync(SalesOrderLine line)
    {
        if (_selectedOrder is not { } order)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _busy = true;

        var fulfilled = Math.Max(line.DeliveredQuantity.Amount, line.InvoicedQuantity.Amount);
        var quantity = Math.Max(
            0m,
            line.OrderedQuantity.Amount
            - fulfilled
            - line.ReservedQuantity.Amount
            - line.CancelledQuantity.Amount);

        var result = await Api.PostAsync<SalesOrder>(
            $"sales-orders/{order.Id}/lines/{line.Id}/cancel",
            new { quantity },
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Line {0} on {1} cancelled.", line.LineNumber, result.Value.OrderNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task OrderAmendedAsync(SalesOrder order)
    {
        _actionProblem = null;
        _success = UiText.T("Sales order {0} amended to version {1}.", order.OrderNumber, order.Version);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task CancelOrderAsync(SalesOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<SalesOrder>(
            $"sales-orders/{order.Id}/cancel",
            new { reason = "Cancelled from the web console." },
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Sales order {0} cancelled.", result.Value.OrderNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task OnOrderCreatedAsync(SalesOrder order)
    {
        _actionProblem = null;
        _success = UiText.T("Sales order {0} created.", order.OrderNumber);
        await LoadAsync();
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task<Guid?> DefaultLocationAsync(Guid warehouseId)
    {
        var warehouse = _warehouses.FirstOrDefault(x => x.Id == warehouseId);

        if (warehouse?.DefaultStorageLocationId is { } defaultId)
        {
            return defaultId;
        }

        var locations = await SalesPanelHelpers.EnsureLocationsAsync(Api, _locations, warehouseId);

        return locations.FirstOrDefault(x => x.IsDefault && x.Status == "active")?.Id
            ?? locations.FirstOrDefault(x => x.Status == "active")?.Id;
    }

    private Shipment? LatestShipmentForDelivery(Guid deliveryId) =>
        _shipments
            .Where(x => x.DeliveryRequestId == deliveryId)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault(x => x.Status != "cancelled")
        ?? _shipments
            .Where(x => x.DeliveryRequestId == deliveryId)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();

    private string FulfillmentProgress(Guid orderId)
    {
        var delivery = SalesPanelHelpers.LatestDeliveryFor(_deliveries, orderId);

        if (delivery is null)
        {
            return UiText.T("No delivery");
        }

        var shipment = LatestShipmentForDelivery(delivery.Id);
        var progress = $"{delivery.DeliveryRequestNumber} · {SalesPanelHelpers.PickPackProgress(delivery)}";
        return shipment is null
            ? progress
            : $"{progress} · {Display.Label(shipment.Status)}";
    }

    private string? FulfillmentTask(Guid orderId)
    {
        var delivery = SalesPanelHelpers.LatestDeliveryFor(_deliveries, orderId);

        if (delivery?.PickTaskNumber is not { } taskNumber)
        {
            return null;
        }

        return $"{taskNumber} · {Display.Label(delivery.PickTaskStatus ?? "open")}";
    }

    private static (decimal Total, string Currency) OrderTotals(IReadOnlyList<SalesOrder> orders) =>
        (
            orders.Where(order => order.Status != "cancelled").Sum(order => order.TotalAmount.AmountValue),
            orders.FirstOrDefault()?.TotalAmount.Currency ?? ""
        );
}
