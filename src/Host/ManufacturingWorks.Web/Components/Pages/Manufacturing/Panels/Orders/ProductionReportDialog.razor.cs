using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders;

public partial class ProductionReportDialog
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter, EditorRequired] public IEnumerable<Warehouse> Warehouses { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<string> OnRecorded { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    [Inject] private SessionStore Session { get; set; } = default!;

    private bool _canProgress => Session.HasPermission("manufacturing.progress.record");
    private bool _canConsumption => Session.HasPermission("manufacturing.consumption.record");
    private string _reportDate = "";
    private string _reportedAtReason = "";
    private string _progressOverrideReason = "";

    private Guid? _loadedOrderId;
    private ApiProblem? _problem;
    private bool _busy;
    private int _sequence = 1;
    private string _started = "";
    private string _completed = "";
    private string _rejected = "0";
    private string _laborMinutes = "";
    private string _machineMinutes = "";
    private List<OutputDraft> _outputs = [];
    private string _scrapKind = "scrap";
    private string? _scanNotice;
    private string? _scanProblem;
    private string _scrapQuantity = "";
    private string _scrapReasonCode = "";
    private string _scrapNote = "";
    private Guid? _consumptionWarehouseId;
    private Guid? _consumptionLocationId;
    private List<StorageLocation> _consumptionLocations = [];
    private List<ConsumptionDraft> _consumptions = [];
    private readonly Dictionary<Guid, List<LotView>> _lotsByItem = [];

    private readonly Dictionary<Guid, List<SerialView>> _serialsByItem = [];
    private readonly Dictionary<Guid, List<LotView>> _outputLotsByItem = [];
    private readonly Dictionary<Guid, List<SerialView>> _outputSerialsByItem = [];

    private string WorkCenterLabel(Guid workCenterId) =>
        WorkCenters.FirstOrDefault(center => center.Id == workCenterId)?.Name ?? UiText.T("Work center");

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedOrderId == Order.Id)
        {
            return;
        }

        _loadedOrderId = Order.Id;
        _problem = null;
        _busy = false;
        _scrapKind = "scrap";
        _scrapQuantity = "";
        _scrapReasonCode = "";
        _scrapNote = "";
        _reportDate = "";
        _reportedAtReason = "";
        _progressOverrideReason = "";

        _sequence = Order.Operations.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;
        _started = DefaultStartedForSequence(_sequence);
        _completed = "";
        _rejected = "0";

        _outputs = BuildOutputs();
        _outputLotsByItem.Clear();
        _outputSerialsByItem.Clear();

        foreach (var itemId in _outputs.Select(output => output.ItemId).Distinct())
        {
            _outputLotsByItem[itemId] = await Api.GetLotsAsync(itemId);
            _outputSerialsByItem[itemId] = await Api.GetSerialsAsync(itemId);
        }

        foreach (var output in _outputs)
        {
            if (output.WarehouseId is not null)
            {
                await LoadOutputLocationsAsync(output);
            }
        }

        _consumptionWarehouseId = null;
        _consumptionLocationId = null;
        _consumptionLocations = [];
        _consumptions = Order.MaterialRequirements
            .OrderBy(requirement => requirement.LineNumber)
            .Select(requirement => new ConsumptionDraft
            {
                MaterialLineId = requirement.Id,
                ItemId = requirement.ItemId,
                OperationSequence = _sequence.ToString(CultureInfo.InvariantCulture),
                Quantity = "",
                OverrideReason = "",
            })
            .ToList();
        _lotsByItem.Clear();
        _serialsByItem.Clear();

        foreach (var itemId in _consumptions.Select(line => line.ItemId).Distinct())
        {
            _lotsByItem[itemId] = await Api.GetLotsAsync(itemId);
            _serialsByItem[itemId] = await Api.GetSerialsAsync(itemId);
        }
    }

    private List<OutputDraft> BuildOutputs()
    {
        var drafts = Order.OutputLines.Count > 0
            ? Order.OutputLines
                .Select(line => new OutputDraft
                {
                    ItemId = line.ItemId,
                    Uom = line.Uom,
                    PlannedYieldPercentage = line.PlannedYieldPercentage ?? "",
                    OutputType = line.OutputType,
                    AllocationPercentage = line.AllocationPercentage,
                })
                .ToList()
            : [
                new OutputDraft
                {
                    ItemId = Order.OutputItemId,
                    Uom = Order.PlannedQuantity.Uom,
                    PlannedYieldPercentage = "100.0000",
                    AllocationPercentage = "100.000000",
                },
            ];

        var defaultWarehouseId = Warehouses.FirstOrDefault()?.Id;

        for (var index = 0; index < drafts.Count; index++)
        {
            drafts[index].LineNumber = index + 1;
            drafts[index].WarehouseId = defaultWarehouseId;
        }

        return drafts;
    }

    private Task ApplyScanAsync(ItemScanMatch match)
    {
        _scanNotice = null;
        _scanProblem = null;

        if (_consumptions.Any(line => line.ItemId == match.Item.Id))
        {
            _scanNotice = UiText.T("Material {0} · {1} confirmed.", match.Item.Code, match.Item.Name);
            return Task.CompletedTask;
        }

        if (_outputs.Any(line => line.ItemId == match.Item.Id))
        {
            _scanNotice = UiText.T("Output {0} · {1} confirmed.", match.Item.Code, match.Item.Name);
            return Task.CompletedTask;
        }

        _scanProblem = UiText.T("{0} · {1} is not a material or output on this production order.", match.Item.Code, match.Item.Name);
        return Task.CompletedTask;
    }

    private void SequenceChanged()
    {
        _started = DefaultStartedForSequence(_sequence);
        _completed = "";
        _rejected = "0";
    }

    private string DefaultStartedForSequence(int sequence)
    {
        var operation = Order.Operations.FirstOrDefault(x => x.Sequence == sequence);

        if (operation is not null && operation.StartedQuantity.Amount > 0)
        {
            return operation.StartedQuantity.Amount.ToString("0.000000", CultureInfo.InvariantCulture);
        }

        var planned = operation?.PlannedQuantity.Amount ?? Order.PlannedQuantity.Amount;
        return planned.ToString("0.000000", CultureInfo.InvariantCulture);
    }

    private async Task OutputWarehouseChangedAsync(OutputDraft output)
    {
        _problem = null;
        await LoadOutputLocationsAsync(output);
    }

    private async Task LoadOutputLocationsAsync(OutputDraft output)
    {
        output.Locations = [];
        output.LocationId = null;

        if (output.WarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        output.Locations = result.Value.Where(location => location.Status == "active").ToList();
        output.LocationId = output.Locations.FirstOrDefault(location => location.IsDefault)?.Id
            ?? output.Locations.FirstOrDefault()?.Id;
    }

    private async Task ConsumptionWarehouseChangedAsync()
    {
        _consumptionLocationId = null;
        _consumptionLocations = [];

        if (_consumptionWarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _consumptionLocations = result.Value.Where(location => location.Status == "active").ToList();
        _consumptionLocationId = _consumptionLocations.FirstOrDefault(location => location.IsDefault)?.Id
            ?? _consumptionLocations.FirstOrDefault()?.Id;
    }

    private List<LotView> LotsForItem(Guid itemId) =>
        _lotsByItem.TryGetValue(itemId, out var lots) ? lots : [];

    private List<SerialView> SerialsForItem(Guid itemId) =>
        _serialsByItem.TryGetValue(itemId, out var serials) ? serials : [];

    private async Task ConsumptionLineWarehouseChangedAsync(ConsumptionDraft draft)
    {
        _problem = null;
        draft.Locations = [];
        draft.StorageLocationId = null;

        if (draft.WarehouseId is not { } warehouseId)
        {
            return;
        }

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        draft.Locations = result.Value.Where(location => location.Status == "active").ToList();
        draft.StorageLocationId = draft.Locations.FirstOrDefault(location => location.IsDefault)?.Id
            ?? draft.Locations.FirstOrDefault()?.Id;
    }

    private List<LotView> LotsForOutput(Guid itemId) =>
        _outputLotsByItem.TryGetValue(itemId, out var lots) ? lots : [];

    private List<SerialView> SerialsForOutput(Guid itemId) =>
        _outputSerialsByItem.TryGetValue(itemId, out var serials) ? serials : [];

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? itemId.ToString()[..8] : $"{item.Code} · {item.Name}";
    }

    private Task CloseAsync() => OnClose.InvokeAsync();

    private async Task SubmitAsync()
    {
        _problem = null;
        string? started = null;
        string? completed = null;
        string? rejected = null;

        if (_canProgress)
        {
            if (!TryQuantity(_started, out started)
                || !TryNonNegative(_completed, out completed)
                || !TryNonNegative(_rejected, out rejected))
            {
                _problem = Missing("quantities", UiText.T("Enter started, completed, and rejected quantities."));
                return;
            }

            var startedValue = decimal.Parse(started, CultureInfo.InvariantCulture);
            var completedValue = decimal.Parse(completed, CultureInfo.InvariantCulture);
            var rejectedValue = decimal.Parse(rejected, CultureInfo.InvariantCulture);
            var operation = Order.Operations.FirstOrDefault(x => x.Sequence == _sequence);

            if (startedValue < completedValue + rejectedValue)
            {
                _problem = QuantityInvalid(UiText.T("Started quantity must cover completed plus rejected quantity."));
                return;
            }

            if (operation is not null
                && (startedValue < operation.StartedQuantity.Amount
                    || completedValue < operation.CompletedQuantity.Amount
                    || rejectedValue < operation.RejectedQuantity.Amount))
            {
                _problem = QuantityInvalid(UiText.T("Operation quantities must not decrease."));
                return;
            }

            if (operation is not null
                && startedValue > operation.PlannedQuantity.Amount
                && string.IsNullOrWhiteSpace(_progressOverrideReason))
            {
                _problem = QuantityInvalid(UiText.T("Exceeding the planned quantity requires an override reason."));
                return;
            }
        }

        List<object>? outputs = null;
        var outputDrafts = _canConsumption
            ? _outputs.Where(output => !string.IsNullOrWhiteSpace(output.Quantity)).ToList()
            : [];

        if (outputDrafts.Count > 0)
        {
            outputs = [];

            foreach (var output in outputDrafts)
            {
                if (!TryQuantity(output.Quantity, out var outputQuantity))
                {
                    _problem = Missing($"outputs.{output.LineNumber}.quantity", UiText.T("Enter a positive output quantity for {0} or leave it blank.", ItemLabel(output.ItemId)));
                    return;
                }

                if (output.WarehouseId is not { } warehouseId || output.LocationId is not { } locationId)
                {
                    _problem = Missing($"outputs.{output.LineNumber}.stock", UiText.T("Choose a warehouse and storage location for {0}.", ItemLabel(output.ItemId)));
                    return;
                }

                var lotId = Guid.TryParse(output.LotChoice, out var selectedLotId) ? selectedLotId : (Guid?)null;
                var newLotCode = output.LotChoice == "new" && !string.IsNullOrWhiteSpace(output.NewLotCode)
                    ? output.NewLotCode.Trim()
                    : null;

                if (output.LotChoice == "new" && newLotCode is null)
                {
                    _problem = Missing($"outputs.{output.LineNumber}.lotCode", UiText.T("Enter the new lot code."));
                    return;
                }

                DateTimeOffset? lotExpiresAt = null;

                if (output.LotChoice == "new" && !string.IsNullOrWhiteSpace(output.LotExpiresAt))
                {
                    if (!DateOnly.TryParseExact(output.LotExpiresAt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
                    {
                        _problem = Missing($"outputs.{output.LineNumber}.lotExpiresAt", UiText.T("Enter a valid expiry date."));
                        return;
                    }

                    lotExpiresAt = new DateTimeOffset(expiry.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
                }

                var serialId = Guid.TryParse(output.SerialChoice, out var selectedSerialId)
                    ? selectedSerialId
                    : (Guid?)null;
                var newSerialCode = output.SerialChoice == "new" && !string.IsNullOrWhiteSpace(output.NewSerialCode)
                    ? output.NewSerialCode.Trim()
                    : null;

                if (output.SerialChoice == "new" && newSerialCode is null)
                {
                    _problem = Missing($"outputs.{output.LineNumber}.serialCode", UiText.T("Enter the new serial code."));
                    return;
                }

                outputs.Add(new
                {
                    itemId = output.ItemId,
                    quantity = new { value = outputQuantity, uom = output.Uom },
                    plannedOutputPercentage = (string?)null,
                    warehouseId,
                    storageLocationId = locationId,
                    lotId,
                    serialId,
                    lotCode = newLotCode,
                    lotExpiresAt,
                    serialCode = newSerialCode,
                });
            }
        }

        List<object>? scrap = null;
        List<object>? loss = null;

        if (!string.IsNullOrWhiteSpace(_scrapQuantity))
        {
            if (!TryQuantity(_scrapQuantity, out var scrapQuantity))
            {
                _problem = Missing("scrap.quantity", UiText.T("Enter a positive scrap or loss quantity, or leave it blank."));
                return;
            }

            if (string.IsNullOrWhiteSpace(_scrapReasonCode))
            {
                _problem = Missing("scrap.reasonCode", UiText.T("Enter a reason code for the scrap or loss."));
                return;
            }

            var record = new
            {
                operationSequence = _sequence,
                itemId = Order.OutputItemId,
                quantity = new { value = scrapQuantity, uom = Order.PlannedQuantity.Uom },
                reasonCode = _scrapReasonCode.Trim(),
                note = string.IsNullOrWhiteSpace(_scrapNote) ? null : _scrapNote.Trim(),
            };

            if (string.Equals(_scrapKind, "loss", StringComparison.Ordinal))
            {
                loss = [record];
            }
            else
            {
                scrap = [record];
            }
        }

        List<object>? consumptions = null;
        var consumptionDrafts = _canConsumption
            ? _consumptions.Where(line => !string.IsNullOrWhiteSpace(line.Quantity)).ToList()
            : [];

        if (consumptionDrafts.Count > 0)
        {
            if (_consumptionWarehouseId is null && consumptionDrafts.Any(draft => draft.WarehouseId is null))
            {
                _problem = Missing("consumptions.stock", UiText.T("Choose a warehouse and storage location for material consumption."));
                return;
            }

            consumptions = [];

            foreach (var draft in consumptionDrafts)
            {
                if (!TryQuantity(draft.Quantity, out var consumptionQuantity))
                {
                    _problem = Missing("consumptions.quantity", UiText.T("Enter a positive consumption quantity on every consumption line."));
                    return;
                }

                if (!int.TryParse(draft.OperationSequence, NumberStyles.Integer, CultureInfo.InvariantCulture, out var consumptionSequence) || consumptionSequence < 1)
                {
                    _problem = Missing("consumptions.operationSequence", UiText.T("Enter an operation sequence of one or more on every consumption line."));
                    return;
                }

                var requirement = Order.MaterialRequirements.FirstOrDefault(x => x.Id == draft.MaterialLineId);

                var effectiveWarehouseId = draft.WarehouseId ?? _consumptionWarehouseId;
                var effectiveLocationId = draft.StorageLocationId ?? _consumptionLocationId;

                if (effectiveWarehouseId is null || effectiveLocationId is null)
                {
                    _problem = Missing("consumptions.stock", UiText.T("Choose a warehouse and storage location for material consumption."));
                    return;
                }

                consumptions.Add(new
                {
                    materialLineId = draft.MaterialLineId,
                    itemId = draft.ItemId,
                    operationSequence = consumptionSequence,
                    quantity = new { value = consumptionQuantity, uom = requirement?.RequiredQuantity.Uom ?? Order.PlannedQuantity.Uom },
                    warehouseId = effectiveWarehouseId,
                    storageLocationId = effectiveLocationId,
                    lotId = draft.LotId,
                    serialId = draft.SerialId,
                    overrideReason = string.IsNullOrWhiteSpace(draft.OverrideReason) ? null : draft.OverrideReason.Trim(),
                });
            }
        }

        DateTimeOffset? reportedAt = null;

        if (!string.IsNullOrWhiteSpace(_reportDate))
        {
            if (!DateOnly.TryParseExact(_reportDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var reportDay))
            {
                _problem = Missing("reportedAt", UiText.T("Enter the report date as yyyy-MM-dd or leave it blank."));
                return;
            }

            reportedAt = new DateTimeOffset(reportDay.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        }

        _busy = true;

        var result = await Api.PostAsync<ProductionReport>(
            $"production-orders/{Order.Id}/report",
            new
            {
                operationSequence = _canProgress ? _sequence : (int?)null,
                startedQuantity = _canProgress ? new { value = started, uom = Order.PlannedQuantity.Uom } : null,
                completedQuantity = _canProgress ? new { value = completed, uom = Order.PlannedQuantity.Uom } : null,
                rejectedQuantity = _canProgress ? new { value = rejected, uom = Order.PlannedQuantity.Uom } : null,
                reportedAt,
                reportedAtReason = string.IsNullOrWhiteSpace(_reportedAtReason) ? null : _reportedAtReason.Trim(),
                progressOverrideReason = string.IsNullOrWhiteSpace(_progressOverrideReason) ? null : _progressOverrideReason.Trim(),
                outputs,
                scrap,
                loss,
                consumptions,
                laborMinutes = string.IsNullOrWhiteSpace(_laborMinutes) ? null : _laborMinutes.Trim(),
                machineMinutes = string.IsNullOrWhiteSpace(_machineMinutes) ? null : _machineMinutes.Trim(),
            },
            idempotencyKey: NewKey("production_report"),
            ifMatch: Order.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            var mapped = ManufacturingProblems.Humanize(result.Problem);
            _problem = mapped;
            await OnProblem.InvokeAsync(mapped);
            return;
        }

        await OnRecorded.InvokeAsync(UiText.T("Production report {0} recorded.", result.Value.ReportNumber));
    }

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static bool TryQuantity(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(Normalize(raw), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static bool TryNonNegative(string raw, out string formatted)
    {
        formatted = "";

        if (!decimal.TryParse(Normalize(raw), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) || value < 0)
        {
            return false;
        }

        formatted = value.ToString("0.000000", CultureInfo.InvariantCulture);
        return true;
    }

    private static string Normalize(string raw) =>
        raw.Trim().Replace(',', '.');

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private static ApiProblem QuantityInvalid(string detail) =>
        new(
            "MANUFACTURING_OPERATION_QUANTITY_INVALID",
            detail,
            400,
            new Dictionary<string, string>
            {
                ["startedQuantity"] = UiText.T("Must cover completed plus rejected and must not decrease."),
                ["completedQuantity"] = UiText.T("Must not decrease."),
                ["rejectedQuantity"] = UiText.T("Must not decrease."),
            });

    private sealed class ConsumptionDraft
    {
        public Guid MaterialLineId { get; set; }

        public Guid ItemId { get; set; }

        public string OperationSequence { get; set; } = "";

        public string Quantity { get; set; } = "";

        public Guid? LotId { get; set; }

        public Guid? SerialId { get; set; }

        public Guid? WarehouseId { get; set; }

        public Guid? StorageLocationId { get; set; }

        public List<StorageLocation> Locations { get; set; } = [];

        public string OverrideReason { get; set; } = "";
    }

    private sealed class OutputDraft
    {
        public int LineNumber { get; set; }

        public Guid ItemId { get; set; }

        public string Uom { get; set; } = "";

        public string PlannedYieldPercentage { get; set; } = "";

        public string? OutputType { get; set; }

        public string? AllocationPercentage { get; set; }

        public string Quantity { get; set; } = "";

        public Guid? WarehouseId { get; set; }

        public Guid? LocationId { get; set; }

        public List<StorageLocation> Locations { get; set; } = [];

        public string LotChoice { get; set; } = "";

        public string NewLotCode { get; set; } = "";

        public string LotExpiresAt { get; set; } = "";

        public string SerialChoice { get; set; } = "";

        public string NewSerialCode { get; set; } = "";
    }
}
