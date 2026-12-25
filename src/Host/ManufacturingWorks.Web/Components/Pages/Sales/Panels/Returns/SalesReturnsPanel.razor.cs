using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ManufacturingWorks.Web.Components.Pages.Sales.Panels.Returns;

public partial class SalesReturnsPanel
{
    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public int RefreshVersion { get; set; }

    private List<SalesReturn> _returns = [];
    private List<DeliveryRequest> _deliveries = [];
    private List<SalesOrder> _orders = [];
    private List<Item> _items = [];
    private List<BusinessPartner> _partners = [];
    private List<Warehouse> _warehouses = [];
    private readonly Dictionary<Guid, List<StorageLocation>> _locations = [];

    private string _returnFilter = "";
    private string? _returnStatusFilter;
    private SalesReturn? _selectedReturn;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private Guid? _loadedEntityId;
    private int _loadedRefreshVersion;
    private bool _loaded;

    private bool CanReturn => Session.HasPermission("sales.return.manage");

    private IEnumerable<Warehouse> WarehousesForEntity =>
        _warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private IReadOnlyList<StorageLocation> Locations => _locations.Values.SelectMany(x => x).ToList();

    private List<DeliveryRequest> ReturnableDeliveries =>
        _deliveries.Where(delivery => SalesPanelHelpers.IsReturnable(_returns, delivery)).ToList();

    private string OrderNumber(Guid orderId) => SalesPanelHelpers.OrderNumber(_orders, orderId);

    private string DeliveryNumber(Guid deliveryId) => SalesPanelHelpers.DeliveryNumber(_deliveries, deliveryId);

    private async Task HandleReturnRowKeyDown(KeyboardEventArgs e, SalesReturn salesReturn)
    {
        if (e.Key is " ")
        {
            await SelectReturnAsync(salesReturn);
        }
    }

    private List<(string Status, int Count)> ReturnStatusGroups =>
        _returns.GroupBy(r => r.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private List<SalesReturn> FilteredReturns
    {
        get
        {
            var scoped = _returnStatusFilter is { } status
                ? _returns.Where(r => r.Status == status)
                : _returns;
            var query = _returnFilter.Trim();
            return query.Length == 0
                ? scoped.ToList()
                : scoped.Where(r =>
                    r.ReturnNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || OrderNumber(r.SalesOrderId).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || DeliveryNumber(r.DeliveryRequestId).Contains(query, StringComparison.OrdinalIgnoreCase)
                    || r.Reason.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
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
            _actionProblem = null;
            _success = null;
            await LoadAsync();

            if (EntityId != entityId)
            {
                return;
            }
        }
    }

    private void ResetState()
    {
        _returns = [];
        _deliveries = [];
        _orders = [];
        _items = [];
        _partners = [];
        _warehouses = [];
        _locations.Clear();
        _returnStatusFilter = null;
        _selectedReturn = null;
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

        var returns = await Api.GetAllAsync<SalesReturn>($"sales-returns?legalEntityId={entityId}");
        var deliveries = await Api.GetAllAsync<DeliveryRequest>($"delivery-requests?legalEntityId={entityId}");
        var orders = await Api.GetAllAsync<SalesOrder>($"sales-orders?legalEntityId={entityId}");
        var items = await Api.GetAllAsync<Item>($"items?legalEntityId={entityId}");
        var partners = await Api.GetAllAsync<BusinessPartner>($"business-partners?legalEntityId={entityId}&customer=true");
        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!returns.Ok || returns.Value is null)
        {
            _pageProblem = returns.Problem;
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

        _returns = returns.Value.Where(x => x.LegalEntityId == entityId).ToList();
        _deliveries = deliveries.Value.Where(x => x.LegalEntityId == entityId).OrderByDescending(x => x.ShipDate).ToList();
        _orders = orders.Value.OrderByDescending(x => x.OrderDate).ToList();
        _items = items.Value;
        _partners = partners.Value;
        _warehouses = warehouses.Value;

        foreach (var warehouse in WarehousesForEntity)
        {
            await SalesPanelHelpers.EnsureLocationsAsync(Api, _locations, warehouse.Id);

            if (EntityId != entityId)
            {
                return;
            }
        }
    }

    private bool CanCancelReturn(SalesReturn salesReturn) =>
        CanReturn
        && (salesReturn.Status == "draft"
            || (salesReturn.Status == "authorized"
                && salesReturn.StockPostingId is null
                && salesReturn.CreditNoteId is null));

    private async Task CancelReturnAsync(SalesReturn salesReturn)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<SalesReturn>(
            $"sales-returns/{salesReturn.Id}/cancel",
            new { reason = UiText.T("Cancelled from the web console.") },
            idempotencyKey: $"web-return-cancel:{salesReturn.Id}:{salesReturn.Version}",
            ifMatch: salesReturn.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Sales return {0} cancelled.", result.Value.ReturnNumber);
        await LoadAsync();
        _selectedReturn = _returns.FirstOrDefault(x => x.Id == salesReturn.Id);
    }

    private async Task SelectReturnAsync(SalesReturn salesReturn)
    {
        if (_selectedReturn?.Id == salesReturn.Id)
        {
            _selectedReturn = null;
            return;
        }

        var result = await Api.GetAsync<SalesReturn>($"sales-returns/{salesReturn.Id}");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        var index = _returns.FindIndex(x => x.Id == salesReturn.Id);

        if (index >= 0)
        {
            _returns[index] = result.Value;
        }

        _selectedReturn = result.Value;
    }

    private async Task AuthorizeReturnAsync(SalesReturn salesReturn)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<SalesReturn>(
            $"sales-returns/{salesReturn.Id}/authorize",
            null,
            idempotencyKey: $"web-return-authorize:{salesReturn.Id}:{salesReturn.Version}",
            ifMatch: salesReturn.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Sales return {0} authorized.", result.Value.ReturnNumber);
        await LoadAsync();
        _selectedReturn = _returns.FirstOrDefault(x => x.Id == salesReturn.Id);
    }

    private async Task OnReturnCreatedAsync(SalesReturn salesReturn)
    {
        _actionProblem = null;
        _success = UiText.T("Sales return {0} created.", salesReturn.ReturnNumber);
        await LoadAsync();
        _selectedReturn = _returns.FirstOrDefault(x => x.Id == salesReturn.Id);
    }

}
