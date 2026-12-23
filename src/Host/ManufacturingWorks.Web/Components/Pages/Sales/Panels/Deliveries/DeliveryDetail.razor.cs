using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Deliveries;

public partial class DeliveryDetail
{
    [Inject] private SessionStore Session { get; set; } = default!;

    [Parameter, EditorRequired] public DeliveryRequest Delivery { get; set; } = default!;

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<StorageLocation> Locations { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoiceRequest> InvoiceRequests { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public ApiProblem? Problem { get; set; }

    [Parameter] public EventCallback<DeliveryRequest> OnConfirm { get; set; }

    [Parameter] public EventCallback<DeliveryRequest> OnCancel { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    private static readonly string[] DeliveryProgressSteps = ["Open", "Confirmed"];

    private bool _canDelivery => Session.HasPermission("sales.delivery.manage");

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(Orders, orderId);

    private string WarehouseLabel(Guid warehouseId) => SalesPanelHelpers.WarehouseLabel(Warehouses, warehouseId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private string LocationLabel(Guid locationId) => SalesPanelHelpers.LocationLabel(Locations, locationId);

    private CustomerInvoiceRequest? InvoiceRequestFor(Guid deliveryId) =>
        InvoiceRequests.FirstOrDefault(x => x.DeliveryRequestId == deliveryId);

    private IReadOnlyList<DocumentFlow.Step> DeliveryFlow(DeliveryRequest delivery)
    {
        var steps = new List<DocumentFlow.Step>();
        var order = Orders.FirstOrDefault(x => x.Id == delivery.SalesOrderId);

        if (order is null)
        {
            steps.Add(new("Sales order", OrderNumber(delivery.SalesOrderId), Lucide.ShoppingCart, Muted: true));
        }
        else
        {
            steps.Add(new("Sales order", order.OrderNumber, Lucide.ShoppingCart, order.Status, SalesPanelHelpers.OrderHref(order)));
        }

        steps.Add(new("Delivery", delivery.DeliveryRequestNumber, Lucide.Truck, delivery.Status, SalesPanelHelpers.DeliveryHref(delivery), Current: true));
        SalesPanelHelpers.AddInvoiceStep(steps, delivery.LegalEntityId, delivery, InvoiceRequests);
        return steps;
    }

    private static int DeliveryProgressIndex(string status) =>
        status switch
        {
            "open" => 0,
            "confirmed" => 1,
            _ => -1
        };
}
