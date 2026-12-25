using Blazicons;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders;

public partial class ProductionOrderDetail
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = null!;

    [Parameter] public IReadOnlyList<ProductionOrder> Orders { get; set; } = [];

    [Parameter] public IReadOnlyList<ProductionDefinition> Definitions { get; set; } = [];

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<Facility> Facilities { get; set; } = [];

    [Parameter] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public IEnumerable<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public bool HasPrevious { get; set; }

    [Parameter] public bool HasNext { get; set; }

    [Parameter] public string? Position { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback OnPrevious { get; set; }

    [Parameter] public EventCallback OnNext { get; set; }

    [Parameter] public EventCallback<ProductionOrder> OnRelease { get; set; }

    [Parameter] public EventCallback<ProductionOrder> OnReport { get; set; }

    [Parameter] public EventCallback<string> OnChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Inject] private ApiClient Api { get; set; } = null!;

    [Inject] private SessionStore Session { get; set; } = null!;

    private string[] OrderProgressSteps => [UiText.T("Draft"), UiText.T("OrderStatus.Planned"), UiText.T("Released"), UiText.T("In Progress"), UiText.T("Completed"), UiText.T("Closed")];

    private bool _busy;
    private int _reportCount;
    private ApiProblem? _problem;
    private string? _notice;
    private bool _cancelling;
    private bool _holding;
    private bool _reworking;
    private bool _scheduling;
    private bool _returning;
    private bool _shortClosing;
    private string _shortCloseReason = "";
    private ProductionReport? _reversingReport;
    private int _scheduleRequest;
    private int _cancelRequest;
    private int _holdRequest;
    private int _reworkRequest;
    private int _returnRequest;
    private int _reverseRequest;

    private bool CanOrderManage => Session.HasPermission("manufacturing.order.manage");
    private bool CanConsumptionOverride => Session.HasPermission("manufacturing.consumption.override");
    private bool CanOrderPlan => Session.HasPermission("manufacturing.order.manage");
    private bool CanOrderRelease => Session.HasPermission("manufacturing.order.release");
    private bool CanOrderComplete => Session.HasPermission("manufacturing.order.complete");
    private bool CanOrderClose => Session.HasPermission("manufacturing.order.close");
    private bool CanOrderCancel => Session.HasPermission("manufacturing.order.cancel");
    private bool CanOrderCreate => Session.HasPermission("manufacturing.order.create");
    private bool CanMaterialRequest => Session.HasPermission("manufacturing.material.request");
    private bool CanReport => CanOrderManage
        && (Session.HasPermission("manufacturing.progress.record")
            || Session.HasPermission("manufacturing.consumption.record"));

    private void SetBusy(bool busy) => _busy = busy;

    private void ReportCountChanged(int count) => _reportCount = count;

    private void BeginSchedule()
    {
        _scheduleRequest++;
        _scheduling = true;
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _reversingReport = null;
        _returning = false;
        _shortClosing = false;
        _problem = null;
        _notice = null;
    }

    private void BeginCancel()
    {
        _cancelRequest++;
        _cancelling = true;
        _holding = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _shortClosing = false;
        _problem = null;
        _notice = null;
    }

    private void BeginHold()
    {
        _holdRequest++;
        _holding = true;
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _shortClosing = false;
        _problem = null;
        _notice = null;
    }

    private void BeginRework()
    {
        _reworkRequest++;
        _reworking = true;
        _holding = false;
        _cancelling = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _shortClosing = false;
        _problem = null;
        _notice = null;
    }

    private void BeginReturn()
    {
        _returnRequest++;
        _returning = true;
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _shortClosing = false;
        _problem = null;
        _notice = null;
    }

    private void BeginReverse(ProductionReport report)
    {
        _reverseRequest++;
        _reversingReport = report;
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _returning = false;
        _shortClosing = false;
        _problem = null;
        _notice = null;
    }

    private void CloseSchedule() => _scheduling = false;

    private void CloseCancel() => _cancelling = false;

    private void CloseHold() => _holding = false;

    private void CloseRework() => _reworking = false;

    private void CloseReturn() => _returning = false;

    private void CloseReverse() => _reversingReport = null;

    private void BeginShortClose()
    {
        _shortClosing = true;
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _shortCloseReason = "";
        _problem = null;
        _notice = null;
    }

    private void AbortShortClose()
    {
        if (_busy)
        {
            return;
        }

        _shortClosing = false;
        _shortCloseReason = "";
    }

    private bool CanReschedule =>
        Order.Status is "draft" or "planned" or "released"
        && _reportCount == 0
        && Order.Operations.All(operation =>
            operation.Status == "pending"
            && operation.StartedAt is null
            && operation.StartedQuantity.Amount == 0
            && operation.CompletedQuantity.Amount == 0
            && operation.RejectedQuantity.Amount == 0);

    private List<string> CompletionBlockers
    {
        get
        {
            var blockers = new List<string>();

            var incomplete = Order.Operations
                .Where(operation => operation.Status != "completed")
                .Select(operation => operation.Sequence)
                .ToList();

            if (incomplete.Count > 0)
            {
                blockers.Add(UiText.T("Operation {0} is not completed.", string.Join(", ", incomplete)));
            }

            if (Order.OutputQuantity.Amount <= 0)
            {
                blockers.Add(UiText.T("No output has been recorded into stock."));
            }

            var unconsumed = Order.MaterialRequirements
                .Where(requirement => requirement.ConsumedQuantity.Amount <= 0)
                .Select(requirement => requirement.LineNumber)
                .ToList();

            if (unconsumed.Count > 0)
            {
                blockers.Add(UiText.T("Material line {0} has no consumption recorded.", string.Join(", ", unconsumed)));
            }

            return blockers;
        }
    }

    private string CompletionPrompt => CompletionBlockers.Count > 0
        ? UiText.T("This order cannot complete yet: {0}", string.Join(" ", CompletionBlockers))
        : UiText.T("Complete {0}? Recorded output of {1} is posted and the order stops accepting reports.", Order.OrderNumber, Display.Quantity(Order.OutputQuantity));

    private string VarianceText => Order.VarianceValue is { } variance ? Display.Money(variance) : UiText.T("no variance");

    private async Task PlanOrderAsync()
    {
        _busy = true;
        _problem = null;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/plan",
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        await NotifyAsync(UiText.T("Production order {0} planned and ready to release.", result.Value.OrderNumber));
    }


    private async Task ShowProblemAsync(ApiProblem? problem)
    {
        var mapped = ManufacturingProblems.Humanize(problem);
        _problem = mapped;
        _notice = null;
        await OnProblem.InvokeAsync(mapped);
    }


    private async Task NotifyAsync(string notice)
    {
        _problem = null;
        _notice = notice;
        await OnChanged.InvokeAsync(notice);
    }


    private async Task ResumeOrderAsync()
    {
        _busy = true;
        _problem = null;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/resume",
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        await NotifyAsync(UiText.T("Production order {0} resumed in progress.", result.Value.OrderNumber));
    }

    private async Task CompleteOrderAsync()
    {
        _busy = true;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/complete",
            new { },
            idempotencyKey: NewKey("production_complete"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        await NotifyAsync(UiText.T("Production order {0} completed.", result.Value.OrderNumber));
    }


    private async Task CloseOrderAsync()
    {
        _busy = true;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/close",
            new { },
            idempotencyKey: NewKey("production_close"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        var variance = result.Value.VarianceValue is { } amount ? Display.Money(amount) : UiText.T("None");
        await NotifyAsync(UiText.T("Production order {0} closed with variance {1}.", result.Value.OrderNumber, variance));
    }

    private async Task ShortCloseOrderAsync()
    {
        if (string.IsNullOrWhiteSpace(_shortCloseReason))
        {
            await ShowProblemAsync(new ApiProblem(
                "WEB_FIELD_REQUIRED",
                UiText.T("Enter a short-close reason."),
                400,
                new Dictionary<string, string> { ["reason"] = UiText.T("Required.") }));
            return;
        }

        _busy = true;
        _problem = null;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/short-close",
            new { reason = _shortCloseReason.Trim() },
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _shortClosing = false;
        _shortCloseReason = "";
        await NotifyAsync(UiText.T("Production order {0} short-closed.", result.Value.OrderNumber));
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string FacilityCode(Guid facilityId) =>
        Facilities.FirstOrDefault(x => x.Id == facilityId)?.Code ?? ShortId(facilityId);

    private string WorkCenterLabel(Guid workCenterId) =>
        WorkCenters.FirstOrDefault(x => x.Id == workCenterId)?.Code ?? ShortId(workCenterId);

    private IReadOnlyList<DocumentFlow.Step> OrderFlow(ProductionOrder order)
    {
        var steps = new List<DocumentFlow.Step>();
        var definition = Definitions.FirstOrDefault(x => x.Id == order.DefinitionId);

        steps.Add(new(UiText.T("Definition"), definition?.Code ?? ShortId(order.DefinitionId), Lucide.Layers, Href: "/manufacturing/definitions"));

        if (order.ParentProductionOrderId is { } parentId)
        {
            var parent = Orders.FirstOrDefault(x => x.Id == parentId);
            steps.Add(parent is null
                ? new(UiText.T("Parent order"), ShortId(parentId), Lucide.Factory, Muted: true)
                : new(UiText.T("Parent order"), parent.OrderNumber, Lucide.Factory, parent.Status,
                    $"/manufacturing/orders?entity={order.LegalEntityId}&order={parentId}"));
        }

        steps.Add(new(UiText.T("Production order"), order.OrderNumber, Lucide.Factory, Current: true));

        var issued = order.MaterialRequirements.Sum(requirement => requirement.IssuedQuantity.Amount);
        steps.Add(issued > 0
            ? new(UiText.T("Material issue"), UiText.T("Stock.Issued"), Lucide.Package, Href: "/stock/ledger")
            : new(UiText.T("Material issue"), UiText.T("Pending"), Lucide.Package, Muted: true));

        steps.Add(order.OutputQuantity.Amount > 0
            ? new(UiText.T("Output"), Display.Quantity(order.OutputQuantity), Lucide.Warehouse, Href: "/stock/balances")
            : new(UiText.T("Output"), UiText.T("Pending"), Lucide.Warehouse, Muted: true));

        steps.Add(new(UiText.T("Quality"), UiText.T("Inspections"), Lucide.CircleCheck, Href: $"/quality/inspections?entity={order.LegalEntityId}"));

        return steps;
    }

    private static int OrderProgressIndex(string status) =>
        status switch
        {
            "draft" => 0,
            "planned" => 1,
            "released" => 2,
            "in_progress" or "on_hold" => 3,
            "completed" => 4,
            "closed" => 5,
            _ => -1
        };

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";
}
