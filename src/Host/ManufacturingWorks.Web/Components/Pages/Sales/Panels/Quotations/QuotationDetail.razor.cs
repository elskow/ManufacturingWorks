using Blazicons;
using System.Globalization;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Quotations;

public partial class QuotationDetail
{
    [Inject] private SessionStore Session { get; set; } = default!;

    [Inject] private NavigationManager Nav { get; set; } = default!;

    [Parameter, EditorRequired] public Quotation Quotation { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<BusinessPartner> Partners { get; set; } = [];

    [Parameter] public IReadOnlyList<SalesOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<DeliveryRequest> Deliveries { get; set; } = [];

    [Parameter] public IReadOnlyList<CustomerInvoiceRequest> InvoiceRequests { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<Quotation> OnIssue { get; set; }

    [Parameter] public EventCallback<Quotation> OnAccept { get; set; }

    [Parameter] public EventCallback<Quotation> OnReject { get; set; }

    private static readonly string[] QuotationProgressSteps = ["Draft", "Confirmed", "Accepted"];

    private bool _canOrderManage => Session.HasPermission("sales.order.manage");

    private BusinessPartner? CustomerPartner =>
        Partners.FirstOrDefault(x => x.Id == Quotation.CustomerId);

    private Item? FindItem(Guid itemId) =>
        Items.FirstOrDefault(x => x.Id == itemId);

    private string CustomerLabel(Guid customerId) => SalesPanelHelpers.CustomerLabel(Partners, customerId);

    private string ItemLabel(Guid itemId) => SalesPanelHelpers.ItemLabel(Items, itemId);

    private void PrepareOrderFromQuotation() =>
        Nav.NavigateTo($"/sales/orders?entity={Quotation.LegalEntityId}&source={Quotation.Id}#create-sales-order");

    private SalesOrder? LinkedOrderFor(Quotation quotation) =>
        Orders.FirstOrDefault(x => x.SourceQuotationId == quotation.Id);

    private SalesOrder? ActiveLinkedOrderFor(Quotation quotation) =>
        Orders.FirstOrDefault(x => x.SourceQuotationId == quotation.Id && x.Status != "cancelled");

    private static string DiscountLabel(string value) =>
        decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? $"{parsed:0.##}%"
            : "—";

    private static int QuotationProgressIndex(string status) =>
        status switch
        {
            "draft" => 0,
            "confirmed" => 1,
            "accepted" => 2,
            _ => -1
        };
}