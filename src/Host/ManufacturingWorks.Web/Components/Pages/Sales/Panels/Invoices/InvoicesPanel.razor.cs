using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Invoices;

public partial class InvoicesPanel
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public string Timezone { get; set; } = "";

    private List<CustomerInvoiceRequest> _invoiceRequests = [];
    private List<SalesOrder> _orders = [];
    private List<DeliveryRequest> _deliveries = [];

    private string _invoiceFilter = "";
    private string? _invoiceStatusFilter;
    private Guid? _manualDeliveryId;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadedRefreshVersion;
    private bool _loaded;

    private bool _canDelivery => Session.HasPermission("sales.delivery.manage");

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(_orders, orderId);

    private string DeliveryNumber(Guid deliveryId) => SalesPanelHelpers.DeliveryNumber(_deliveries, deliveryId);

    private List<DeliveryRequest> ManualInvoiceDeliveries =>
        _deliveries
            .Where(delivery => delivery.Status is "confirmed" or "delivered"
                && !_invoiceRequests.Any(request => request.DeliveryRequestId == delivery.Id && request.Status == "posted"))
            .ToList();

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
        _manualDeliveryId = null;
        _busy = false;
        _pageProblem = null;
        _actionProblem = null;
        _success = null;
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
        var deliveries = await Api.GetAllAsync<DeliveryRequest>($"delivery-requests?legalEntityId={entityId}");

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

    private async Task RetryInvoiceRequestAsync(CustomerInvoiceRequest request) =>
        await PostInvoiceRequestAsync(
            request.SalesOrderId,
            request.DeliveryRequestId,
            $"web-invoice-retry:{request.Id}:{Guid.NewGuid():N}");

    private async Task CreateManualInvoiceRequestAsync()
    {
        if (_manualDeliveryId is not { } deliveryId)
        {
            return;
        }

        var delivery = _deliveries.FirstOrDefault(x => x.Id == deliveryId);

        if (delivery is null)
        {
            return;
        }

        _manualDeliveryId = null;
        await PostInvoiceRequestAsync(
            delivery.SalesOrderId,
            deliveryId,
            $"web-invoice-create:{deliveryId:N}:{Guid.NewGuid():N}");
    }

    private async Task PostInvoiceRequestAsync(Guid salesOrderId, Guid deliveryRequestId, string idempotencyKey)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<CustomerInvoiceRequest>(
            "customer-invoice-requests",
            new
            {
                salesOrderId,
                deliveryRequestId,
            },
            idempotencyKey: idempotencyKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        if (result.Value.Status != "posted")
        {
            var code = result.Value.FailureCode ?? "SALES_INVOICE_FAILED";
            _actionProblem = new ApiProblem(code, UiText.T("The invoice request failed: {0}.", code), 422, new Dictionary<string, string>());
            await LoadAsync();
            return;
        }

        _success = UiText.T("Invoice {0} created for delivery {1}.", result.Value.InvoiceNumber, DeliveryNumber(deliveryRequestId));
        await LoadAsync();
    }
}
