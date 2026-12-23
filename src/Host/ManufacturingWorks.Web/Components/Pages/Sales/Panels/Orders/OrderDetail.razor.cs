using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Orders;

public partial class OrderDetail
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Parameter, EditorRequired] public SalesOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<Quotation> Quotations { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoiceRequest> InvoiceRequests { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public bool ShowNavigation { get; set; }

    [Parameter] public string? Position { get; set; }

    [Parameter] public bool HasPrevious { get; set; }

    [Parameter] public bool HasNext { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback OnPrevious { get; set; }

    [Parameter] public EventCallback OnNext { get; set; }

    [Parameter] public EventCallback<SalesOrder> OnConfirm { get; set; }

    [Parameter] public EventCallback<(SalesOrder Order, string? OverrideReason)> OnConfirmWithOverride { get; set; }

    [Parameter] public EventCallback<IReadOnlyList<ReserveSelection>> OnReserveLines { get; set; }

    [Parameter] public EventCallback<SalesOrder> OnCancel { get; set; }

    [Parameter] public EventCallback<SalesOrderLine> OnCancelLine { get; set; }

    private readonly Dictionary<Guid, ReserveLineState> _reserveStates = [];
    private readonly Dictionary<Guid, List<StorageLocation>> _locations = [];

    private bool _canOrderManage => Session.HasPermission("sales.order.manage");
    private bool _canCreditOverride => Session.HasPermission("sales.credit.override");
    private bool _canDelivery => Session.HasPermission("sales.delivery.manage");

    private Guid? _overrideOrderId;
    private string _overrideReason = "";
    private Guid? _loadedReserveOrderId;
    private int _loadedReserveVersion;
    private ApiProblem? _reserveProblem;

    protected override async Task OnParametersSetAsync()
    {
        if (_overrideOrderId != Order.Id)
        {
            _overrideOrderId = Order.Id;
            _overrideReason = "";
        }

        if (_loadedReserveOrderId == Order.Id && _loadedReserveVersion == Order.Version)
        {
            return;
        }

        _loadedReserveOrderId = Order.Id;
        _loadedReserveVersion = Order.Version;
        await LoadReserveStatesAsync();
    }

    private static bool IsReservableStatus(string status) =>
        status is "confirmed" or "partially_reserved" or "reserved" or "partially_delivered" or "partially_invoiced";

    private static decimal CancellableLineQuantity(SalesOrderLine line) =>
        Math.Max(
            0m,
            line.OrderedQuantity.Amount
            - Math.Max(line.DeliveredQuantity.Amount, line.InvoicedQuantity.Amount)
            - line.ReservedQuantity.Amount
            - line.CancelledQuantity.Amount);

    private bool CanCancelLine(SalesOrderLine line) =>
        _canOrderManage
        && IsReservableStatus(Order.Status)
        && CancellableLineQuantity(line) > 0;

    private async Task LoadReserveStatesAsync()
    {
        _reserveStates.Clear();
        _reserveProblem = null;

        if (!_canOrderManage || !IsReservableStatus(Order.Status))
        {
            return;
        }

        var orderId = Order.Id;

        foreach (var line in Order.Lines.Where(line => SalesPanelHelpers.RemainingToReserve(line) > 0))
        {
            var item = Items.FirstOrDefault(x => x.Id == line.ItemId);
            var state = new ReserveLineState
            {
                Line = line,
                LotId = line.LotId,
                SerialId = line.SerialId,
            };

            var locations = await SalesPanelHelpers.EnsureLocationsAsync(Api, _locations, line.WarehouseId);
            state.Locations = locations
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .ToList();

            if (line.StorageLocationId is { } lineLocation && state.Locations.Any(x => x.Id == lineLocation))
            {
                state.StorageLocationId = lineLocation;
            }
            else
            {
                var warehouse = Warehouses.FirstOrDefault(x => x.Id == line.WarehouseId);
                state.StorageLocationId = warehouse?.DefaultStorageLocationId is { } defaultId && state.Locations.Any(x => x.Id == defaultId)
                    ? defaultId
                    : state.Locations.FirstOrDefault(x => x.IsDefault)?.Id ?? state.Locations.FirstOrDefault()?.Id;
            }

            _reserveStates[line.Id] = state;

            if (orderId != Order.Id)
            {
                return;
            }

            await LoadReserveStockAsync(state);
        }
    }

    private async Task LoadReserveStockAsync(ReserveLineState state)
    {
        state.LotOptions = [];
        state.SerialOptions = [];
        state.Problem = null;

        if (state.ItemId is not { } itemId)
        {
            return;
        }

        var item = Items.FirstOrDefault(x => x.Id == itemId);

        if (item is null || (!SalesPanelHelpers.IsLotTracked(item) && !SalesPanelHelpers.IsSerialTracked(item)))
        {
            state.LotId = null;
            state.SerialId = null;
            return;
        }

        if (state.StorageLocationId is not { } locationId)
        {
            state.Problem = "Choose a storage location.";
            return;
        }

        state.Loading = true;
        var result = await SalesPanelHelpers.LoadStockOptionsAsync(
            Api,
            Order.LegalEntityId,
            item,
            state.Line.WarehouseId,
            locationId);
        state.Loading = false;
        state.LotOptions = result.Lots.ToList();
        state.SerialOptions = result.Serials.ToList();
        state.Problem = result.Problem;

        if (state.LotId is { } lotId && state.LotOptions.All(option => option.Id != lotId))
        {
            state.LotId = null;
        }

        if (state.SerialId is { } serialId && state.SerialOptions.All(option => option.Id != serialId))
        {
            state.SerialId = null;
        }
    }

    private async Task ReserveLocationChangedAsync(ReserveLineState state, string? value)
    {
        state.StorageLocationId = Guid.TryParse(value, out var locationId) ? locationId : null;
        state.LotId = null;
        state.SerialId = null;
        await LoadReserveStockAsync(state);
    }

    private async Task ReserveSelectionsAsync()
    {
        _reserveProblem = null;

        if (_reserveStates.Count == 0)
        {
            return;
        }

        var selections = new List<ReserveSelection>();

        foreach (var state in _reserveStates.Values)
        {
            if (state.StorageLocationId is not { } locationId)
            {
                _reserveProblem = SalesPanelHelpers.Missing("storageLocationId", "Choose a storage location for every remaining line.");
                return;
            }

            if (IsLotLine(state))
            {
                if (state.LotOptions.Count == 0)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("lotId", "No eligible lots are available for a lot-tracked line in the selected location.");
                    return;
                }

                if (state.LotId is null)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("lotId", "Choose a lot for every lot-tracked line.");
                    return;
                }
            }

            if (IsSerialLine(state))
            {
                if (state.SerialOptions.Count == 0)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("serialId", "No eligible serial numbers are available for a serial-tracked line in the selected location.");
                    return;
                }

                if (state.SerialId is null)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("serialId", "Choose a serial number for every serial-tracked line.");
                    return;
                }
            }

            selections.Add(new ReserveSelection(state.Line.Id, locationId, state.LotId, state.SerialId));
        }

        await OnReserveLines.InvokeAsync(selections);
    }

    private bool IsLotLine(ReserveLineState state) => SalesPanelHelpers.IsLotTracked(ItemFor(state.Line.ItemId));

    private bool IsSerialLine(ReserveLineState state) => SalesPanelHelpers.IsSerialTracked(ItemFor(state.Line.ItemId));

    private Item? ItemFor(Guid itemId) => Items.FirstOrDefault(x => x.Id == itemId);

    private async Task ConfirmWithOverrideAsync()
    {
        var reason = _overrideReason.Trim();

        if (reason.Length == 0)
        {
            return;
        }

        _overrideReason = "";
        await OnConfirmWithOverride.InvokeAsync((Order, reason));
    }

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private string WarehouseLabel(Guid warehouseId) => SalesPanelHelpers.WarehouseLabel(Warehouses, warehouseId);

    private string QuotationNumber(Guid quotationId) => SalesPanelHelpers.QuotationNumber(Quotations, quotationId);

    private bool HasUnrequestedReservedQuantity()
    {
        var openRequested = Deliveries
            .Where(x => x.SalesOrderId == Order.Id && x.Status == "open")
            .SelectMany(x => x.Lines)
            .GroupBy(x => x.SalesOrderLineId)
            .ToDictionary(group => group.Key, group => group.Sum(x => x.RequestedQuantity.Amount));

        return Order.Lines.Any(line =>
            line.ReservedQuantity.Amount - openRequested.GetValueOrDefault(line.Id) > 0);
    }

    private IReadOnlyList<DeliveryRequest> OrderDeliveries =>
        Deliveries
            .Where(x => x.SalesOrderId == Order.Id)
            .OrderByDescending(x => x.ShipDate)
            .ThenByDescending(x => x.DeliveryRequestNumber, StringComparer.Ordinal)
            .ToArray();

    private CustomerInvoiceRequest? InvoiceRequestFor(Guid deliveryId) =>
        InvoiceRequests.FirstOrDefault(x => x.DeliveryRequestId == deliveryId);

    private IReadOnlyList<DocumentFlow.Step> OrderFlow(SalesOrder order)
    {
        var steps = new List<DocumentFlow.Step>();

        if (order.SourceQuotationId is { } quotationId)
        {
            var quotation = Quotations.FirstOrDefault(x => x.Id == quotationId);
            steps.Add(new("Quotation", quotation?.QuotationNumber ?? QuotationNumber(quotationId), Lucide.FileText, quotation?.Status, SalesPanelHelpers.QuotationHref(order.LegalEntityId, quotationId)));
        }
        steps.Add(new("Sales order", order.OrderNumber, Lucide.ShoppingCart, order.Status, SalesPanelHelpers.OrderHref(order), Current: true));
        SalesPanelHelpers.AddDeliveryAndInvoice(steps, order.LegalEntityId, SalesPanelHelpers.LatestDeliveryFor(Deliveries, order.Id), InvoiceRequests);
        return steps;
    }

    private sealed class ReserveLineState
    {
        public SalesOrderLine Line { get; set; } = default!;
        public Guid? ItemId => Line.ItemId;
        public List<StorageLocation> Locations { get; set; } = [];
        public Guid? StorageLocationId { get; set; }
        public List<StockOption> LotOptions { get; set; } = [];
        public List<StockOption> SerialOptions { get; set; } = [];
        public Guid? LotId { get; set; }
        public Guid? SerialId { get; set; }
        public bool Loading { get; set; }
        public string? Problem { get; set; }
    }
}
