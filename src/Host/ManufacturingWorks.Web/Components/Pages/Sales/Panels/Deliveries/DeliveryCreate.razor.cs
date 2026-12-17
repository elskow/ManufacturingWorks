using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Deliveries;

public partial class DeliveryCreate
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter] public Guid? PreselectOrderId { get; set; }

    [Parameter] public EventCallback<DeliveryRequest> OnCreated { get; set; }

    private Guid? _deliveryOrderId;
    private Guid? _deliveryWarehouseId;
    private string _deliveryShipDate = SalesPanelHelpers.Today(1);
    private List<DeliveryLineDraft> _deliveryLines = [];
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _appliedPreselect;
    private bool _pendingOpen;

    private IEnumerable<Warehouse> WarehousesForEntity =>
        Warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code);

    private IEnumerable<SalesOrder> DeliverableOrders =>
        Orders.Where(x => x.Status is "partially_reserved" or "reserved" or "partially_delivered").OrderBy(x => x.OrderNumber);

    private IEnumerable<Warehouse> DeliveryWarehouses
    {
        get
        {
            var order = Orders.FirstOrDefault(x => x.Id == _deliveryOrderId);

            return order is null
                ? []
                : WarehousesForEntity.Where(x => order.Lines.Any(line => line.WarehouseId == x.Id));
        }
    }

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    protected override async Task OnParametersSetAsync()
    {
        if (PreselectOrderId is not { } orderId
            || _appliedPreselect == orderId)
        {
            return;
        }

        var order = Orders.FirstOrDefault(x => x.Id == orderId);

        if (order is null)
        {
            return;
        }

        _appliedPreselect = orderId;
        _deliveryOrderId = orderId;
        await DeliveryOrderChangedAsync();
        _pendingOpen = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_pendingOpen)
        {
            return;
        }

        _pendingOpen = false;
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.openCreatePanel", "create-delivery").AsTask());
    }

    private async Task DeliveryOrderChangedAsync()
    {
        _problem = null;
        _deliveryLines = [];

        var order = Orders.FirstOrDefault(x => x.Id == _deliveryOrderId);

        if (order is null)
        {
            _deliveryWarehouseId = null;
            return;
        }

        var warehouseId = order.Lines.Select(x => x.WarehouseId).FirstOrDefault(x => WarehousesForEntity.Any(w => w.Id == x));

        if (warehouseId == Guid.Empty)
        {
            _deliveryWarehouseId = null;
            return;
        }

        _deliveryWarehouseId = warehouseId;
        BuildDeliveryLines(order, warehouseId);
        await Task.CompletedTask;
    }

    private void DeliveryWarehouseChanged()
    {
        _problem = null;
        _deliveryLines = [];

        var order = Orders.FirstOrDefault(x => x.Id == _deliveryOrderId);

        if (order is null || _deliveryWarehouseId is not { } warehouseId)
        {
            return;
        }

        BuildDeliveryLines(order, warehouseId);
    }

    private void BuildDeliveryLines(SalesOrder order, Guid warehouseId)
    {
        var openRequestedByLine = Deliveries
            .Where(x => x.SalesOrderId == order.Id && x.Status == "open")
            .SelectMany(x => x.Lines)
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.RequestedQuantity.Amount));

        _deliveryLines = order.Lines
            .Where(x => x.WarehouseId == warehouseId)
            .Select(x => new
            {
                Line = x,
                Available = x.ReservedQuantity.Amount
                    - x.DeliveredQuantity.Amount
                    - openRequestedByLine.GetValueOrDefault(x.Id),
            })
            .Where(x => x.Available > 0)
            .Select(x => new DeliveryLineDraft
            {
                SalesOrderLineId = x.Line.Id,
                ItemId = x.Line.ItemId,
                Reserved = x.Line.ReservedQuantity,
                Uom = x.Line.Uom,
                Quantity = x.Available.ToString("0.######", CultureInfo.InvariantCulture),
            })
            .ToList();
    }

    private Guid? DefaultLocation(Guid warehouseId)
    {
        var warehouse = Warehouses.FirstOrDefault(x => x.Id == warehouseId);

        if (warehouse?.DefaultStorageLocationId is { } defaultId)
        {
            return defaultId;
        }

        var locations = Locations.Where(x => x.WarehouseId == warehouseId).ToList();

        return locations.FirstOrDefault(x => x.IsDefault && x.Status == "active")?.Id
            ?? locations.FirstOrDefault(x => x.Status == "active")?.Id;
    }

    private async Task CreateDeliveryAsync()
    {
        _problem = null;

        var order = Orders.FirstOrDefault(x => x.Id == _deliveryOrderId);

        if (order is null || _deliveryWarehouseId is not { } warehouseId)
        {
            _problem = SalesPanelHelpers.Missing("salesOrderId", "Choose a deliverable sales order and a warehouse.");
            return;
        }

        if (!SalesPanelHelpers.TryDate(_deliveryShipDate, out var shipDate))
        {
            _problem = SalesPanelHelpers.Missing("shipDate", "Enter the ship date as yyyy-MM-dd.");
            return;
        }

        if (_deliveryLines.Count == 0)
        {
            _problem = SalesPanelHelpers.Missing("lines", "The order has no reserved quantity in this warehouse.");
            return;
        }

        var lines = new List<object>();

        foreach (var draft in _deliveryLines)
        {
            var orderLine = order.Lines.FirstOrDefault(x => x.Id == draft.SalesOrderLineId);

            if (orderLine is null || !SalesPanelHelpers.TryPositive(draft.Quantity, out _))
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", "Enter a quantity greater than zero on every delivery line.");
                return;
            }

            var locationId = orderLine.StorageLocationId ?? DefaultLocation(warehouseId);

            if (locationId is null)
            {
                _problem = SalesPanelHelpers.Missing("storageLocationId", "The warehouse has no default storage location.");
                return;
            }

            lines.Add(new
            {
                salesOrderLineId = draft.SalesOrderLineId,
                quantity = new { value = draft.Quantity, uom = draft.Uom },
                storageLocationId = locationId,
            });
        }

        _busy = true;
        var result = await Api.PostAsync<DeliveryRequest>("delivery-requests", new
        {
            salesOrderId = order.Id,
            warehouseId,
            shipDate,
            lines,
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _deliveryLines = [];
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class DeliveryLineDraft
    {
        public Guid SalesOrderLineId { get; set; }
        public Guid ItemId { get; set; }
        public QuantityValue Reserved { get; set; } = new("0", "");
        public string Uom { get; set; } = "";
        public string Quantity { get; set; } = "";
    }
}
