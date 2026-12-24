using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders.ProductionDetail;

public partial class LifecycleDialogsPanel
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public bool SchedulingOpen { get; set; }

    [Parameter] public bool CancellingOpen { get; set; }

    [Parameter] public bool HoldingOpen { get; set; }

    [Parameter] public bool ReworkingOpen { get; set; }

    [Parameter] public int SchedulingRequest { get; set; }

    [Parameter] public int CancellingRequest { get; set; }

    [Parameter] public int HoldingRequest { get; set; }

    [Parameter] public int ReworkingRequest { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback<string> OnChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Parameter] public EventCallback ScheduleClosed { get; set; }

    [Parameter] public EventCallback CancelClosed { get; set; }

    [Parameter] public EventCallback HoldClosed { get; set; }

    [Parameter] public EventCallback ReworkClosed { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private string _cancelReason = "";
    private string _holdReason = "";
    private string _reworkQuantity = "";
    private Guid? _reworkLotId;
    private List<LotView> _reworkLots = [];
    private HashSet<int> _reworkOperationSequences = [];
    private string _scheduleStart = "";
    private string _scheduleFinish = "";
    private bool _scheduleBusy;
    private int _scheduleRequestSeen = -1;
    private int _cancelRequestSeen = -1;
    private int _holdRequestSeen = -1;
    private int _reworkRequestSeen = -1;

    protected override async Task OnParametersSetAsync()
    {
        if (SchedulingOpen && SchedulingRequest != _scheduleRequestSeen)
        {
            _scheduleRequestSeen = SchedulingRequest;
            _scheduleStart = Order.PlannedStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            _scheduleFinish = Order.PlannedFinish.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (CancellingOpen && CancellingRequest != _cancelRequestSeen)
        {
            _cancelRequestSeen = CancellingRequest;
            _cancelReason = "";
        }

        if (HoldingOpen && HoldingRequest != _holdRequestSeen)
        {
            _holdRequestSeen = HoldingRequest;
            _holdReason = "";
        }

        if (ReworkingOpen && ReworkingRequest != _reworkRequestSeen)
        {
            _reworkRequestSeen = ReworkingRequest;
            await InitializeReworkAsync();
        }
    }

    private async Task InitializeReworkAsync()
    {
        _reworkQuantity = Order.OutputQuantity.Amount.ToString("0.######", CultureInfo.InvariantCulture);
        _reworkLots = await Api.GetLotsAsync(Order.OutputItemId);
        _reworkLotId = Order.OutputLotId ?? _reworkLots.FirstOrDefault()?.Id;
        _reworkOperationSequences = Order.Operations.Select(operation => operation.Sequence).ToHashSet();
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task AbortScheduleAsync()
    {
        _scheduleStart = "";
        _scheduleFinish = "";
        await ScheduleClosed.InvokeAsync();
    }

    private async Task AbortCancelAsync()
    {
        _cancelReason = "";
        await CancelClosed.InvokeAsync();
    }

    private async Task AbortHoldAsync()
    {
        _holdReason = "";
        await HoldClosed.InvokeAsync();
    }

    private async Task AbortReworkAsync()
    {
        _reworkQuantity = "";
        _reworkLotId = null;
        _reworkLots = [];
        _reworkOperationSequences = [];
        await ReworkClosed.InvokeAsync();
    }

    private async Task HoldOrderAsync()
    {
        await OnProblem.InvokeAsync(null);
        await SetBusyAsync(true);

        var reason = string.IsNullOrWhiteSpace(_holdReason) ? null : _holdReason.Trim();
        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/hold",
            new { reason },
            ifMatch: Order.Version);

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        await HoldClosed.InvokeAsync();
        _holdReason = "";
        await OnChanged.InvokeAsync(UiText.T("Production order {0} placed on hold.", result.Value.OrderNumber));
    }

    private async Task SaveScheduleAsync()
    {
        if (!DateOnly.TryParseExact(_scheduleStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plannedStart)
            || !DateOnly.TryParseExact(_scheduleFinish, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plannedFinish))
        {
            await OnProblem.InvokeAsync(Missing("plannedStart", UiText.T("Choose both a planned start and planned finish date.")));
            return;
        }

        if (plannedFinish < plannedStart)
        {
            await OnProblem.InvokeAsync(Missing("plannedFinish", UiText.T("Planned finish must be on or after planned start.")));
            return;
        }

        _scheduleBusy = true;
        await OnProblem.InvokeAsync(null);

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/reschedule",
            new
            {
                plannedStart = plannedStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                plannedFinish = plannedFinish.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            },
            ifMatch: Order.Version);

        _scheduleBusy = false;

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        await ScheduleClosed.InvokeAsync();
        await OnChanged.InvokeAsync(UiText.T("Production order {0} rescheduled to {1} – {2}.", result.Value.OrderNumber, result.Value.PlannedStart.ToString("yyyy-MM-dd"), result.Value.PlannedFinish.ToString("yyyy-MM-dd")));
    }

    private void ToggleReworkOperation(int sequence, bool selected)
    {
        if (selected)
        {
            _reworkOperationSequences.Add(sequence);
        }
        else
        {
            _reworkOperationSequences.Remove(sequence);
        }
    }

    private async Task CreateReworkAsync()
    {
        var parentLotId = _reworkLotId ?? Order.OutputLotId;

        if (parentLotId is not { } lotId)
        {
            await OnProblem.InvokeAsync(new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Choose the parent output lot to rework."), 400, new Dictionary<string, string> { ["parentLotId"] = UiText.T("Required.") }));
            return;
        }

        if (!decimal.TryParse(_reworkQuantity.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            await OnProblem.InvokeAsync(new ApiProblem("WEB_FIELD_REQUIRED", UiText.T("Enter the quantity to rework."), 400, new Dictionary<string, string> { ["reworkQuantity"] = UiText.T("A positive quantity.") }));
            return;
        }

        if (Order.Operations.Count > 0 && _reworkOperationSequences.Count == 0)
        {
            await OnProblem.InvokeAsync(Missing("operationSequences", UiText.T("Choose at least one operation to rework.")));
            return;
        }

        await OnProblem.InvokeAsync(null);
        await SetBusyAsync(true);

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/rework",
            new
            {
                parentLotId = lotId,
                reworkQuantity = new { value = quantity.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture), uom = Order.OutputQuantity.Uom },
                definitionRevisionId = (Guid?)null,
                outputLotId = (Guid?)null,
                operationSequences = Order.Operations.Count > 0
                    ? _reworkOperationSequences.OrderBy(sequence => sequence).ToArray()
                    : null,
            },
            idempotencyKey: NewKey("production_rework"),
            ifMatch: Order.Version);

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        await ReworkClosed.InvokeAsync();
        _reworkQuantity = "";
        _reworkLotId = null;
        _reworkLots = [];
        _reworkOperationSequences = [];
        await OnChanged.InvokeAsync(UiText.T("Rework order {0} created from {1}.", result.Value.OrderNumber, Order.OrderNumber));
    }

    private async Task CancelOrderAsync()
    {
        if (string.IsNullOrWhiteSpace(_cancelReason))
        {
            return;
        }

        await OnProblem.InvokeAsync(null);
        await SetBusyAsync(true);

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/cancel",
            new { reason = _cancelReason.Trim() },
            idempotencyKey: NewKey("production_cancel"),
            ifMatch: Order.Version);

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        await CancelClosed.InvokeAsync();
        _cancelReason = "";
        await OnChanged.InvokeAsync(UiText.T("Production order {0} cancelled.", result.Value.OrderNumber));
    }

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private string WorkCenterLabel(Guid workCenterId) =>
        WorkCenters.FirstOrDefault(x => x.Id == workCenterId)?.Code ?? ShortId(workCenterId);

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
