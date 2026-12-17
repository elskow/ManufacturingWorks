using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.MaterialPlanning;

public partial class MaterialPlanningPanel
{
    [Parameter] public Guid? EntityId { get; set; }

    [Parameter] public bool Active { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _loading;
    private bool _busy;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;
    private List<Item> _items = [];
    private List<ProductionOrder> _orders = [];
    private MaterialPlan? _lastPlan;
    private Guid? _loadedEntityId;

    private string _planningRunKey = $"web-{DateTime.UtcNow:yyyyMMddHHmmss}";
    private string _planningStart = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
    private string _planningEnd = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(90)).ToString("yyyy-MM-dd");
    private List<DemandLineDraft> _demandLines = [new()];
    private string? _planningKey;

    private bool _canOrderManage => Session.HasPermission("manufacturing.order.manage");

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
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _loading = true;
        _pageProblem = null;
        _items = [];
        _orders = [];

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
            _pageProblem = items.Problem;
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
            _pageProblem = orders.Problem;
            _loading = false;
            return;
        }

        _items = items.Value;
        _orders = orders.Value;
        _loading = false;
    }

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

        if (!DateOnly.TryParse(_planningStart, CultureInfo.InvariantCulture, out _)
            || !DateOnly.TryParse(_planningEnd, CultureInfo.InvariantCulture, out _))
        {
            _actionProblem = Missing("horizon", "Enter horizon dates as yyyy-MM-dd.");
            return;
        }

        var demand = new List<object>();

        foreach (var line in _demandLines)
        {
            if (line.ItemId is not { } itemId)
            {
                _actionProblem = Missing("demand.itemId", "Choose an item on every demand line.");
                return;
            }

            if (!TryQuantity(line.Quantity, out var quantity))
            {
                _actionProblem = Missing("demand.quantity", "Enter a quantity greater than zero on every demand line.");
                return;
            }

            if (!DateOnly.TryParse(line.NeedDate, CultureInfo.InvariantCulture, out _))
            {
                _actionProblem = Missing("demand.needDate", "Enter a need date on every demand line.");
                return;
            }

            var item = _items.FirstOrDefault(x => x.Id == itemId);

            if (item is null)
            {
                _actionProblem = Missing("demand.itemId", "A demand item is no longer in this list.");
                return;
            }

            demand.Add(new
            {
                itemId,
                quantity = new { value = quantity, uom = item.BaseUom },
                needDate = line.NeedDate,
                sourceReference = NullIfEmpty(line.SourceReference),
            });
        }

        _busy = true;
        _planningKey ??= NewKey("material_plan");

        var result = await Api.PostAsync<MaterialPlan>(
            "material-plans",
            new
            {
                legalEntityId = entityId,
                runKey = _planningRunKey.Trim(),
                horizonStart = _planningStart,
                horizonEnd = _planningEnd,
                demand,
            },
            idempotencyKey: _planningKey);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = $"Material plan completed with {result.Value.PurchaseSuggestionCount} purchase suggestions.";
        _lastPlan = result.Value;
        _planningKey = null;
        _planningRunKey = $"web-{DateTime.UtcNow:yyyyMMddHHmmss}";
    }

    private List<MaterialPlanLine> PlanLines(string action) =>
        _lastPlan?.Lines.Where(x => x.Action == action).ToList() ?? [];

    private string ItemLabel(Guid itemId)
    {
        var item = _items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string OrderNumber(Guid? orderId) =>
        _orders.FirstOrDefault(x => x.Id == orderId)?.OrderNumber ?? ShortId(orderId);

    private static string ShortId(Guid? id) =>
        id is null ? "None" : id.Value.ToString()[..8];

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });

    private sealed class DemandLineDraft
    {
        public Guid? ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string NeedDate { get; set; } = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)).ToString("yyyy-MM-dd");

        public string SourceReference { get; set; } = "";
    }
}
