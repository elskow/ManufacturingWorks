using Blazicons;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Orders;

public partial class OrderDetail
{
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

    [Parameter] public EventCallback<SalesOrder> OnReserve { get; set; }

    [Parameter] public EventCallback<SalesOrder> OnCancel { get; set; }

    private bool _canOrderManage => Session.HasPermission("sales.order.manage");
    private bool _canOrderApprove => Session.HasPermission("sales.order.approve");
    private bool _canDelivery => Session.HasPermission("sales.delivery.manage");

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private string WarehouseLabel(Guid warehouseId) => SalesPanelHelpers.WarehouseLabel(Warehouses, warehouseId);

    private string QuotationNumber(Guid quotationId) => SalesPanelHelpers.QuotationNumber(Quotations, quotationId);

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

}
