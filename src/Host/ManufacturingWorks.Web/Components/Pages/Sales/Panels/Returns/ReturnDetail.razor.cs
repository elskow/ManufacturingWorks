using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Returns;

public partial class ReturnDetail
{
    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public SalesReturn Return { get; set; } = default!;

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<SalesReturn> OnAuthorize { get; set; }

    [Parameter] public EventCallback<SalesReturn> OnCancel { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    private static IReadOnlyList<string> ReturnProgressSteps => [UiText.T("Draft"), UiText.T("Authorized")];
    private bool _printBusy;
    private ApiProblem? _printProblem;

    private bool _canReturn => Session.HasPermission("sales.return.manage");

    private bool CanCancel =>
        _canReturn
        && (Return.Status == "draft"
            || (Return.Status == "authorized"
                && Return.StockPostingId is null
                && Return.CreditNoteId is null));

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(Orders, orderId);

    private string DeliveryNumber(Guid deliveryId) => SalesPanelHelpers.DeliveryNumber(Deliveries, deliveryId);

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private string LocationLabel(Guid locationId) => SalesPanelHelpers.LocationLabel(Locations, locationId);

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
            _printProblem = await DocumentPrinter.PrintAsync(Api, JS, $"sales-returns/{Return.Id}/document");
        }
        finally
        {
            _printBusy = false;
        }
    }

    private IReadOnlyList<DocumentFlow.Step> ReturnFlow(SalesReturn salesReturn)
    {
        var steps = new List<DocumentFlow.Step>();
        var order = Orders.FirstOrDefault(x => x.Id == salesReturn.SalesOrderId);
        var delivery = Deliveries.FirstOrDefault(x => x.Id == salesReturn.DeliveryRequestId);

        steps.Add(order is null
            ? new(UiText.T("Sales order"), OrderNumber(salesReturn.SalesOrderId), Lucide.ShoppingCart, Muted: true)
            : new(UiText.T("Sales order"), order.OrderNumber, Lucide.ShoppingCart, order.Status, SalesPanelHelpers.OrderHref(order)));
        steps.Add(delivery is null
            ? new(UiText.T("Delivery"), DeliveryNumber(salesReturn.DeliveryRequestId), Lucide.Truck, Muted: true)
            : new(UiText.T("Delivery"), delivery.DeliveryRequestNumber, Lucide.Truck, delivery.Status, SalesPanelHelpers.DeliveryHref(delivery)));
        steps.Add(new(UiText.T("SalesReturn.Step"), salesReturn.ReturnNumber, Lucide.Undo2, salesReturn.Status, Current: true));

        if (string.IsNullOrWhiteSpace(salesReturn.StockPostingNumber))
        {
            steps.Add(new(UiText.T("Stock posting"), UiText.T("Not posted"), Lucide.Package, Muted: true));
        }
        else
        {
            steps.Add(new(UiText.T("Stock posting"), salesReturn.StockPostingNumber, Lucide.Package, Href: "/stock/ledger"));
        }

        return steps;
    }

    private static int ReturnProgressIndex(string status) =>
        status switch
        {
            "draft" => 0,
            "authorized" => 1,
            _ => -1
        };
}
