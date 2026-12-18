using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Orders;

public partial class OrderCreate
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public string Currency { get; set; } = "USD";

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<Quotation> Quotations { get; set; } = [];

    [Parameter] public Guid? PreselectSourceQuotationId { get; set; }

    [Parameter] public EventCallback<SalesOrder> OnCreated { get; set; }

    private Guid? _customerId;
    private Guid? _sourceQuotationId;
    private string _date = SalesPanelHelpers.Today();
    private string _deliveryDate = SalesPanelHelpers.Today(14);
    private List<OrderLineDraft> _lines = [new()];
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _appliedPreselect;
    private bool _pendingOpen;

    private IEnumerable<BusinessPartner> Customers =>
        Partners.Where(x => x.IsActive && x.IsCustomer).OrderBy(x => x.Code);

    private IEnumerable<Item> SellableItems =>
        Items.Where(x => x.IsActive).OrderBy(x => x.Code);

    private IEnumerable<Warehouse> WarehousesForEntity =>
        Warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code);

    private Guid? DefaultWarehouseId() =>
        WarehousesForEntity.FirstOrDefault(x => x.DefaultStorageLocationId is not null)?.Id
        ?? WarehousesForEntity.FirstOrDefault()?.Id;

    private decimal OrderDraftTotal =>
        _lines.Sum(line =>
            SalesPanelHelpers.TryPositive(line.Quantity, out var qty) && SalesPanelHelpers.TryNonNegative(line.UnitPrice, out var price)
                ? qty * price
                : 0m);

    protected override void OnParametersSet()
    {
        if (PreselectSourceQuotationId is not { } quotationId
            || _appliedPreselect == quotationId)
        {
            return;
        }

        var quotation = Quotations.FirstOrDefault(x => x.Id == quotationId && x.Status == "accepted");

        if (quotation is null)
        {
            return;
        }

        _appliedPreselect = quotationId;
        _sourceQuotationId = quotationId;
        ApplyQuotationToOrder();
        _pendingOpen = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_pendingOpen)
        {
            return;
        }

        _pendingOpen = false;
        await CircuitClosed.IgnoreAsync(() => JS.InvokeVoidAsync("mwShell.openCreatePanel", "create-sales-order").AsTask());
    }

    private void ApplyQuotationToOrder()
    {
        _problem = null;

        var quotation = Quotations.FirstOrDefault(x => x.Id == _sourceQuotationId);

        if (quotation is null)
        {
            _customerId = null;
            _deliveryDate = SalesPanelHelpers.Today(14);
            _lines = [new() { WarehouseId = DefaultWarehouseId() }];
            return;
        }

        var warehouseId = DefaultWarehouseId();

        _customerId = quotation.CustomerId;
        _deliveryDate = quotation.RequestedDeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _lines = quotation.Lines
            .Select(line => new OrderLineDraft
            {
                ItemId = line.ItemId,
                Quantity = line.Quantity.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                WarehouseId = warehouseId,
                UnitPrice = (line.Quantity.Amount == 0
                        ? line.UnitPrice.AmountValue
                        : line.LineAmount.AmountValue / line.Quantity.Amount)
                    .ToString("0.####", CultureInfo.InvariantCulture),
            })
            .ToList();

        if (_lines.Count == 0)
        {
            _lines = [new() { WarehouseId = warehouseId }];
        }
    }

    private void AddOrderLine()
    {
        var inheritedWarehouse = _lines.LastOrDefault(x => x.WarehouseId is not null)?.WarehouseId
            ?? DefaultWarehouseId();
        _lines.Add(new OrderLineDraft { WarehouseId = inheritedWarehouse });
    }

    private void RemoveOrderLine(OrderLineDraft line) => _lines.Remove(line);

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private async Task CreateOrderAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_customerId is null)
        {
            _problem = SalesPanelHelpers.Missing("customerId", "Choose a customer.");
            return;
        }

        if (!SalesPanelHelpers.TryDate(_date, out var orderDate) || !SalesPanelHelpers.TryDate(_deliveryDate, out var deliveryDate))
        {
            _problem = SalesPanelHelpers.Missing("orderDate", "Enter dates as yyyy-MM-dd.");
            return;
        }

        var lines = new List<object>();

        foreach (var line in _lines)
        {
            if (line.ItemId is not { } itemId)
            {
                _problem = SalesPanelHelpers.Missing("lines.itemId", "Choose an item on every line.");
                return;
            }

            if (line.WarehouseId is not { } lineWarehouseId)
            {
                _problem = SalesPanelHelpers.Missing("lines.warehouseId", "Choose a warehouse on every line.");
                return;
            }

            var item = Items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.itemId", "Choose an item on every line.");
                return;
            }

            if (!SalesPanelHelpers.TryPositive(line.Quantity, out _))
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", "Enter a quantity greater than zero.");
                return;
            }

            var linePayload = new Dictionary<string, object?>
            {
                ["itemId"] = item.Id,
                ["quantity"] = new { value = line.Quantity, uom = item.BaseUom },
                ["warehouseId"] = lineWarehouseId,
            };
            var priceText = line.UnitPrice.Trim();

            if (_sourceQuotationId is null && priceText.Length > 0)
            {
                if (!SalesPanelHelpers.TryPositive(priceText, out _))
                {
                    _problem = SalesPanelHelpers.Missing("lines.unitPrice", "Enter a price greater than zero or leave it blank to resolve automatically.");
                    return;
                }

                linePayload["unitPrice"] = new { amount = priceText, currency = Currency };
            }

            lines.Add(linePayload);
        }

        _busy = true;
        var result = await Api.PostAsync<SalesOrder>("sales-orders", new
        {
            legalEntityId = entityId,
            customerId = _customerId,
            sourceQuotationId = _sourceQuotationId,
            orderDate,
            requestedDeliveryDate = deliveryDate,
            lines,
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _sourceQuotationId = null;
        _lines = [new() { WarehouseId = DefaultWarehouseId() }];
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class OrderLineDraft
    {
        public Guid? ItemId { get; set; }
        public string Quantity { get; set; } = "1";
        public Guid? WarehouseId { get; set; }
        public string UnitPrice { get; set; } = "";
    }
}
