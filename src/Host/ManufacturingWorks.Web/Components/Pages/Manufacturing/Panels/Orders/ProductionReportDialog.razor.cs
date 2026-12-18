using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders;

public partial class ProductionReportDialog
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter, EditorRequired] public IEnumerable<Warehouse> Warehouses { get; set; } = [];

    [Parameter, EditorRequired] public IReadOnlyList<WorkCenter> WorkCenters { get; set; } = [];

    [Parameter] public EventCallback OnClose { get; set; }

    [Parameter] public EventCallback<string> OnRecorded { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private Guid? _loadedOrderId;
    private ApiProblem? _problem;
    private bool _busy;
    private int _sequence = 1;
    private string _started = "";
    private string _completed = "";
    private string _rejected = "0";
    private string _outputQuantity = "";
    private Guid? _warehouseId;
    private Guid? _locationId;
    private List<StorageLocation> _locations = [];
    private string _lotChoice = "";
    private string _newLotCode = "";
    private string _lotExpiresAt = "";
    private string _serialChoice = "";
    private string _newSerialCode = "";
    private string _scrapKind = "scrap";
    private string _scrapQuantity = "";
    private string _scrapReasonCode = "";
    private string _scrapNote = "";
    private List<LotView> _lots = [];
    private List<SerialView> _serials = [];
    private Guid? _consumptionWarehouseId;
    private Guid? _consumptionLocationId;
    private List<StorageLocation> _consumptionLocations = [];
    private List<ConsumptionDraft> _consumptions = [];
    private readonly Dictionary<Guid, List<LotView>> _lotsByItem = [];

    private bool OutputEntered => !string.IsNullOrWhiteSpace(_outputQuantity);

    private string WorkCenterLabel(Guid workCenterId) =>
        WorkCenters.FirstOrDefault(center => center.Id == workCenterId)?.Name ?? "Work center";

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedOrderId == Order.Id)
        {
            return;
        }

        _loadedOrderId = Order.Id;
        _problem = null;
        _busy = false;
        _lots = await Api.GetLotsAsync(Order.OutputItemId);
        _serials = await Api.GetSerialsAsync(Order.OutputItemId);
        _lotChoice = "";
        _newLotCode = "";
        _lotExpiresAt = "";
        _serialChoice = "";
        _newSerialCode = "";
        _scrapKind = "scrap";
        _scrapQuantity = "";
        _scrapReasonCode = "";
        _scrapNote = "";

        _outputQuantity = "";
        _sequence = Order.Operations.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;
        _started = RemainingForSequence(_sequence);
        _completed = "";
        _rejected = "0";
        _warehouseId = Warehouses.FirstOrDefault()?.Id;
        _locations = [];
        _locationId = null;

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

        foreach (var itemId in _consumptions.Select(line => line.ItemId).Distinct())
        {
            _lotsByItem[itemId] = await Api.GetLotsAsync(itemId);
        }

        if (_warehouseId is { } warehouseId)
        {
            await LoadLocationsAsync(warehouseId);
        }
    }

    private void SequenceChanged()
    {
        _started = RemainingForSequence(_sequence);
        _completed = "";
    }

    private string RemainingForSequence(int sequence)
    {
        var operation = Order.Operations.FirstOrDefault(x => x.Sequence == sequence);
        var planned = operation?.PlannedQuantity.Amount ?? Order.PlannedQuantity.Amount;
        var started = operation?.StartedQuantity.Amount ?? 0;
        var remaining = planned - started;

        return (remaining > 0 ? remaining : 0).ToString("0.000000", CultureInfo.InvariantCulture);
    }

    private async Task WarehouseChangedAsync()
    {
        _problem = null;

        if (_warehouseId is { } warehouseId)
        {
            await LoadLocationsAsync(warehouseId);
        }
        else
        {
            _locations = [];
            _locationId = null;
        }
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

    private async Task LoadLocationsAsync(Guid warehouseId)
    {
        _locations = [];
        _locationId = null;

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            _problem = ManufacturingProblems.Humanize(result.Problem);
            return;
        }

        _locations = result.Value.Where(location => location.Status == "active").ToList();
        _locationId = _locations.FirstOrDefault(location => location.IsDefault)?.Id
            ?? _locations.FirstOrDefault()?.Id;
    }

    private Task CloseAsync() => OnClose.InvokeAsync();

    private async Task SubmitAsync()
    {
        _problem = null;

        if (!TryQuantity(_started, out var started)
            || !TryNonNegative(_completed, out var completed)
            || !TryNonNegative(_rejected, out var rejected))
        {
            _problem = Missing("quantities", "Enter started, completed, and rejected quantities.");
            return;
        }

        List<object>? outputs = null;

        if (OutputEntered)
        {
            if (!TryQuantity(_outputQuantity, out var output))
            {
                _problem = Missing("outputQuantity", "Enter a positive output quantity or leave it blank.");
                return;
            }

            if (_warehouseId is not { } warehouseId || _locationId is not { } locationId)
            {
                _problem = Missing("stock", "Choose a warehouse and a storage location for the output.");
                return;
            }

            var lotId = Guid.TryParse(_lotChoice, out var selectedLotId) ? selectedLotId : (Guid?)null;
            var newLotCode = _lotChoice == "new" && !string.IsNullOrWhiteSpace(_newLotCode)
                ? _newLotCode.Trim()
                : null;

            if (_lotChoice == "new" && newLotCode is null)
            {
                _problem = Missing("output.lotCode", "Enter the new lot code.");
                return;
            }

            var serialId = Guid.TryParse(_serialChoice, out var selectedSerialId)
                ? selectedSerialId
                : (Guid?)null;
            var newSerialCode = _serialChoice == "new" && !string.IsNullOrWhiteSpace(_newSerialCode)
                ? _newSerialCode.Trim()
                : null;

            if (_serialChoice == "new" && newSerialCode is null)
            {
                _problem = Missing("output.serialCode", "Enter the new serial code.");
                return;
            }

            DateTimeOffset? lotExpiresAt = null;

            if (_lotChoice == "new" && !string.IsNullOrWhiteSpace(_lotExpiresAt))
            {
                if (!DateOnly.TryParseExact(_lotExpiresAt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry))
                {
                    _problem = Missing("output.lotExpiresAt", "Enter a valid expiry date.");
                    return;
                }

                lotExpiresAt = new DateTimeOffset(expiry.ToDateTime(TimeOnly.MaxValue), TimeSpan.Zero);
            }

            outputs =
            [
                new
                {
                    itemId = Order.OutputItemId,
                    quantity = new { value = output, uom = Order.PlannedQuantity.Uom },
                    plannedOutputPercentage = (string?)null,
                    warehouseId,
                    storageLocationId = locationId,
                    lotId,
                    serialId,
                    lotCode = newLotCode,
                    lotExpiresAt,
                    serialCode = newSerialCode,
                },
            ];
        }

        List<object>? scrap = null;
        List<object>? loss = null;

        if (!string.IsNullOrWhiteSpace(_scrapQuantity))
        {
            if (!TryQuantity(_scrapQuantity, out var scrapQuantity))
            {
                _problem = Missing("scrap.quantity", "Enter a positive scrap or loss quantity, or leave it blank.");
                return;
            }

            if (string.IsNullOrWhiteSpace(_scrapReasonCode))
            {
                _problem = Missing("scrap.reasonCode", "Enter a reason code for the scrap or loss.");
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
        var consumptionDrafts = _consumptions.Where(line => !string.IsNullOrWhiteSpace(line.Quantity)).ToList();

        if (consumptionDrafts.Count > 0)
        {
            if (_consumptionWarehouseId is not { } consumptionWarehouseId || _consumptionLocationId is not { } consumptionLocationId)
            {
                _problem = Missing("consumptions.stock", "Choose a warehouse and storage location for material consumption.");
                return;
            }

            consumptions = [];

            foreach (var draft in consumptionDrafts)
            {
                if (!TryQuantity(draft.Quantity, out var consumptionQuantity))
                {
                    _problem = Missing("consumptions.quantity", "Enter a positive consumption quantity on every consumption line.");
                    return;
                }

                if (!int.TryParse(draft.OperationSequence, NumberStyles.Integer, CultureInfo.InvariantCulture, out var consumptionSequence) || consumptionSequence < 1)
                {
                    _problem = Missing("consumptions.operationSequence", "Enter an operation sequence of one or more on every consumption line.");
                    return;
                }

                var requirement = Order.MaterialRequirements.FirstOrDefault(x => x.Id == draft.MaterialLineId);

                consumptions.Add(new
                {
                    materialLineId = draft.MaterialLineId,
                    itemId = draft.ItemId,
                    operationSequence = consumptionSequence,
                    quantity = new { value = consumptionQuantity, uom = requirement?.RequiredQuantity.Uom ?? Order.PlannedQuantity.Uom },
                    warehouseId = consumptionWarehouseId,
                    storageLocationId = consumptionLocationId,
                    lotId = draft.LotId,
                    overrideReason = string.IsNullOrWhiteSpace(draft.OverrideReason) ? null : draft.OverrideReason.Trim(),
                });
            }
        }

        _busy = true;

        var result = await Api.PostAsync<ProductionReport>(
            $"production-orders/{Order.Id}/report",
            new
            {
                operationSequence = _sequence,
                startedQuantity = new { value = started, uom = Order.PlannedQuantity.Uom },
                completedQuantity = new { value = completed, uom = Order.PlannedQuantity.Uom },
                rejectedQuantity = new { value = rejected, uom = Order.PlannedQuantity.Uom },
                outputs,
                scrap,
                loss,
                consumptions,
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

        await OnRecorded.InvokeAsync($"Production report {result.Value.ReportNumber} recorded.");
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
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = "Required." });

    private sealed class ConsumptionDraft
    {
        public Guid MaterialLineId { get; set; }

        public Guid ItemId { get; set; }

        public string OperationSequence { get; set; } = "";

        public string Quantity { get; set; } = "";

        public Guid? LotId { get; set; }

        public string OverrideReason { get; set; } = "";
    }
}
