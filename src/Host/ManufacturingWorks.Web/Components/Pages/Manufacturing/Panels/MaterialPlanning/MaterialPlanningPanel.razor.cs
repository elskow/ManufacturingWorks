using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.MaterialPlanning;

public partial class MaterialPlanningPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private bool _loading;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<ProductionOrder> _orders = [];
    private List<MaterialPlan> _plans = [];
    private List<Department> _departments = [];
    private List<PurchaseRequisition> _requisitions = [];
    private MaterialPlan? _lastPlan;
    private Guid? _selectedPlanId;
    private Guid? _loadedEntityId;
    private MaterialPlanLine? _requisitionLine;
    private Guid? _requisitionDepartmentId;
    private string _requisitionRequiredDate = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private ApiProblem? _requisitionProblem;
    private bool _requisitionBusy;

    private string _planningRunKey = NewRunKey();
    private string _planningStart = "";
    private string _planningEnd = "";
    private List<DemandLineDraft> _demandLines = [new()];

    private List<SupplyLineDraft> _supplyLines = [];
    private string? _planningKey;
    private Guid? _plannedOrderBusyId;
    private bool _suggestionBusy;

    private bool CanPlanningRun => Session.HasPermission("manufacturing.planning.run");

    private bool CanRequisitionManage => Session.HasPermission("procurement.requisition.manage");
    private bool CanRequisitionRead => Session.HasPermission("procurement.read");

    private IEnumerable<Department> DepartmentsForEntity =>
        _departments.Where(x => x.LegalEntityId == EntityId && x.Status == "active").OrderBy(x => x.Code, StringComparer.Ordinal);

    protected override async Task OnParametersSetAsync()
    {
        if (EntityId == _loadedEntityId)
        {
            return;
        }

        _loadedEntityId = EntityId;
        _actionProblem = null;
        _success = null;
        _lastPlan = null;
        _selectedPlanId = null;
        _plans = [];
        _requisitions = [];
        _departments = [];
        _requisitionLine = null;
        _requisitionProblem = null;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;
        _items = [];
        _orders = [];
        _plans = [];
        _departments = [];
        _requisitions = [];

        if (EntityId is not { } entityId)
        {
            _loading = false;
            return;
        }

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

        var plans = await Api.GetAllAsync<MaterialPlan>($"material-plans?legalEntityId={entityId}");

        if (EntityId != entityId)
        {
            return;
        }

        if (!plans.Ok || plans.Value is null)
        {
            _pageProblem = ManufacturingProblems.Humanize(plans.Problem);
            _loading = false;
            return;
        }

        _items = items.Value;
        _orders = orders.Value;
        _plans = plans.Value.OrderByDescending(plan => plan.StartedAt).ToList();

        await LoadPlanningReferencesAsync(entityId);

        _loading = false;

        if (_plans.Count > 0)
        {
            await OpenPlanAsync(_plans[0].Id);
        }
    }

    private async Task LoadPlanningReferencesAsync(Guid entityId)
    {
        var departments = await Api.GetAllAsync<Department>("departments");

        if (EntityId == entityId && departments.Ok && departments.Value is not null)
        {
            _departments = departments.Value;
        }

        if (!CanRequisitionRead)
        {
            return;
        }

        var requisitions = await Api.GetAllAsync<PurchaseRequisition>($"purchase-requisitions?legalEntityId={entityId}");

        if (EntityId == entityId && requisitions.Ok && requisitions.Value is not null)
        {
            _requisitions = requisitions.Value;
        }
    }

    private async Task RefreshOrdersAsync()
    {
        if (EntityId is not { } entityId)
        {
            return;
        }

        var orders = await Api.GetAllAsync<ProductionOrder>($"production-orders?legalEntityId={entityId}");

        if (EntityId == entityId && orders.Ok && orders.Value is not null)
        {
            _orders = orders.Value;
        }
    }

    private async Task LoadSelectedPlanAsync()
    {
        if (_selectedPlanId is { } planId)
        {
            await OpenPlanAsync(planId);
        }
    }

    private async Task OpenPlanAsync(Guid planId)
    {
        _actionProblem = null;
        _lastPlan = null;
        _requisitionLine = null;
        _requisitionProblem = null;
        _success = null;
        _selectedPlanId = planId;

        var result = await Api.GetAsync<MaterialPlan>($"material-plans/{planId}");

        if (_selectedPlanId != planId)
        {
            return;
        }

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _lastPlan = result.Value;
    }

    private void AddSupplyLine() => _supplyLines.Add(new SupplyLineDraft());

    private void RemoveSupplyLine(SupplyLineDraft line) => _supplyLines.Remove(line);

    private void AddDemandLine() => _demandLines.Add(new DemandLineDraft());

    private void RemoveDemandLine(DemandLineDraft line)
    {
        if (line is null)
        {
            return;
        }

        _demandLines.Remove(line);
    }

    private async Task RunPlanningAsync()
    {
        _actionProblem = null;
        _success = null;

        if (EntityId is not { } entityId)
        {
            return;
        }

        var hasStart = !string.IsNullOrWhiteSpace(_planningStart);
        var hasEnd = !string.IsNullOrWhiteSpace(_planningEnd);

        if (hasStart != hasEnd
            || (hasStart && (!DateOnly.TryParse(_planningStart, CultureInfo.InvariantCulture, out var parsedStart)
                || !DateOnly.TryParse(_planningEnd, CultureInfo.InvariantCulture, out var parsedEnd)
                || parsedEnd < parsedStart)))
        {
            _actionProblem = Missing("horizon", UiText.T("Enter both horizon dates as yyyy-MM-dd with the end on or after the start, or leave both blank for the default 90 days."));
            return;
        }

        var demand = new List<object>();

        foreach (var line in _demandLines)
        {
            if (line.ItemId is not { } itemId)
            {
                _actionProblem = Missing("demand.itemId", UiText.T("Choose an item on every demand line."));
                return;
            }

            if (!TryQuantity(line.Quantity, out var quantity))
            {
                _actionProblem = Missing("demand.quantity", UiText.T("Enter a quantity greater than zero on every demand line."));
                return;
            }

            if (!DateOnly.TryParse(line.NeedDate, CultureInfo.InvariantCulture, out _))
            {
                _actionProblem = Missing("demand.needDate", UiText.T("Enter a need date on every demand line."));
                return;
            }

            var item = _items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _actionProblem = Missing("demand.itemId", UiText.T("A demand item is no longer in this list."));
                return;
            }

            demand.Add(new
            {
                itemId,
                quantity = new { value = quantity, uom = item.BaseUom },
                needDate = line.NeedDate,
                sourceReference = NullIfEmpty(line.SourceReference)
            });
        }

        var supply = new List<object>();

        foreach (var line in _supplyLines)
        {
            if (line.ItemId is null && string.IsNullOrWhiteSpace(line.Quantity) && string.IsNullOrWhiteSpace(line.SourceReference))
            {
                continue;
            }

            if (line.ItemId is not { } supplyItemId)
            {
                _actionProblem = Missing("supply.itemId", UiText.T("Choose an item on every supply line."));
                return;
            }

            if (!TryQuantity(line.Quantity, out var supplyQuantity))
            {
                _actionProblem = Missing("supply.quantity", UiText.T("Enter a quantity greater than zero on every supply line."));
                return;
            }

            if (!DateOnly.TryParse(line.DueDate, CultureInfo.InvariantCulture, out _))
            {
                _actionProblem = Missing("supply.dueDate", UiText.T("Enter a due date on every supply line."));
                return;
            }

            var supplyItem = _items.FirstOrDefault(x => x.Id == supplyItemId);

            if (supplyItem is null)
            {
                _actionProblem = Missing("supply.itemId", UiText.T("A supply item is no longer in this list."));
                return;
            }

            supply.Add(new
            {
                itemId = supplyItemId,
                quantity = new { value = supplyQuantity, uom = supplyItem.BaseUom },
                dueDate = line.DueDate,
                sourceReference = NullIfEmpty(line.SourceReference)
            });
        }

        _busy = true;
        _planningKey ??= NewKey("material_plan");

        var body = new Dictionary<string, object?>
        {
            ["legalEntityId"] = entityId,
            ["runKey"] = _planningRunKey.Trim(),
            ["demand"] = demand
        };

        if (supply.Count > 0)
        {
            body["supply"] = supply;
        }

        if (hasStart)
        {
            body["horizonStart"] = _planningStart;
            body["horizonEnd"] = _planningEnd;
        }

        var result = await Api.PostAsync<MaterialPlan>(
            "material-plans",
            body,
            idempotencyKey: _planningKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Material plan completed with {0} purchase suggestions.", result.Value.PurchaseSuggestionCount);
        _lastPlan = result.Value;
        _selectedPlanId = result.Value.Id;
        _plans = _plans
            .Where(plan => plan.Id != result.Value.Id)
            .Prepend(result.Value)
            .OrderByDescending(plan => plan.StartedAt)
            .ToList();
        _planningKey = null;
        _planningRunKey = NewRunKey();
        _requisitionLine = null;
        _requisitionProblem = null;
        await RefreshOrdersAsync();
        await LoadPlanningReferencesAsync(entityId);
    }

    private List<MaterialPlanLine> PlanLines(string action) =>
        _lastPlan?.Lines.Where(x => x.Action == action).ToList() ?? [];

    private async Task ConfirmPlannedOrderAsync(PlannedOrder order)
    {
        if (_lastPlan is not { } plan)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _plannedOrderBusyId = order.Id;

        var result = await Api.PostAsync<PlannedOrder>(
            $"material-plans/{plan.Id}/planned-orders/{order.Id}/confirm",
            ifMatch: order.Version);

        _plannedOrderBusyId = null;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = result.Value.ProductionOrderId is { } productionOrderId
            ? UiText.T("Planned order confirmed as production order {0}.", OrderNumber(productionOrderId))
            : UiText.T("Planned order confirmed.");
        await ReloadPlanAsync(plan.Id);
        await RefreshOrdersAsync();
    }

    private async Task IgnorePlannedOrderAsync(PlannedOrder order)
    {
        if (_lastPlan is not { } plan)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _plannedOrderBusyId = order.Id;

        var result = await Api.PostAsync<PlannedOrder>(
            $"material-plans/{plan.Id}/planned-orders/{order.Id}/ignore",
            ifMatch: order.Version);

        _plannedOrderBusyId = null;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Planned order ignored.");
        await ReloadPlanAsync(plan.Id);
    }

    private async Task RetrySuggestionsAsync()
    {
        if (_lastPlan is not { } plan)
        {
            return;
        }

        _actionProblem = null;
        _success = null;
        _suggestionBusy = true;

        var result = await Api.PostAsync<MaterialPlan>($"material-plans/{plan.Id}/purchase-suggestions");

        _suggestionBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _success = UiText.T("Purchase suggestions retried: {0}.", result.Value.PurchaseSuggestionStatus);
        await ReloadPlanAsync(plan.Id);
    }

    private async Task ReloadPlanAsync(Guid planId)
    {
        var result = await Api.GetAsync<MaterialPlan>($"material-plans/{planId}");

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _lastPlan = result.Value;
        _plans = _plans
            .Select(existing => existing.Id == result.Value.Id ? result.Value : existing)
            .OrderByDescending(existing => existing.StartedAt)
            .ToList();
    }

    private void BeginRequisition(MaterialPlanLine line)
    {
        _requisitionLine = line;
        _requisitionDepartmentId = DepartmentsForEntity.FirstOrDefault()?.Id;
        _requisitionRequiredDate = line.NeedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _requisitionProblem = null;
        _success = null;
    }

    private void CancelRequisition()
    {
        _requisitionLine = null;
        _requisitionProblem = null;
    }

    private async Task CreateRequisitionAsync()
    {
        if (EntityId is not { } entityId || _lastPlan is not { } plan || _requisitionLine is not { } line)
        {
            return;
        }

        _requisitionProblem = null;

        if (_requisitionDepartmentId is not { } departmentId)
        {
            _requisitionProblem = Missing("departmentId", UiText.T("Choose the requesting department."));
            return;
        }

        if (!DateOnly.TryParse(_requisitionRequiredDate, CultureInfo.InvariantCulture, out _))
        {
            _requisitionProblem = Missing("requiredDate", UiText.T("Enter a required date as yyyy-MM-dd."));
            return;
        }

        var peg = PegKey(plan, line);

        _requisitionBusy = true;

        var result = await Api.PostAsync<PurchaseRequisition>(
            "purchase-requisitions",
            new
            {
                legalEntityId = entityId,
                departmentId,
                requiredDate = _requisitionRequiredDate,
                peggedDemandRef = peg,
                lines = new[]
                {
                    new
                    {
                        itemId = line.ItemId,
                        quantity = new
                        {
                            value = line.NetRequirement.Amount.ToString("0.######", CultureInfo.InvariantCulture),
                            uom = line.NetRequirement.Uom
                        },
                        needDate = line.NeedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        peggedDemandRef = peg
                    }
                }
            },
            idempotencyKey: NewKey("purchase_requisition"));

        _requisitionBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _requisitionProblem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _requisitions = _requisitions
            .Where(requisition => requisition.Id != result.Value.Id)
            .Prepend(result.Value)
            .ToList();
        _requisitionLine = null;
        _success = UiText.T("Requisition {0} created for {1}.", result.Value.DocumentNumber, ItemLabel(line.ItemId));
    }

    private PurchaseRequisition? RequisitionFor(MaterialPlan plan, MaterialPlanLine line)
    {
        var peg = PegKey(plan, line);
        return _requisitions.FirstOrDefault(requisition =>
            string.Equals(requisition.PeggedDemandRef, peg, StringComparison.Ordinal)
            || requisition.Lines.Any(requisitionLine => string.Equals(requisitionLine.PeggedDemandRef, peg, StringComparison.Ordinal)));
    }

    private static string PegKey(MaterialPlan plan, MaterialPlanLine line) =>
        $"MRP:{plan.RunKey}:{line.ItemId:N}:{line.BucketStart:yyyyMMdd}";

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string OrderNumber(Guid? orderId) =>
        _orders.FirstOrDefault(x => x.Id == orderId)?.OrderNumber ?? ShortId(orderId);

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string NewRunKey() =>
        $"web-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class DemandLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string NeedDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public string SourceReference { get; set; } = "";
    }

    private sealed class SupplyLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string DueDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public string SourceReference { get; set; } = "";
    }
}
