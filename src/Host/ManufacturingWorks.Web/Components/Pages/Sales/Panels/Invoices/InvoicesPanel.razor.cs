using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Invoices;

public partial class InvoicesPanel
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    private List<CustomerInvoiceRequest> _invoiceRequests = [];
    private List<SalesOrder> _orders = [];
    private List<DeliveryRequest> _deliveries = [];

    private string _invoiceFilter = "";
    private string? _invoiceStatusFilter;
    private ApiProblem? _pageProblem;

    private Guid? _loadedEntityId;
    private int _loadedRefreshVersion;
    private bool _loaded;

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(_orders, orderId);

    private string DeliveryNumber(Guid deliveryId) => SalesPanelHelpers.DeliveryNumber(_deliveries, deliveryId);

    private List<(string Status, int Count)> InvoiceStatusGroups =>
        _invoiceRequests.GroupBy(r => r.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<CustomerInvoiceRequest> FilteredInvoiceRequests
    {
        get
        {
            var scoped = _invoiceStatusFilter is { } status
                ? _invoiceRequests.Where(r => r.Status == status)
                : _invoiceRequests;
            var query = _invoiceFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(r =>
                    (r.InvoiceNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || OrderNumber(r.SalesOrderId).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || DeliveryNumber(r.DeliveryRequestId).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (r.FailureCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || Display.Label(r.Status).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        if (!_loaded || entityId != _loadedEntityId)
        {
            ResetState();
            _loaded = true;
            _loadedEntityId = entityId;
            _loadedRefreshVersion = RefreshVersion;
            await LoadAsync();
            return;
        }

        if (RefreshVersion != _loadedRefreshVersion)
        {
            _loadedRefreshVersion = RefreshVersion;
            _pageProblem = null;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }
        }
    }

    private void ResetState()
    {
        _invoiceRequests = [];
        _orders = [];
        _deliveries = [];
        _invoiceStatusFilter = null;
        _pageProblem = null;
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var invoiceRequests = await Api.GetAllAsync<CustomerInvoiceRequest>($"customer-invoice-requests?legalEntityId={entityId}");
        var orders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");
        var deliveries = await Api.GetAllAsync<DeliveryRequest>("delivery-requests");

        if (EntityId != entityId)
        {
            return;
        }

        if (!invoiceRequests.Ok || invoiceRequests.Value is null)
        {
            _pageProblem = invoiceRequests.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!deliveries.Ok || deliveries.Value is null)
        {
            _pageProblem = deliveries.Problem;
            return;
        }

        _invoiceRequests = invoiceRequests.Value.OrderByDescending(x => x.RequestedAt).ToList();
        _orders = orders.Value.OrderByDescending(x => x.OrderDate).ToList();
        _deliveries = deliveries.Value.Where(x => x.LegalEntityId == entityId).OrderByDescending(x => x.ShipDate).ToList();
    }
}
