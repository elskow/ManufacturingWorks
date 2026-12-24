using Blazicons;
using System.Globalization;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Orders;

public partial class SalesOrderDetail
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public SalesOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<Quotation> Quotations { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<Shipment> Shipments { get; set; } = [];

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

    [Parameter] public EventCallback<SalesOrder> OnAmended { get; set; }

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
    private Guid? _loadedAmendmentOrderId;
    private int _loadedAmendmentVersion;
    private List<SalesOrderAmendment> _amendments = [];
    private ApiProblem? _amendmentsProblem;
    private bool _amendOpen;
    private bool _amendBusy;
    private string _amendReason = "";
    private string _amendCreditOverrideReason = "";
    private ApiProblem? _amendProblem;
    private List<AmendLineDraft> _amendLines = [];
    private bool _printBusy;
    private ApiProblem? _printProblem;

    private sealed record AmendQuantityPayload(string Value, string Uom);

    private sealed record AmendPricePayload(string Amount, string Currency);

    private sealed record AmendLinePayload(
        Guid? SalesOrderLineId,
        AmendQuantityPayload Quantity,
        AmendPricePayload? UnitPrice,
        string? DiscountPercent,
        DateOnly? RequiredDate);

    private sealed record AmendOrderPayload(
        string Reason,
        IReadOnlyList<AmendLinePayload> Lines,
        string? CreditOverrideReason);

    private sealed class AmendLineDraft
    {
        public Guid SalesOrderLineId { get; init; }
        public string ItemLabel { get; init; } = "";
        public string Quantity { get; set; } = "";
        public string Uom { get; set; } = "";
        public string CurrentPriceLabel { get; init; } = "";
        public string UnitPrice { get; set; } = "";
        public string DiscountPercent { get; set; } = "";
        public string RequiredDate { get; set; } = "";
    }

    private bool HasOrderDeliveries => Deliveries.Any(x => x.SalesOrderId == Order.Id);

    private Shipment? ShipmentForDelivery(Guid deliveryId) =>
        Shipments
            .Where(x => x.DeliveryRequestId == deliveryId)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault(x => x.Status != "cancelled")
        ?? Shipments
            .Where(x => x.DeliveryRequestId == deliveryId)
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .FirstOrDefault();

    private bool HasOrderInvoiceRequests => InvoiceRequests.Any(x => x.SalesOrderId == Order.Id);

    private bool HasOrderCommittedQuantity =>
        Order.Lines.Any(x => x.DeliveredQuantity.Amount > 0 || x.InvoicedQuantity.Amount > 0 || x.ReturnedQuantity.Amount > 0);

    private bool HasUnapprovedCreditHold =>
        Order.CreditCheck?.Decision == "blocked" && Order.CreditOverrideActorId is null;

    private bool CanAmendOrder =>
        _canOrderManage
        && Order.Status is "draft" or "confirmed" or "partially_reserved" or "reserved"
        && !HasOrderDeliveries
        && !HasOrderInvoiceRequests
        && !HasOrderCommittedQuantity
        && !HasUnapprovedCreditHold;

    private string AmendDisabledReason =>
        !_canOrderManage ? UiText.T("Requires sales.order.manage.")
        : Order.Status is not ("draft" or "confirmed" or "partially_reserved" or "reserved") ? UiText.T("An order in {0} cannot be amended.", Display.Label(Order.Status))
        : HasOrderDeliveries || HasOrderInvoiceRequests ? UiText.T("Amendments are disabled after a delivery or invoice request exists.")
        : HasOrderCommittedQuantity ? UiText.T("Amendments are disabled after delivered or invoiced quantity exists.")
        : HasUnapprovedCreditHold ? UiText.T("Amendments are disabled while credit is on unapproved hold.")
        : "";

    protected override async Task OnParametersSetAsync()
    {
        if (_overrideOrderId != Order.Id)
        {
            _overrideOrderId = Order.Id;
            _overrideReason = "";
            _amendOpen = false;
            _amendLines = [];
            _amendProblem = null;
        }

        if (_loadedAmendmentOrderId != Order.Id || _loadedAmendmentVersion != Order.Version)
        {
            _loadedAmendmentOrderId = Order.Id;
            _loadedAmendmentVersion = Order.Version;
            await LoadAmendmentsAsync();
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
            state.Problem = UiText.T("Choose a storage location.");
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
                _reserveProblem = SalesPanelHelpers.Missing("storageLocationId", UiText.T("Choose a storage location for every remaining line."));
                return;
            }

            if (IsLotLine(state))
            {
                if (state.LotOptions.Count == 0)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("lotId", UiText.T("No eligible lots are available for a lot-tracked line in the selected location."));
                    return;
                }

                if (state.LotId is null)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("lotId", UiText.T("Choose a lot for every lot-tracked line."));
                    return;
                }
            }

            if (IsSerialLine(state))
            {
                if (state.SerialOptions.Count == 0)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("serialId", UiText.T("No eligible serial numbers are available for a serial-tracked line in the selected location."));
                    return;
                }

                if (state.SerialId is null)
                {
                    _reserveProblem = SalesPanelHelpers.Missing("serialId", UiText.T("Choose a serial number for every serial-tracked line."));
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

    private async Task PrintAsync()
    {
        if (_printBusy)
        {
            return;
        }

        _printBusy = true;
        _printProblem = null;

        try
        {
            _printProblem = await DocumentPrinter.PrintAsync(Api, JS, $"sales-orders/{Order.Id}/document");
        }
        finally
        {
            _printBusy = false;
        }
    }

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

    private async Task LoadAmendmentsAsync()
    {
        var orderId = Order.Id;
        var orderVersion = Order.Version;
        _amendmentsProblem = null;
        var result = await Api.GetAllAsync<SalesOrderAmendment>($"sales-orders/{orderId}/amendments");

        if (orderId != Order.Id || orderVersion != _loadedAmendmentVersion)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            _amendmentsProblem = result.Problem;
            _amendments = [];
            return;
        }

        _amendments = result.Value.OrderByDescending(x => x.CreatedAt).ToList();
    }

    private void OpenAmend()
    {
        if (!CanAmendOrder)
        {
            return;
        }

        _amendProblem = null;
        _amendReason = "";
        _amendCreditOverrideReason = "";
        _amendLines = Order.Lines
            .OrderBy(x => x.LineNumber)
            .Select(line => new AmendLineDraft
            {
                SalesOrderLineId = line.Id,
                ItemLabel = ItemLabel(line.ItemId),
                Quantity = line.OrderedQuantity.Value,
                Uom = line.OrderedQuantity.Uom,
                CurrentPriceLabel = Display.Money(line.UnitPrice),
                UnitPrice = "",
                DiscountPercent = line.DiscountPercent,
                RequiredDate = line.RequiredDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            })
            .ToList();
        _amendOpen = true;
    }

    private void CloseAmend()
    {
        if (_amendBusy)
        {
            return;
        }

        _amendOpen = false;
        _amendProblem = null;
    }

    private async Task SubmitAmendAsync()
    {
        if (_amendBusy)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_amendReason))
        {
            _amendProblem = new ApiProblem(
                "PLATFORM_SETTING_VALUE_INVALID",
                UiText.T("An amendment reason is required."),
                422,
                new Dictionary<string, string> { ["reason"] = UiText.T("Required.") });
            return;
        }

        _amendBusy = true;
        _amendProblem = null;
        var payload = new AmendOrderPayload(
            _amendReason.Trim(),
            _amendLines.Select(line => new AmendLinePayload(
                line.SalesOrderLineId,
                new AmendQuantityPayload(line.Quantity.Trim(), line.Uom),
                string.IsNullOrWhiteSpace(line.UnitPrice)
                    ? null
                    : new AmendPricePayload(line.UnitPrice.Trim(), Order.Currency),
                string.IsNullOrWhiteSpace(line.DiscountPercent) ? null : line.DiscountPercent.Trim(),
                DateOnly.TryParse(line.RequiredDate, CultureInfo.InvariantCulture, out var requiredDate)
                    ? requiredDate
                    : null)).ToList(),
            string.IsNullOrWhiteSpace(_amendCreditOverrideReason) ? null : _amendCreditOverrideReason.Trim());
        var orderId = Order.Id;
        var orderVersion = Order.Version;
        var result = await Api.PostAsync<SalesOrder>(
            $"sales-orders/{orderId}/amendments",
            payload,
            idempotencyKey: Guid.NewGuid().ToString("N"),
            ifMatch: orderVersion);
        _amendBusy = false;

        if (orderId != Order.Id)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            _amendProblem = result.Problem;
            return;
        }

        _amendOpen = false;
        await OnAmended.InvokeAsync(result.Value);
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
            steps.Add(new(UiText.T("Quotation"), quotation?.QuotationNumber ?? QuotationNumber(quotationId), Lucide.FileText, quotation?.Status, SalesPanelHelpers.QuotationHref(order.LegalEntityId, quotationId)));
        }
        steps.Add(new(UiText.T("Sales order"), order.OrderNumber, Lucide.ShoppingCart, order.Status, SalesPanelHelpers.OrderHref(order), Current: true));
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
