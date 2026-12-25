using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Deliveries;

public partial class DeliveryCreate
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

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
        Warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<SalesOrder> DeliverableOrders =>
        Orders.Where(x => x.Status is "partially_reserved" or "reserved" or "partially_delivered" or "partially_invoiced").OrderBy(x => x.OrderNumber, StringComparer.Ordinal);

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
        await CircuitClosed.IgnoreAsync(() => Js.InvokeVoidAsync("mwShell.openCreatePanel", "create-delivery").AsTask());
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
        await BuildDeliveryLinesAsync(order, warehouseId);
    }

    private async Task DeliveryWarehouseChangedAsync()
    {
        _problem = null;
        _deliveryLines = [];

        var order = Orders.FirstOrDefault(x => x.Id == _deliveryOrderId);

        if (order is null || _deliveryWarehouseId is not { } warehouseId)
        {
            return;
        }

        await BuildDeliveryLinesAsync(order, warehouseId);
    }

    private async Task BuildDeliveryLinesAsync(SalesOrder order, Guid warehouseId)
    {
        var openRequestedByLine = Deliveries
            .Where(x => x.SalesOrderId == order.Id && x.Status is "open" or "packed_ready" or "packed")
            .SelectMany(x => x.Lines)
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.RequestedQuantity.Amount));

        var drafts = new List<DeliveryLineDraft>();

        foreach (var line in order.Lines.Where(x => x.WarehouseId == warehouseId))
        {
            var remaining = line.ReservedQuantity.Amount - openRequestedByLine.GetValueOrDefault(line.Id);

            if (remaining <= 0)
            {
                continue;
            }

            var item = Items.FirstOrDefault(x => x.Id == line.ItemId);
            var locationId = line.StorageLocationId ?? DefaultLocation(warehouseId);
            var draft = new DeliveryLineDraft
            {
                SalesOrderLineId = line.Id,
                ItemId = line.ItemId,
                Reserved = line.ReservedQuantity,
                Remaining = new QuantityValue(remaining.ToString("0.######", CultureInfo.InvariantCulture), line.Uom),
                Uom = line.Uom,
                Quantity = remaining.ToString("0.######", CultureInfo.InvariantCulture),
                StorageLocationId = locationId,
                LotId = line.LotId,
                SerialId = line.SerialId,
                LotTracked = SalesPanelHelpers.IsLotTracked(item),
                SerialTracked = SalesPanelHelpers.IsSerialTracked(item)
            };

            if ((draft.LotTracked || draft.SerialTracked) && item is not null)
            {
                if (EntityId is not { } entityId || locationId is null)
                {
                    draft.Problem = UiText.T("Choose a warehouse with a storage location to load eligible stock.");
                }
                else
                {
                    draft.Loading = true;
                    var options = await SalesPanelHelpers.LoadStockOptionsAsync(
                        Api,
                        entityId,
                        item,
                        warehouseId,
                        locationId.Value,
                        line.LotId,
                        line.SerialId);
                    draft.Loading = false;
                    draft.LotOptions = options.Lots.ToList();
                    draft.SerialOptions = options.Serials.ToList();
                    draft.Problem = options.Problem;

                    if (draft.LotId is { } lotId && draft.LotOptions.All(option => option.Id != lotId))
                    {
                        draft.LotId = null;
                    }

                    if (draft.SerialId is { } serialId && draft.SerialOptions.All(option => option.Id != serialId))
                    {
                        draft.SerialId = null;
                    }
                }
            }

            drafts.Add(draft);
        }

        _deliveryLines = drafts;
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
            _problem = SalesPanelHelpers.Missing("salesOrderId", UiText.T("Choose a deliverable sales order and a warehouse."));
            return;
        }

        if (!SalesPanelHelpers.TryDate(_deliveryShipDate, out var shipDate))
        {
            _problem = SalesPanelHelpers.Missing("shipDate", UiText.T("Enter the ship date as yyyy-MM-dd."));
            return;
        }

        if (_deliveryLines.Count == 0)
        {
            _problem = SalesPanelHelpers.Missing("lines", UiText.T("The order has no reserved quantity in this warehouse."));
            return;
        }

        var lines = new List<object>();

        foreach (var draft in _deliveryLines)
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

            var orderLine = order.Lines.FirstOrDefault(x => x.Id == draft.SalesOrderLineId);

            if (orderLine is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.salesOrderLineId", UiText.T("A delivery line no longer matches the sales order."));
                return;
            }

            var locationId = draft.StorageLocationId ?? orderLine.StorageLocationId ?? DefaultLocation(warehouseId);

            if (locationId is null)
            {
                _problem = SalesPanelHelpers.Missing("storageLocationId", UiText.T("The warehouse has no default storage location."));
                return;
            }

            if (draft.LotTracked && draft.LotId is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.lotId", UiText.T("Choose a lot for every included lot-tracked line."));
                return;
            }

            if (draft.SerialTracked && draft.SerialId is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.serialId", UiText.T("Choose a serial number for every included serial-tracked line."));
                return;
            }

            var linePayload = new Dictionary<string, object?>
            {
                ["salesOrderLineId"] = draft.SalesOrderLineId,
                ["quantity"] = new { value = quantityText, uom = draft.Uom },
                ["storageLocationId"] = locationId
            };

            if (draft.LotId is { } lotId)
            {
                linePayload["lotId"] = lotId;
            }

            if (draft.SerialId is { } serialId)
            {
                linePayload["serialId"] = serialId;
            }

            lines.Add(linePayload);
        }

        if (lines.Count == 0)
        {
            _problem = SalesPanelHelpers.Missing("lines", UiText.T("Enter a positive quantity on at least one delivery line."));
            return;
        }

        _busy = true;
        var result = await Api.PostAsync<DeliveryRequest>("delivery-requests", new
        {
            salesOrderId = order.Id,
            warehouseId,
            shipDate,
            lines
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
        public QuantityValue Remaining { get; set; } = new("0", "");
        public string Uom { get; set; } = "";
        public string Quantity { get; set; } = "";
        public Guid? StorageLocationId { get; set; }
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public bool LotTracked { get; set; }
        public bool SerialTracked { get; set; }
        public List<StockOption> LotOptions { get; set; } = [];
        public List<StockOption> SerialOptions { get; set; } = [];
        public bool Loading { get; set; }
        public string? Problem { get; set; }
    }
}
