using Blazicons;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using static Blazicons.Lucide;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders;

public partial class ProductionOrderDetail
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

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

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private static readonly string[] OrderProgressSteps = ["Draft", "Planned", "Released", "In Progress", "Completed", "Closed"];

    private bool _busy;
    private List<StorageLocation> _stockLocations = [];
    private Guid? _stockWarehouseId;
    private Guid? _stockLocationId;
    private List<MaterialIssueDraft> _issueLines = [];
    private Dictionary<Guid, List<LotView>> _issueLots = [];
    private Dictionary<Guid, List<SerialView>> _issueSerials = [];
    private List<ProductionReport> _reports = [];
    private List<ScrapHistory> _scrapHistory = [];
    private List<ProductionReportReversal> _reversals = [];
    private List<MaterialReturn> _materialReturns = [];
    private ProductionOrder? _preparedOrder;
    private ProductionReport? _reversingReport;
    private string _reverseReason = "";
    private bool _returning;
    private string _returnReason = "";
    private List<MaterialReturnDraft> _returnLines = [];
    private Dictionary<Guid, List<LotView>> _returnLots = [];
    private Dictionary<Guid, List<SerialView>> _returnSerials = [];
    private Guid? _returnWarehouseId;
    private Guid? _returnLocationId;
    private List<StorageLocation> _returnLocations = [];

    private bool _canOrderManage => Session.HasPermission("manufacturing.order.manage");
    private bool _canConsumptionOverride => Session.HasPermission("manufacturing.consumption.override");
    private bool _canOrderPlan => Session.HasPermission("manufacturing.order.manage");
    private bool _canOrderRelease => Session.HasPermission("manufacturing.order.release");
    private bool _canOrderComplete => Session.HasPermission("manufacturing.order.complete");
    private bool _canOrderClose => Session.HasPermission("manufacturing.order.close");
    private bool _canOrderCancel => Session.HasPermission("manufacturing.order.cancel");
    private bool _canOrderCreate => Session.HasPermission("manufacturing.order.create");
    private bool _canMaterialRequest => Session.HasPermission("manufacturing.material.request");
    private bool _canReport => _canOrderManage
        && (Session.HasPermission("manufacturing.progress.record")
            || Session.HasPermission("manufacturing.consumption.record"));

    private bool CanReschedule =>
        Order.Status is "draft" or "planned" or "released"
        && _reports.Count == 0
        && Order.Operations.All(operation =>
            operation.Status == "pending"
            && operation.StartedAt is null
            && operation.StartedQuantity.Amount == 0
            && operation.CompletedQuantity.Amount == 0
            && operation.RejectedQuantity.Amount == 0);

    private ApiProblem? _problem;
    private string? _notice;
    private bool _cancelling;
    private string _cancelReason = "";
    private bool _holding;
    private string _holdReason = "";
    private bool _reworking;
    private string _reworkQuantity = "";
    private Guid? _reworkLotId;
    private List<LotView> _reworkLots = [];
    private HashSet<int> _reworkOperationSequences = [];
    private bool _scheduling;
    private string _scheduleStart = "";
    private string _scheduleFinish = "";
    private bool _scheduleBusy;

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
                blockers.Add($"Operation {string.Join(", ", incomplete)} is not completed.");
            }

            if (Order.OutputQuantity.Amount <= 0)
            {
                blockers.Add("No output has been recorded into stock.");
            }

            var unconsumed = Order.MaterialRequirements
                .Where(requirement => requirement.ConsumedQuantity.Amount <= 0)
                .Select(requirement => requirement.LineNumber)
                .ToList();

            if (unconsumed.Count > 0)
            {
                blockers.Add($"Material line {string.Join(", ", unconsumed)} has no consumption recorded.");
            }

            return blockers;
        }
    }

    private string CompletionPrompt => CompletionBlockers.Count > 0
        ? $"This order cannot complete yet: {string.Join(" ", CompletionBlockers)}"
        : $"Complete {Order.OrderNumber}? Recorded output of {Display.Quantity(Order.OutputQuantity)} is posted and the order stops accepting reports.";

    private string VarianceText => Order.VarianceValue is { } variance ? Display.Money(variance) : "no variance";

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

        await NotifyAsync($"Production order {result.Value.OrderNumber} planned and ready to release.");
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

    protected override async Task OnParametersSetAsync()
    {
        if (ReferenceEquals(_preparedOrder, Order))
        {
            return;
        }

        _preparedOrder = Order;
        await PrepareIssueAsync();
        await LoadHistoryAsync();
    }

    private async Task LoadHistoryAsync()
    {
        _reports = [];
        _scrapHistory = [];
        _reversals = [];
        _materialReturns = [];

        var reports = await Api.GetAsync<Page<ProductionReport>>($"production-orders/{Order.Id}/reports?limit=50");

        if (reports.Ok && reports.Value is not null)
        {
            _reports = reports.Value.Items
                .OrderByDescending(x => x.ReportedAt)
                .ThenBy(x => x.CreatedAt)
                .ToList();
        }

        var scrap = await Api.GetAsync<Page<ScrapHistory>>($"production-orders/{Order.Id}/scrap?limit=50");

        if (scrap.Ok && scrap.Value is not null)
        {
            _scrapHistory = scrap.Value.Items
                .OrderByDescending(x => x.ReportedAt)
                .ThenBy(x => x.Id)
                .ToList();
        }

        var reversals = await Api.GetAsync<Page<ProductionReportReversal>>($"production-orders/{Order.Id}/reports/reversals?limit=50");

        if (reversals.Ok && reversals.Value is not null)
        {
            _reversals = reversals.Value.Items
                .OrderByDescending(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToList();
        }

        var materialReturns = await Api.GetAsync<Page<MaterialReturn>>($"production-orders/{Order.Id}/material-returns?limit=50");

        if (materialReturns.Ok && materialReturns.Value is not null)
        {
            _materialReturns = materialReturns.Value.Items
                .OrderByDescending(x => x.CreatedAt)
                .ThenBy(x => x.Id)
                .ToList();
        }
    }

    private async Task PrepareIssueAsync()
    {
        _issueLines = Order.MaterialRequirements
            .Where(x => x.IssuedQuantity.Amount < x.RequiredQuantity.Amount)
            .Select(x => new MaterialIssueDraft
            {
                MaterialLineId = x.Id,
                ItemId = x.ItemId,
                Quantity = (x.RequiredQuantity.Amount - x.IssuedQuantity.Amount)
                    .ToString("0.000000", CultureInfo.InvariantCulture),
                Uom = x.RequiredQuantity.Uom,
            })
            .ToList();

        _issueLots = [];
        _issueSerials = [];

        foreach (var itemId in _issueLines.Select(x => x.ItemId).Distinct())
        {
            _issueLots[itemId] = await Api.GetLotsAsync(itemId);
            _issueSerials[itemId] = await Api.GetSerialsAsync(itemId);
        }

        _stockWarehouseId = null;
        _stockLocations = [];
        _stockLocationId = null;

        if (_stockWarehouseId is { } warehouseId)
        {
            await LoadStockLocationsAsync(warehouseId);
        }
    }

    private async Task LoadStockLocationsAsync(Guid warehouseId)
    {
        _stockLocations = [];
        _stockLocationId = null;

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _stockLocations = result.Value.Where(x => x.Status == "active").ToList();
        _stockLocationId = _stockLocations.FirstOrDefault(x => x.IsDefault)?.Id
            ?? _stockLocations.FirstOrDefault()?.Id;
    }

    private async Task StockWarehouseChangedAsync()
    {
        if (_stockWarehouseId is { } warehouseId)
        {
            await LoadStockLocationsAsync(warehouseId);
        }
        else
        {
            _stockLocations = [];
            _stockLocationId = null;
        }
    }

    private async Task IssueMaterialsAsync()
    {
        if (_stockWarehouseId is not { } warehouseId || _stockLocationId is not { } locationId)
        {
            await ShowProblemAsync(Missing("stock", "Choose a warehouse and a storage location for the issue."));
            return;
        }

        var lines = new List<object>();

        foreach (var line in _issueLines)
        {
            if (string.IsNullOrWhiteSpace(line.Quantity))
            {
                continue;
            }

            if (!TryQuantity(line.Quantity, out var quantity))
            {
                await ShowProblemAsync(Missing("issue.quantity", "Enter a positive quantity on every issue line."));
                return;
            }

            lines.Add(new
            {
                materialLineId = line.MaterialLineId,
                itemId = line.ItemId,
                quantity = new { value = quantity, uom = line.Uom },
                warehouseId,
                storageLocationId = locationId,
                lotId = line.LotId,
                serialId = line.SerialId,
                overrideReason = string.IsNullOrWhiteSpace(line.OverrideReason) ? null : line.OverrideReason.Trim(),
            });
        }

        if (lines.Count == 0)
        {
            await ShowProblemAsync(Missing("issue.lines", "Nothing remains to issue for this order."));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<ProductionReport>(
            $"production-orders/{Order.Id}/material-issue",
            new { lines },
            idempotencyKey: NewKey("material_issue"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        await NotifyAsync($"Material issue {result.Value.ReportNumber} recorded.");
    }

    private bool CanReverseReport(ProductionReport report) =>
        _canOrderManage
        && !report.Reversed
        && Order.Status != "closed"
        && (!report.Consumptions.Any(x => x.OverConsumptionQuantity.Amount > 0m) || _canConsumptionOverride);

    private void BeginReverse(ProductionReport report)
    {
        _reversingReport = report;
        _reverseReason = "";
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _returning = false;
        _problem = null;
        _notice = null;
    }

    private void AbortReverse()
    {
        _reversingReport = null;
        _reverseReason = "";
    }

    private async Task ReverseReportAsync()
    {
        if (_reversingReport is not { } report)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_reverseReason))
        {
            await ShowProblemAsync(Missing("reason", "Say why the production report is being reversed."));
            return;
        }

        _busy = true;
        _problem = null;

        var result = await Api.PostAsync<ProductionReportReversal>(
            $"production-orders/{Order.Id}/reports/{report.Id}/reverse",
            new { reason = _reverseReason.Trim() },
            idempotencyKey: NewKey("report_reverse"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _reversingReport = null;
        _reverseReason = "";
        await NotifyAsync($"Production report {report.ReportNumber ?? report.Id.ToString()[..8]} reversed; movement {result.Value.ReversalMovementReference} posted.");
    }

    private async Task BeginReturnAsync()
    {
        _returning = true;
        _returnReason = "";
        _returnWarehouseId = null;
        _returnLocationId = null;
        _returnLocations = [];
        _returnLines = [new MaterialReturnDraft()];
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _problem = null;
        _notice = null;
        _returnLots = [];
        _returnSerials = [];

        foreach (var itemId in Order.MaterialRequirements.Select(x => x.ItemId).Distinct())
        {
            _returnLots[itemId] = await Api.GetLotsAsync(itemId);
            _returnSerials[itemId] = await Api.GetSerialsAsync(itemId);
        }
    }

    private void AbortReturn()
    {
        _returning = false;
        _returnReason = "";
        _returnLines = [];
        _returnLocations = [];
        _returnWarehouseId = null;
        _returnLocationId = null;
    }

    private void AddReturnLine()
    {
        _returnLines.Add(new MaterialReturnDraft());
    }

    private void RemoveReturnLine(MaterialReturnDraft line)
    {
        _returnLines.Remove(line);

        if (_returnLines.Count == 0)
        {
            _returnLines.Add(new MaterialReturnDraft());
        }
    }

    private void OnReturnLineChanged(MaterialReturnDraft line)
    {
        line.LotId = null;
        line.SerialId = null;
        line.Reason = "";

        if (line.MaterialLineId is not { } materialLineId)
        {
            line.Quantity = "";
            line.Uom = "";
            return;
        }

        var requirement = Order.MaterialRequirements.FirstOrDefault(x => x.Id == materialLineId);

        if (requirement is null)
        {
            line.Quantity = "";
            line.Uom = "";
            return;
        }

        line.Uom = requirement.RequiredQuantity.Uom;
        line.Quantity = requirement.IssuedQuantity.Amount > 0m
            ? requirement.IssuedQuantity.Amount.ToString("0.######", CultureInfo.InvariantCulture)
            : "";
    }

    private async Task ReturnWarehouseChangedAsync()
    {
        _returnLocations = [];
        _returnLocationId = null;

        if (_returnWarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _returnLocations = result.Value.Where(x => x.Status == "active").ToList();
        _returnLocationId = _returnLocations.FirstOrDefault(x => x.IsDefault)?.Id
            ?? _returnLocations.FirstOrDefault()?.Id;
    }

    private async Task ReturnMaterialsAsync()
    {
        if (string.IsNullOrWhiteSpace(_returnReason))
        {
            await ShowProblemAsync(Missing("reason", "Say why the issued material is being returned."));
            return;
        }

        if (_returnWarehouseId is not { } warehouseId || _returnLocationId is not { } locationId)
        {
            await ShowProblemAsync(Missing("return", "Choose a warehouse and storage location for the returned material."));
            return;
        }

        var lines = new List<object>();

        for (var index = 0; index < _returnLines.Count; index++)
        {
            var line = _returnLines[index];

            if (line.MaterialLineId is not { } materialLineId)
            {
                await ShowProblemAsync(Missing($"lines.{index}.materialLineId", "Choose a material line for every return line."));
                return;
            }

            if (string.IsNullOrWhiteSpace(line.Uom))
            {
                await ShowProblemAsync(Missing($"lines.{index}.uom", "Enter the return unit of measure."));
                return;
            }

            if (!decimal.TryParse(line.Quantity.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0m)
            {
                await ShowProblemAsync(Missing($"lines.{index}.quantity", "Enter a positive return quantity."));
                return;
            }

            lines.Add(new
            {
                materialLineId,
                quantity,
                uom = line.Uom.Trim(),
                lotId = line.LotId,
                serialId = line.SerialId,
                warehouseId,
                storageLocationId = locationId,
                reason = string.IsNullOrWhiteSpace(line.Reason) ? null : line.Reason.Trim(),
            });
        }

        if (lines.Count == 0)
        {
            await ShowProblemAsync(Missing("lines", "Add at least one material return line."));
            return;
        }

        _busy = true;
        _problem = null;

        var result = await Api.PostAsync<MaterialReturn>(
            $"production-orders/{Order.Id}/material-returns",
            new
            {
                lines,
                reason = _returnReason.Trim(),
            },
            idempotencyKey: NewKey("material_return"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        AbortReturn();
        await NotifyAsync($"Material return {result.Value.ReturnNumber} recorded.");
    }

    private List<LotView> ReturnLotsFor(Guid? materialLineId)
    {
        var requirement = materialLineId is { } id
            ? Order.MaterialRequirements.FirstOrDefault(x => x.Id == id)
            : null;

        return requirement is not null && _returnLots.TryGetValue(requirement.ItemId, out var lots)
            ? lots
            : [];
    }

    private List<SerialView> ReturnSerialsFor(Guid? materialLineId)
    {
        var requirement = materialLineId is { } id
            ? Order.MaterialRequirements.FirstOrDefault(x => x.Id == id)
            : null;

        return requirement is not null && _returnSerials.TryGetValue(requirement.ItemId, out var serials)
            ? serials
            : [];
    }

    private void BeginHold()
    {
        _holding = true;
        _holdReason = "";
        _cancelling = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _problem = null;
        _notice = null;
    }

    private void AbortHold()
    {
        _holding = false;
        _holdReason = "";
    }

    private async Task HoldOrderAsync()
    {
        _busy = true;
        _problem = null;

        var reason = string.IsNullOrWhiteSpace(_holdReason) ? null : _holdReason.Trim();
        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/hold",
            new { reason },
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _holding = false;
        _holdReason = "";
        await NotifyAsync($"Production order {result.Value.OrderNumber} placed on hold.");
    }

    private void BeginSchedule()
    {
        _scheduling = true;
        _scheduleStart = Order.PlannedStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _scheduleFinish = Order.PlannedFinish.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        _holding = false;
        _cancelling = false;
        _reworking = false;
        _reversingReport = null;
        _returning = false;
        _problem = null;
        _notice = null;
    }

    private void AbortSchedule()
    {
        _scheduling = false;
        _scheduleStart = "";
        _scheduleFinish = "";
    }

    private async Task SaveScheduleAsync()
    {
        if (!DateOnly.TryParseExact(_scheduleStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plannedStart)
            || !DateOnly.TryParseExact(_scheduleFinish, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var plannedFinish))
        {
            await ShowProblemAsync(Missing("plannedStart", "Choose both a planned start and planned finish date."));
            return;
        }

        if (plannedFinish < plannedStart)
        {
            await ShowProblemAsync(Missing("plannedFinish", "Planned finish must be on or after planned start."));
            return;
        }

        _scheduleBusy = true;
        _problem = null;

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
            await ShowProblemAsync(result.Problem);
            return;
        }

        _scheduling = false;
        await NotifyAsync($"Production order {result.Value.OrderNumber} rescheduled to {result.Value.PlannedStart:yyyy-MM-dd} – {result.Value.PlannedFinish:yyyy-MM-dd}.");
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

        await NotifyAsync($"Production order {result.Value.OrderNumber} resumed in progress.");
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

    private async Task BeginReworkAsync()
    {
        _reworking = true;
        _reworkQuantity = Order.OutputQuantity.Amount.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        _holding = false;
        _cancelling = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _problem = null;
        _notice = null;
        _reworkLots = await Api.GetLotsAsync(Order.OutputItemId);
        _reworkLotId = Order.OutputLotId ?? _reworkLots.FirstOrDefault()?.Id;
        _reworkOperationSequences = Order.Operations.Select(operation => operation.Sequence).ToHashSet();
    }

    private void AbortRework()
    {
        _reworking = false;
        _reworkQuantity = "";
        _reworkLotId = null;
        _reworkLots = [];
        _reworkOperationSequences = [];
    }

    private async Task CreateReworkAsync()
    {
        var parentLotId = _reworkLotId ?? Order.OutputLotId;

        if (parentLotId is not { } lotId)
        {
            await ShowProblemAsync(new ApiProblem("WEB_FIELD_REQUIRED", "Choose the parent output lot to rework.", 400, new Dictionary<string, string> { ["parentLotId"] = "Required." }));
            return;
        }

        if (!decimal.TryParse(_reworkQuantity.Trim().Replace(',', '.'), System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var quantity)
            || quantity <= 0)
        {
            await ShowProblemAsync(new ApiProblem("WEB_FIELD_REQUIRED", "Enter the quantity to rework.", 400, new Dictionary<string, string> { ["reworkQuantity"] = "A positive quantity." }));
            return;
        }

        if (Order.Operations.Count > 0 && _reworkOperationSequences.Count == 0)
        {
            await ShowProblemAsync(Missing("operationSequences", "Choose at least one operation to rework."));
            return;
        }

        _busy = true;
        _problem = null;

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

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _reworking = false;
        _reworkQuantity = "";
        _reworkLotId = null;
        _reworkLots = [];
        _reworkOperationSequences = [];
        await NotifyAsync($"Rework order {result.Value.OrderNumber} created from {Order.OrderNumber}.");
    }

    private void BeginCancel()
    {
        _cancelling = true;
        _cancelReason = "";
        _holding = false;
        _reworking = false;
        _scheduling = false;
        _reversingReport = null;
        _returning = false;
        _problem = null;
        _notice = null;
    }

    private void AbortCancel()
    {
        _cancelling = false;
        _cancelReason = "";
    }

    private async Task CancelOrderAsync()
    {
        if (string.IsNullOrWhiteSpace(_cancelReason))
        {
            return;
        }

        _busy = true;
        _problem = null;

        var result = await Api.PostAsync<ProductionOrder>(
            $"production-orders/{Order.Id}/cancel",
            new { reason = _cancelReason.Trim() },
            idempotencyKey: NewKey("production_cancel"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await ShowProblemAsync(result.Problem);
            return;
        }

        _cancelling = false;
        _cancelReason = "";
        await NotifyAsync($"Production order {result.Value.OrderNumber} cancelled.");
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

        await NotifyAsync($"Production order {result.Value.OrderNumber} completed.");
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

        var variance = result.Value.VarianceValue is { } amount ? Display.Money(amount) : "None";
        await NotifyAsync($"Production order {result.Value.OrderNumber} closed with variance {variance}.");
    }

    private List<LotView> LotsFor(Guid itemId) =>
        _issueLots.TryGetValue(itemId, out var lots) ? lots : [];

    private List<SerialView> SerialsFor(Guid itemId) =>
        _issueSerials.TryGetValue(itemId, out var serials) ? serials : [];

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

        steps.Add(new("Definition", definition?.Code ?? ShortId(order.DefinitionId), Lucide.Layers, Href: "/manufacturing/definitions"));

        if (order.ParentProductionOrderId is { } parentId)
        {
            var parent = Orders.FirstOrDefault(x => x.Id == parentId);
            steps.Add(parent is null
                ? new("Parent order", ShortId(parentId), Lucide.Factory, Muted: true)
                : new("Parent order", parent.OrderNumber, Lucide.Factory, parent.Status,
                    $"/manufacturing/orders?entity={order.LegalEntityId}&order={parentId}"));
        }

        steps.Add(new("Production order", order.OrderNumber, Lucide.Factory, Current: true));

        var issued = order.MaterialRequirements.Sum(requirement => requirement.IssuedQuantity.Amount);
        steps.Add(issued > 0
            ? new("Material issue", "Issued", Lucide.Package, Href: "/stock/ledger")
            : new("Material issue", "Pending", Lucide.Package, Muted: true));

        steps.Add(order.OutputQuantity.Amount > 0
            ? new("Output", Display.Quantity(order.OutputQuantity), Lucide.Warehouse, Href: "/stock/balances")
            : new("Output", "Pending", Lucide.Warehouse, Muted: true));

        steps.Add(new("Quality", "Inspections", Lucide.CircleCheck, Href: $"/quality/inspections?entity={order.LegalEntityId}"));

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
        id is null ? "None" : id.Value.ToString()[..8];

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(raw.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });

    private sealed class MaterialIssueDraft
    {
        public Guid MaterialLineId { get; set; }

        public Guid ItemId { get; set; }

        public string Quantity { get; set; } = "";

        public string Uom { get; set; } = "";

        public Guid? LotId { get; set; }

        public Guid? SerialId { get; set; }

        public string OverrideReason { get; set; } = "";
    }

    private sealed class MaterialReturnDraft
    {
        public Guid? MaterialLineId { get; set; }

        public string Quantity { get; set; } = "";

        public string Uom { get; set; } = "";

        public Guid? LotId { get; set; }

        public Guid? SerialId { get; set; }

        public string Reason { get; set; } = "";
    }
}
