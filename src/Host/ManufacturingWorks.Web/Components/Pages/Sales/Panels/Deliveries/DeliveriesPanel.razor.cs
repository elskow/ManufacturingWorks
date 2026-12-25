using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Deliveries;

public partial class DeliveriesPanel
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public int RefreshVersion { get; set; }

    [Parameter] public Guid? PreselectDeliveryId { get; set; }

    [Parameter] public Guid? PreselectOrderId { get; set; }

    private List<DeliveryRequest> _deliveries = [];
    private List<SalesOrder> _orders = [];
    private List<Item> _items = [];
    private List<BusinessPartner> _partners = [];
    private List<Warehouse> _warehouses = [];
    private List<CustomerInvoiceRequest> _invoiceRequests = [];
    private readonly Dictionary<Guid, List<StorageLocation>> _locations = [];

    private string _deliveryFilter = "";
    private string? _deliveryStatusFilter;
    private DeliveryRequest? _selectedDelivery;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _deliveryProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadedRefreshVersion;
    private Guid? _appliedDeliveryPreselect;
    private bool _loaded;

    private bool CanDelivery => Session.HasPermission("sales.delivery.manage");

    private IEnumerable<Warehouse> WarehousesForEntity =>
        _warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private IReadOnlyList<StorageLocation> Locations => _locations.Values.SelectMany(x => x).ToList();

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(_orders, orderId);

    private void HandleRowKeyDown(KeyboardEventArgs e, Action select) => SalesPanelHelpers.HandleRowKeyDown(e, select);

    private List<(string Status, int Count)> DeliveryStatusGroups =>
        _deliveries.GroupBy(d => d.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<DeliveryRequest> FilteredDeliveries
    {
        get
        {
            var scoped = _deliveryStatusFilter is { } status
                ? _deliveries.Where(d => d.Status == status)
                : _deliveries;
            var query = _deliveryFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(d =>
                    d.DeliveryRequestNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || OrderNumber(d.SalesOrderId).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || (d.InvoiceNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (d.Shipment?.ShipmentNumber.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (d.Shipment?.Carrier.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (d.Shipment?.TrackingNumber?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (d.Shipment?.RecipientName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                    || Display.Label(d.Status).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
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

            if (EntityId != entityId)
            {
                return;
            }

            ApplyPreselect();
            return;
        }

        if (RefreshVersion != _loadedRefreshVersion)
        {
            _loadedRefreshVersion = RefreshVersion;
            _pageProblem = null;
            _actionProblem = null;
            _success = null;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }

            ApplyPreselect();
            return;
        }

        ApplyPreselect();
    }

    private void ResetState()
    {
        _deliveries = [];
        _orders = [];
        _items = [];
        _partners = [];
        _warehouses = [];
        _invoiceRequests = [];
        _locations.Clear();
        _deliveryStatusFilter = null;
        _selectedDelivery = null;
        _busy = false;
        _pageProblem = null;
        _actionProblem = null;
        _deliveryProblem = null;
        _success = null;
        _appliedDeliveryPreselect = null;
    }

    private async Task LoadAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        _pageProblem = null;

        var deliveries = await Api.GetAllAsync<DeliveryRequest>($"delivery-requests?legalEntityId={entityId}");
        var orders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");
        var items = await Api.GetAllAsync<Item>($"items?legalEntityId={entityId}");
        var partners = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&customer=true");
        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={entityId}");
        var invoiceRequests = await Api.GetAllAsync<CustomerInvoiceRequest>($"customer-invoice-requests?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!deliveries.Ok || deliveries.Value is null)
        {
            _pageProblem = deliveries.Problem;
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = orders.Problem;
            return;
        }

        if (!items.Ok || items.Value is null)
        {
            _pageProblem = items.Problem;
            return;
        }

        if (!partners.Ok || partners.Value is null)
        {
            _pageProblem = partners.Problem;
            return;
        }

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = warehouses.Problem;
            return;
        }

        if (!invoiceRequests.Ok || invoiceRequests.Value is null)
        {
            _pageProblem = invoiceRequests.Problem;
            return;
        }

        _deliveries = deliveries.Value.Where(x => x.LegalEntityId == entityId).OrderByDescending(x => x.ShipDate).ToList();
        _orders = orders.Value.OrderByDescending(x => x.OrderDate).ToList();
        _items = items.Value;
        _partners = partners.Value;
        _warehouses = warehouses.Value;
        _invoiceRequests = invoiceRequests.Value.OrderByDescending(x => x.RequestedAt).ToList();

        foreach (var warehouse in WarehousesForEntity)
        {
            await SalesPanelHelpers.EnsureLocationsAsync(Api, _locations, warehouse.Id);

            if (EntityId != entityId)
            {
                return;
            }
        }
    }

    private void ApplyPreselect()
    {
        if (PreselectDeliveryId is not { } deliveryId
            || _appliedDeliveryPreselect == deliveryId
            || _deliveries.Count == 0)
        {
            return;
        }

        var delivery = _deliveries.FirstOrDefault(x => x.Id == deliveryId);

        if (delivery is null)
        {
            return;
        }

        _appliedDeliveryPreselect = deliveryId;
        _selectedDelivery = delivery;
    }

    private void SelectDelivery(DeliveryRequest delivery)
    {
        _deliveryProblem = null;
        _selectedDelivery = _selectedDelivery?.Id == delivery.Id ? null : delivery;
    }

    private void CloseDeliveryDetail()
    {
        _selectedDelivery = null;
        _deliveryProblem = null;
    }

    private async Task CancelDeliveryAsync(DeliveryRequest delivery)
    {
        _actionProblem = null;
        _deliveryProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<DeliveryRequest>(
            $"delivery-requests/{delivery.Id}/cancel",
            new { reason = UiText.T("Cancelled from the web console.") },
            idempotencyKey: $"web-delivery-cancel:{delivery.Id}:{delivery.Version}",
            ifMatch: delivery.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _deliveryProblem = result.Problem;
            _selectedDelivery = _deliveries.FirstOrDefault(x => x.Id == delivery.Id) ?? delivery;
            return;
        }

        _success = UiText.T("Delivery request {0} cancelled.", result.Value.DeliveryRequestNumber);
        await LoadAsync();
        _selectedDelivery = _deliveries.FirstOrDefault(x => x.Id == delivery.Id);
    }

    private async Task ConfirmDeliveryAsync(DeliveryRequest delivery)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<DeliveryRequest>(
            $"delivery-requests/{delivery.Id}/confirm",
            null,
            idempotencyKey: $"web-delivery-confirm:{delivery.Id}:{delivery.Version}",
            ifMatch: delivery.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _deliveryProblem = result.Problem;
            _selectedDelivery = _deliveries.FirstOrDefault(x => x.Id == delivery.Id) ?? delivery;
            return;
        }

        await LoadAsync();
        _selectedDelivery = _deliveries.FirstOrDefault(x => x.Id == delivery.Id);

        var invoiceRequest = _invoiceRequests.FirstOrDefault(x => x.DeliveryRequestId == delivery.Id);

        if (invoiceRequest is { Status: "failed" })
        {
            var code = invoiceRequest.FailureCode ?? "SALES_INVOICE_UNAVAILABLE";
            _actionProblem = new ApiProblem(
                code,
                UiText.T("Delivery request {0} confirmed, but the invoice request failed: {1}. Retry it from Invoices.", result.Value.DeliveryRequestNumber, code),
                422,
                new Dictionary<string, string>());
            return;
        }

        _success = string.IsNullOrWhiteSpace(result.Value.InvoiceNumber)
            ? UiText.T("Delivery request {0} confirmed.", result.Value.DeliveryRequestNumber)
            : UiText.T("Delivery request {0} confirmed; invoice {1} created.", result.Value.DeliveryRequestNumber, result.Value.InvoiceNumber);
    }

    private async Task RefreshSelectedDeliveryAsync()
    {
        var selectedId = _selectedDelivery?.Id;
        _actionProblem = null;
        _deliveryProblem = null;
        await LoadAsync();

        if (selectedId is { } deliveryId)
        {
            _selectedDelivery = _deliveries.FirstOrDefault(x => x.Id == deliveryId);
        }
    }

    private async Task OnDeliveryCreatedAsync(DeliveryRequest delivery)
    {
        _actionProblem = null;
        _success = UiText.T("Delivery request {0} created.", delivery.DeliveryRequestNumber);
        await LoadAsync();
        _selectedDelivery = _deliveries.FirstOrDefault(x => x.Id == delivery.Id);
    }

}
