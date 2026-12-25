using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Orders;

public partial class OrderCreate
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Inject] private IJSRuntime Js { get; set; } = null!;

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
    private string _mirrorPurchaseOrderId = "";
    private string _customerPurchaseOrderNumber = "";
    private string _customerPurchaseOrderDate = "";
    private string _shipToName = "";
    private string _shipToLine1 = "";
    private string _shipToLine2 = "";
    private string _shipToCity = "";
    private string _shipToPostalCode = "";
    private string _shipToCountryCode = "";
    private string _shipToContactName = "";
    private string _shipToContactEmail = "";
    private string _shipToContactPhone = "";
    private string _date = SalesPanelHelpers.Today();
    private string _deliveryDate = SalesPanelHelpers.Today(14);
    private List<OrderLineDraft> _lines = [new()];
    private Dictionary<string, List<UomConversion>> _conversionCache = [];
    private Dictionary<Guid, List<StorageLocation>> _locationCache = [];
    private bool _busy;
    private ApiProblem? _problem;
    private Guid? _appliedPreselect;
    private bool _pendingOpen;

    private bool CanDiscountOverride => Session.HasPermission("sales.discount.override");

    private bool IsQuotationDerived => _sourceQuotationId is not null;

    private IEnumerable<BusinessPartner> Customers =>
        Partners.Where(x => x.IsActive && x.IsCustomer).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Item> SellableItems =>
        Items.Where(x => x.IsActive).OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Warehouse> WarehousesForEntity =>
        Warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private Guid? DefaultWarehouseId() =>
        WarehousesForEntity.FirstOrDefault(x => x.DefaultStorageLocationId is not null)?.Id
        ?? WarehousesForEntity.FirstOrDefault()?.Id;

    private decimal OrderDraftTotal =>
        _lines.Sum(line => LineTotal(line));

    private static decimal LineTotal(OrderLineDraft line)
    {
        if (!SalesPanelHelpers.TryPositive(line.Quantity, out var qty)
            || !SalesPanelHelpers.TryNonNegative(line.UnitPrice, out var price))
        {
            return 0m;
        }

        var discount = SalesPanelHelpers.TryDiscount(line.DiscountPercent, out var percent) ? percent : 0m;
        return qty * price * (1m - discount / 100m);
    }

    protected override async Task OnParametersSetAsync()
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
        await ApplyQuotationToOrderAsync();
        _pendingOpen = true;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_pendingOpen)
        {
            return;
        }

        _pendingOpen = false;
        await CircuitClosed.IgnoreAsync(() => Js.InvokeVoidAsync("mwShell.openCreatePanel", "create-sales-order").AsTask());
    }

    private async Task ApplyQuotationToOrderAsync()
    {
        _problem = null;

        var quotation = Quotations.FirstOrDefault(x => x.Id == _sourceQuotationId);

        if (quotation is null)
        {
            _customerId = null;
            _deliveryDate = SalesPanelHelpers.Today(14);
            _lines = [new() { WarehouseId = DefaultWarehouseId() }];
            await EnsureLineLocationsAsync(_lines[0]);
            return;
        }

        var warehouseId = DefaultWarehouseId();

        _customerId = quotation.CustomerId;
        _deliveryDate = quotation.RequestedDeliveryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _lines = quotation.Lines
            .Select(line => new OrderLineDraft
            {
                ItemId = line.ItemId,
                Uom = line.Uom,
                UomOptions = [line.Uom],
                Quantity = line.Quantity.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                WarehouseId = warehouseId,
                UnitPrice = (line.Quantity.Amount == 0
                        ? line.UnitPrice.AmountValue
                        : line.LineAmount.AmountValue / line.Quantity.Amount)
                    .ToString("0.####", CultureInfo.InvariantCulture)
            })
            .ToList();

        if (_lines.Count == 0)
        {
            _lines = [new() { WarehouseId = warehouseId }];
        }

        foreach (var line in _lines)
        {
            await EnsureLineLocationsAsync(line);
            await LoadStockOptionsAsync(line);
        }
    }

    private async Task AddOrderLineAsync()
    {
        var inheritedWarehouse = _lines.LastOrDefault(x => x.WarehouseId is not null)?.WarehouseId
            ?? DefaultWarehouseId();
        var line = new OrderLineDraft { WarehouseId = inheritedWarehouse };
        _lines.Add(line);
        await EnsureLineLocationsAsync(line);
    }

    private void RemoveOrderLine(OrderLineDraft line) => _lines.Remove(line);

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private async Task ItemChangedAsync(OrderLineDraft line, string? value)
    {
        line.ItemId = Guid.TryParse(value, out var itemId) ? itemId : null;
        line.Uom = "";
        line.UomOptions = [];
        line.LotId = null;
        line.SerialId = null;
        line.LotOptions = [];
        line.SerialOptions = [];
        line.StockProblem = null;

        if (line.ItemId is not { } selectedId)
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == selectedId);

        if (item is null)
        {
            return;
        }

        line.UomOptions = await SalesPanelHelpers.UomOptionsAsync(Api, _conversionCache, item);
        line.Uom = item.BaseUom;
        await EnsureLineLocationsAsync(line);
        await LoadStockOptionsAsync(line);
        await RefreshPreviewAsync(line);
    }

    private async Task RefreshAllPreviewsAsync()
    {
        foreach (var line in _lines)
        {
            await RefreshPreviewAsync(line);
        }
    }

    private async Task UnitPriceChangedAsync(OrderLineDraft line)
    {
        if (string.IsNullOrWhiteSpace(line.UnitPrice))
        {
            await RefreshPreviewAsync(line);
            return;
        }

        line.PreviewRequest++;
        line.PricePreview = "";
    }

    private async Task RefreshPreviewAsync(OrderLineDraft line)
    {
        line.PreviewRequest++;
        var requestVersion = line.PreviewRequest;
        line.PricePreview = "";

        if (IsQuotationDerived
            || EntityId is not { } entityId
            || _customerId is not { } customerId
            || line.ItemId is not { } itemId
            || !string.IsNullOrWhiteSpace(line.UnitPrice)
            || !SalesPanelHelpers.TryPositive(line.Quantity, out _)
            || !SalesPanelHelpers.TryDate(_date, out var pricingDate))
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null)
        {
            return;
        }

        var uom = string.IsNullOrWhiteSpace(line.Uom) ? item.BaseUom : line.Uom;
        var result = await Api.PreviewSalesPriceAsync(new SalesPricePreviewRequest(
            entityId,
            customerId,
            itemId,
            new QuantityValue(line.Quantity.Trim(), uom),
            uom,
            pricingDate));

        if (requestVersion != line.PreviewRequest)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            return;
        }

        line.PricePreview = $"{Display.Money(result.Value.UnitPrice)} · {SalesPanelHelpers.PriceSourceLabel(result.Value.PriceSource, result.Value.PriceReferenceId, result.Value.PriceListCode, result.Value.PriceBreakMinimumQuantity)}";
    }

    private async Task LineWarehouseChangedAsync(OrderLineDraft line, string? value)
    {
        line.WarehouseId = Guid.TryParse(value, out var warehouseId) ? warehouseId : null;
        line.StorageLocationId = null;
        line.Locations = [];
        line.LotId = null;
        line.SerialId = null;
        line.LotOptions = [];
        line.SerialOptions = [];
        line.StockProblem = null;
        await EnsureLineLocationsAsync(line);
        await LoadStockOptionsAsync(line);
    }

    private async Task LineLocationChangedAsync(OrderLineDraft line, string? value)
    {
        line.StorageLocationId = Guid.TryParse(value, out var locationId) ? locationId : null;
        line.LotId = null;
        line.SerialId = null;
        line.LotOptions = [];
        line.SerialOptions = [];
        line.StockProblem = null;
        await LoadStockOptionsAsync(line);
    }

    private async Task EnsureLineLocationsAsync(OrderLineDraft line)
    {
        if (line.WarehouseId is not { } warehouseId)
        {
            line.Locations = [];
            line.StorageLocationId = null;
            return;
        }

        var locations = await SalesPanelHelpers.EnsureLocationsAsync(Api, _locationCache, warehouseId);
        var active = locations
            .Where(x => x.Status == "active")
            .OrderBy(x => x.Code, StringComparer.Ordinal)
            .ToList();
        line.Locations = active;

        if (line.StorageLocationId is { } selected && active.Any(x => x.Id == selected))
        {
            return;
        }

        var warehouse = Warehouses.FirstOrDefault(x => x.Id == warehouseId);
        var defaultLocation = warehouse?.DefaultStorageLocationId is { } defaultId && active.Any(x => x.Id == defaultId)
            ? defaultId
            : active.FirstOrDefault(x => x.IsDefault)?.Id ?? active.FirstOrDefault()?.Id;
        line.StorageLocationId = defaultLocation;
    }

    private async Task LoadStockOptionsAsync(OrderLineDraft line)
    {
        line.LotOptions = [];
        line.SerialOptions = [];
        line.StockProblem = null;

        if (line.ItemId is not { } itemId)
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null || (!SalesPanelHelpers.IsLotTracked(item) && !SalesPanelHelpers.IsSerialTracked(item)))
        {
            return;
        }

        if (EntityId is not { } entityId || line.WarehouseId is not { } warehouseId || line.StorageLocationId is not { } locationId)
        {
            line.StockProblem = UiText.T("Choose a warehouse and storage location to view eligible stock.");
            return;
        }

        line.LoadingStock = true;
        var result = await SalesPanelHelpers.LoadStockOptionsAsync(
            Api,
            entityId,
            item,
            warehouseId,
            locationId,
            line.LotId,
            line.SerialId);
        line.LoadingStock = false;
        line.LotOptions = result.Lots.ToList();
        line.SerialOptions = result.Serials.ToList();
        line.StockProblem = result.Problem;
    }

    private bool IsLotLine(OrderLineDraft line) =>
        line.ItemId is { } itemId && SalesPanelHelpers.IsLotTracked(Items.FirstOrDefault(x => x.Id == itemId));

    private bool IsSerialLine(OrderLineDraft line) =>
        line.ItemId is { } itemId && SalesPanelHelpers.IsSerialTracked(Items.FirstOrDefault(x => x.Id == itemId));

    private async Task CreateOrderAsync()
    {
        _problem = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        if (_customerId is null)
        {
            _problem = SalesPanelHelpers.Missing("customerId", UiText.T("Choose a customer."));
            return;
        }

        if (!SalesPanelHelpers.TryDate(_date, out var orderDate) || !SalesPanelHelpers.TryDate(_deliveryDate, out var deliveryDate))
        {
            _problem = SalesPanelHelpers.Missing("orderDate", UiText.T("Enter dates as yyyy-MM-dd."));
            return;
        }

        DateOnly? customerPurchaseOrderDate = null;

        if (!string.IsNullOrWhiteSpace(_customerPurchaseOrderDate))
        {
            if (!SalesPanelHelpers.TryDate(_customerPurchaseOrderDate, out var parsedPurchaseOrderDate))
            {
                _problem = SalesPanelHelpers.Missing("customerPurchaseOrderDate", UiText.T("Enter the customer PO date as yyyy-MM-dd."));
                return;
            }

            customerPurchaseOrderDate = parsedPurchaseOrderDate;
        }

        var shipToValues = new[]
        {
            _shipToName,
            _shipToLine1,
            _shipToLine2,
            _shipToCity,
            _shipToPostalCode,
            _shipToCountryCode,
            _shipToContactName,
            _shipToContactEmail,
            _shipToContactPhone
        };
        object? shipTo = shipToValues.Any(value => !string.IsNullOrWhiteSpace(value))
            ? new
            {
                name = _shipToName.Trim(),
                line1 = _shipToLine1.Trim(),
                line2 = _shipToLine2.Trim(),
                city = _shipToCity.Trim(),
                postalCode = _shipToPostalCode.Trim(),
                countryCode = _shipToCountryCode.Trim(),
                contactName = _shipToContactName.Trim(),
                contactEmail = _shipToContactEmail.Trim(),
                contactPhone = _shipToContactPhone.Trim()
            }
            : null;

        var lines = new List<object>();

        foreach (var line in _lines)
        {
            if (line.ItemId is not { } itemId)
            {
                _problem = SalesPanelHelpers.Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            if (line.WarehouseId is not { } lineWarehouseId)
            {
                _problem = SalesPanelHelpers.Missing("lines.warehouseId", UiText.T("Choose a warehouse on every line."));
                return;
            }

            var item = Items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.itemId", UiText.T("Choose an item on every line."));
                return;
            }

            if (!SalesPanelHelpers.TryPositive(line.Quantity, out var quantity))
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", UiText.T("Enter a quantity greater than zero."));
                return;
            }

            if (SalesPanelHelpers.IsSerialTracked(item) && quantity != 1m)
            {
                _problem = SalesPanelHelpers.Missing("lines.quantity", UiText.T("Serial-tracked lines require a quantity of exactly one."));
                return;
            }

            await EnsureLineLocationsAsync(line);

            if ((SalesPanelHelpers.IsLotTracked(item) || SalesPanelHelpers.IsSerialTracked(item)) && line.StorageLocationId is null)
            {
                _problem = SalesPanelHelpers.Missing("lines.storageLocationId", UiText.T("Choose a warehouse with an active storage location for tracked items."));
                return;
            }

            var uom = string.IsNullOrWhiteSpace(line.Uom) ? item.BaseUom : line.Uom;
            var linePayload = new Dictionary<string, object?>
            {
                ["itemId"] = item.Id,
                ["quantity"] = new { value = line.Quantity, uom },
                ["uom"] = uom,
                ["warehouseId"] = lineWarehouseId
            };

            if (line.StorageLocationId is { } storageLocationId)
            {
                linePayload["storageLocationId"] = storageLocationId;
            }

            if (line.LotId is { } lotId)
            {
                linePayload["lotId"] = lotId;
            }

            if (line.SerialId is { } serialId)
            {
                linePayload["serialId"] = serialId;
            }

            var priceText = line.UnitPrice.Trim();

            if (!IsQuotationDerived && priceText.Length > 0)
            {
                if (!SalesPanelHelpers.TryPositive(priceText, out _))
                {
                    _problem = SalesPanelHelpers.Missing("lines.unitPrice", UiText.T("Enter a price greater than zero or leave it blank to resolve automatically."));
                    return;
                }

                linePayload["unitPrice"] = new { amount = priceText, currency = Currency };
            }

            var discountText = line.DiscountPercent.Trim();

            if (!IsQuotationDerived && discountText.Length > 0)
            {
                if (!SalesPanelHelpers.TryDiscount(discountText, out _))
                {
                    _problem = SalesPanelHelpers.Missing("lines.discountPercent", UiText.T("Enter a discount between 0 and 100 percent, or leave it blank."));
                    return;
                }

                linePayload["discountPercent"] = discountText;
                var reasonText = line.DiscountOverrideReason.Trim();

                if (reasonText.Length > 0)
                {
                    linePayload["discountOverrideReason"] = reasonText;
                }
            }

            lines.Add(linePayload);
        }

        var customer = Partners.FirstOrDefault(x => x.Id == _customerId);
        Guid? counterpartId = customer?.LegalEntityId is { } linked && linked != entityId ? linked : null;
        Guid? mirrorPurchaseOrderId = null;

        if (!string.IsNullOrWhiteSpace(_mirrorPurchaseOrderId))
        {
            if (!Guid.TryParse(_mirrorPurchaseOrderId.Trim(), out var parsedMirror))
            {
                _problem = SalesPanelHelpers.Missing("intercompanyPurchaseOrderId", UiText.T("Enter the mirror purchase order identifier, or leave it blank."));
                return;
            }

            if (counterpartId is null)
            {
                _problem = SalesPanelHelpers.Missing("intercompanyPurchaseOrderId", UiText.T("Choose a customer that represents another legal entity before linking a mirror order."));
                return;
            }

            mirrorPurchaseOrderId = parsedMirror;
        }

        _busy = true;
        var result = await Api.PostAsync<SalesOrder>("sales-orders", new
        {
            legalEntityId = entityId,
            customerId = _customerId,
            counterpartLegalEntityId = counterpartId,
            intercompanyPurchaseOrderId = mirrorPurchaseOrderId,
            sourceQuotationId = _sourceQuotationId,
            orderDate,
            requestedDeliveryDate = deliveryDate,
            customerPurchaseOrderNumber = string.IsNullOrWhiteSpace(_customerPurchaseOrderNumber) ? null : _customerPurchaseOrderNumber.Trim(),
            customerPurchaseOrderDate,
            shipTo,
            lines
        });
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem;
            return;
        }

        _sourceQuotationId = null;
        _mirrorPurchaseOrderId = "";
        _customerPurchaseOrderNumber = "";
        _customerPurchaseOrderDate = "";
        _shipToName = "";
        _shipToLine1 = "";
        _shipToLine2 = "";
        _shipToCity = "";
        _shipToPostalCode = "";
        _shipToCountryCode = "";
        _shipToContactName = "";
        _shipToContactEmail = "";
        _shipToContactPhone = "";
        _lines = [new() { WarehouseId = DefaultWarehouseId() }];
        await EnsureLineLocationsAsync(_lines[0]);
        await OnCreated.InvokeAsync(result.Value);
    }

    private sealed class OrderLineDraft
    {
        public Guid? ItemId { get; set; }
        public string Uom { get; set; } = "";
        public List<string> UomOptions { get; set; } = [];
        public string Quantity { get; set; } = "1";
        public Guid? WarehouseId { get; set; }
        public Guid? StorageLocationId { get; set; }
        public List<StorageLocation> Locations { get; set; } = [];
        public List<StockOption> LotOptions { get; set; } = [];
        public List<StockOption> SerialOptions { get; set; } = [];
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public bool LoadingStock { get; set; }
        public string? StockProblem { get; set; }
        public string UnitPrice { get; set; } = "";
        public string DiscountPercent { get; set; } = "";
        public string DiscountOverrideReason { get; set; } = "";
        public int PreviewRequest { get; set; }
        public string PricePreview { get; set; } = "";
    }
}
