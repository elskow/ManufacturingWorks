using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders;

public partial class ManufacturingOrdersPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Parameter] public Guid? OrderId { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool _loading;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<Item> _items = [];
    private List<Facility> _facilities = [];
    private List<ProductionDefinition> _definitions = [];
    private List<WorkCenter> _workCenters = [];
    private List<ProductionOrder> _orders = [];
    private List<Warehouse> _warehouses = [];

    private string _orderFilter = "";
    private string? _orderStatusFilter;
    private string _orderSort = "finish";
    private bool _orderSortDescending;

    private ProductionOrder? _selectedOrder;
    private ProductionOrder? _reportOrder;
    private Guid? _appliedOrderPreselect;
    private Guid? _loadedEntityId;
    private bool _referenceLoaded;

    private bool CanOrderManage => Session.HasPermission("manufacturing.order.manage");
    private bool CanOrderCreate => Session.HasPermission("manufacturing.order.create");
    private bool CanOrderRelease => Session.HasPermission("manufacturing.order.release");
    private bool CanReport => CanOrderManage
        && (Session.HasPermission("manufacturing.progress.record")
            || Session.HasPermission("manufacturing.consumption.record"));

    private IEnumerable<Facility> FacilitiesForEntity =>
        _facilities.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private IEnumerable<Warehouse> WarehousesForEntity =>
        _warehouses.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    private List<(string Status, int Count)> OrderStatusGroups =>
        _orders.GroupBy(order => order.Status)
            .Select(group => (Status: group.Key, Count: group.Count()))
            .ToList();

    private static bool IsOverdue(ProductionOrder order) =>
        order.Status is "released" or "in_progress"
        && order.PlannedFinish < DateOnly.FromDateTime(DateTime.UtcNow);

    private List<ProductionOrder> FilteredOrders
    {
        get
        {
            var scoped = _orderStatusFilter is { } status
                ? _orders.Where(order => order.Status == status)
                : _orders;
            var query = _orderFilter.Trim();
            var orders = query.Length == 0
                ? scoped
                : scoped.Where(order => MatchesOrder(order, query));
            return SortOrders(orders);
        }
    }

    private string CostCurrency =>
        _orders.Select(order => order.CostFacts?.MaterialValue.Currency)
            .FirstOrDefault(currency => !string.IsNullOrWhiteSpace(currency)) ?? "";

    private IReadOnlyList<DistributionBar.Segment> CostComposition
    {
        get
        {
            decimal material = 0, labor = 0, machine = 0, overhead = 0;
            foreach (var order in _orders)
            {
                if (order.CostFacts is not { } facts)
                {
                    continue;
                }

                material += facts.MaterialValue.AmountValue;
                labor += facts.LaborValue.AmountValue;
                machine += facts.MachineValue.AmountValue;
                overhead += facts.OverheadValue.AmountValue;
            }

            return
            [
                new(UiText.T("Material"), material, "accent"),
                new(UiText.T("Labor"), labor, "ok"),
                new(UiText.T("Machine"), machine, "warn"),
                new(UiText.T("Overhead"), overhead, "muted")
            ];
        }
    }

    private int SelectedOrderIndex =>
        _selectedOrder is null ? -1 : FilteredOrders.FindIndex(order => order.Id == _selectedOrder.Id);

    private string OrderPosition =>
        SelectedOrderIndex is var index && index >= 0
            ? $"{index + 1} / {FilteredOrders.Count}"
            : "";

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId != _loadedEntityId)
        {
            _loadedEntityId = EntityId;
            _appliedOrderPreselect = null;
            _selectedOrder = null;
            _reportOrder = null;
            _orderStatusFilter = null;
            _actionProblem = null;
            _success = null;
            await LoadAsync(true);
        }

        ApplyOrderPreselect();
    }

    private async Task LoadAsync(bool showLoading)
    {
        if (showLoading)
        {
            _loading = true;
        }

        _pageProblem = null;

        if (EntityId is not { } entityId)
        {
            _definitions = [];
            _workCenters = [];
            _orders = [];
            _warehouses = [];
            _loading = false;
            return;
        }

        if (!_referenceLoaded)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (EntityId != entityId)
            {
                return;
            }

            if (!items.Ok || items.Value is null)
            {
                _pageProblem = ManufacturingProblems.Humanize(items.Problem);
                _loading = false;
                return;
            }

            var facilities = await Api.GetAllAsync<Facility>("facilities");

            if (EntityId != entityId)
            {
                return;
            }

            if (!facilities.Ok || facilities.Value is null)
            {
                _pageProblem = ManufacturingProblems.Humanize(facilities.Problem);
                _loading = false;
                return;
            }

            _items = items.Value;
            _facilities = facilities.Value;
            _referenceLoaded = true;
        }

        var definitions = await Api.GetAllAsync<ProductionDefinition>($"production-definitions?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!definitions.Ok || definitions.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(definitions.Problem);
            _loading = false;
            return;
        }

        var centers = await Api.GetAllAsync<WorkCenter>($"work-centers?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!centers.Ok || centers.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(centers.Problem);
            _loading = false;
            return;
        }

        var orders = await Api.GetAllAsync<ProductionOrder>($"production-orders?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!orders.Ok || orders.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(orders.Problem);
            _loading = false;
            return;
        }

        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");

        if (EntityId != entityId)
        {
            return;
        }

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(warehouses.Problem);
            _loading = false;
            return;
        }

        _definitions = definitions.Value;
        _workCenters = centers.Value;
        _orders = orders.Value.OrderByDescending(x => x.CreatedAt).ToList();
        _warehouses = warehouses.Value;
        _loading = false;
    }

    private void ApplyOrderPreselect()
    {
        if (!Active
            || OrderId is not { } orderId
            || _appliedOrderPreselect == orderId
            || _orders.Count == 0)
        {
            return;
        }

        var order = _orders.FirstOrDefault(x => x.Id == orderId);

        if (order is null)
        {
            return;
        }

        _appliedOrderPreselect = orderId;
        _selectedOrder = order;
    }

    private void SelectOrderAsync(ProductionOrder order) =>
        _selectedOrder = _selectedOrder?.Id == order.Id ? null : order;

    private void StartReportAsync(ProductionOrder order)
    {
        _selectedOrder = null;
        _reportOrder = order;
    }

    private void CancelReport() => _reportOrder = null;

    private async Task ReportRecordedAsync(string success)
    {
        var orderId = _reportOrder?.Id;
        _reportOrder = null;
        _actionProblem = null;
        _success = success;
        await LoadAsync(false);
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == orderId);
    }

    private async Task PlanOrderAsync(ProductionOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{order.Id}/plan",
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Production order {0} planned.", result.Value.OrderNumber);
        await LoadAsync(false);
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task ReleaseOrderAsync(ProductionOrder order)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{order.Id}/release",
            idempotencyKey: NewKey("production_release"),
            ifMatch: order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Production order {0} released with material reservations.", result.Value.OrderNumber);
        await LoadAsync(false);
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private async Task OrderChangedAsync(string success)
    {
        _actionProblem = null;
        _success = success;
        await LoadAsync(false);
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == _selectedOrder?.Id);
    }

    private void ShowProblem(ApiProblem? problem)
    {
        _actionProblem = ManufacturingProblems.Humanize(problem);
        _success = null;
    }

    private async Task OrderCreatedAsync(ProductionOrder order)
    {
        _actionProblem = null;
        _success = UiText.T("Production order {0} created.", order.OrderNumber);
        await LoadAsync(false);
        _selectedOrder = _orders.FirstOrDefault(x => x.Id == order.Id);
    }

    private void SortOrdersBy(string field)
    {
        if (_orderSort == field)
        {
            _orderSortDescending = !_orderSortDescending;
        }
        else
        {
            _orderSort = field;
            _orderSortDescending = field is "planned" or "output" or "start" or "finish";
        }
    }

    private List<ProductionOrder> SortOrders(IEnumerable<ProductionOrder> orders)
    {
        Func<ProductionOrder, IComparable> key = _orderSort switch
        {
            "item" => order => ItemLabel(order.OutputItemId),
            "planned" => order => order.PlannedQuantity.Amount,
            "output" => order => order.OutputQuantity.Amount,
            "status" => order => order.Status,
            "start" => order => order.PlannedStart,
            "finish" => order => order.PlannedFinish,
            "revision" => order => order.RevisionCode,
            _ => order => order.OrderNumber
        };

        return _orderSortDescending
            ? orders.OrderByDescending(key).ToList()
            : orders.OrderBy(key).ToList();
    }

    private void StepOrderAsync(int delta)
    {
        var orders = FilteredOrders;
        var index = SelectedOrderIndex;

        if (index < 0)
        {
            return;
        }

        var next = Math.Clamp(index + delta, 0, orders.Count - 1);

        if (next != index)
        {
            _selectedOrder = orders[next];
        }
    }

    private bool MatchesOrder(ProductionOrder order, string query) =>
        order.OrderNumber.Contains(query, StringComparison.OrdinalIgnoreCase)
        || ItemLabel(order.OutputItemId).Contains(query, StringComparison.OrdinalIgnoreCase)
        || Display.Label(order.Status).Contains(query, StringComparison.OrdinalIgnoreCase)
        || order.PlannedStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || order.PlannedFinish.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture).Contains(query, StringComparison.OrdinalIgnoreCase)
        || order.RevisionCode.Contains(query, StringComparison.OrdinalIgnoreCase);

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

}
