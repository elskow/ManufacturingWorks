using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class ProductionRunSheet
{
    [Inject] private ApiClient Api { get; set; } = default!;

    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public DateOnly Today { get; set; }

    [Parameter] public EventCallback<string> OnCompleted { get; set; }

    [Parameter] public EventCallback OnCancel { get; set; }

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private string? _blocked;
    private List<Warehouse> _warehouses = [];
    private List<StorageLocation> _locations = [];
    private Guid? _warehouseId;
    private Guid? _locationId;
    private Dictionary<Guid, Item> _itemById = [];
    private List<RunMaterial> _materials = [];
    private List<RunOperation> _operations = [];
    private List<RunOutput> _outputs = [];
    private bool _materialsPosted;
    private int _materialsPostedCount;
    private readonly string _runKey = Guid.NewGuid().ToString("N");

    private bool NothingToReport => _materials.Count == 0 && _operations.Count == 0 && _outputs.Count == 0;

    private bool OutputsPosted => _outputs.Count > 0 && _outputs.All(output => output.Posted);

    private bool HasProgress => _materialsPosted || _outputs.Any(output => output.Posted) || _operations.Any(operation => operation.Posted);

    protected override async Task OnInitializedAsync()
    {
        _itemById = Items.ToDictionary(item => item.Id);
        var outputItemIds = Order.OutputLines.Count > 0
            ? Order.OutputLines.Select(line => line.ItemId)
            : [Order.OutputItemId];
        var needsItems = Order.MaterialRequirements.Any(material => !_itemById.ContainsKey(material.ItemId))
            || outputItemIds.Any(itemId => !_itemById.ContainsKey(itemId))
            || !_itemById.ContainsKey(Order.OutputItemId);

        if (needsItems)
        {
            var items = await Api.GetAllAsync<Item>("items");

            if (!items.Ok || items.Value is null)
            {
                _problem = items.Problem;
                _loading = false;
                return;
            }

            _itemById = items.Value.ToDictionary(item => item.Id);
        }

        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={Order.LegalEntityId}");

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _problem = warehouses.Problem;
            _loading = false;
            return;
        }

        _warehouses = warehouses.Value
            .Where(warehouse => warehouse.Status == "active")
            .OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal)
            .ToList();
        _warehouseId = _warehouses.FirstOrDefault()?.Id;

        await LoadWarehouseAsync();
        BuildRunPlan();
        _loading = false;
    }

    private async Task LoadWarehouseAsync()
    {
        _locations = [];

        if (_warehouseId is not { } warehouseId)
        {
            return;
        }

        var locations = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!locations.Ok || locations.Value is null)
        {
            _problem = locations.Problem;
            return;
        }

        _locations = locations.Value
            .Where(location => location.Status == "active")
            .OrderBy(location => location.Code, StringComparer.Ordinal)
            .ToList();

        _locationId = _locations.FirstOrDefault(location => location.IsDefault)?.Id ?? _locations.FirstOrDefault()?.Id;
    }

    private void BuildRunPlan()
    {
        var orderQuantity = Order.PlannedQuantity.Amount;
        var orderUom = Order.PlannedQuantity.Uom;
        var tracked = new List<string>();

        _materials = Order.MaterialRequirements
            .Where(material => material.ConsumedQuantity.Amount < material.RequiredQuantity.Amount)
            .Select(material =>
            {
                var item = _itemById.GetValueOrDefault(material.ItemId);
                var lotTracked = string.Equals(item?.TrackingPolicy, "lot", StringComparison.Ordinal);
                var serialTracked = string.Equals(item?.TrackingPolicy, "serial", StringComparison.Ordinal);

                if (serialTracked)
                {
                    tracked.Add(item?.Name ?? item?.Code ?? UiText.T("a material"));
                }

                return new RunMaterial(
                    material.Id,
                    material.ItemId,
                    item?.Name ?? item?.Code ?? UiText.T("Material"),
                    material.RequiredQuantity.Amount,
                    material.ConsumedQuantity.Amount,
                    material.RequiredQuantity.Uom,
                    lotTracked)
                {
                    Quantity = SheetInputs.Quantity(material.RequiredQuantity.Amount - material.ConsumedQuantity.Amount),
                    LotCode = lotTracked ? $"{Order.OrderNumber}-{material.LineNumber}" : ""
                };
            })
            .ToList();

        _operations = Order.Operations
            .Where(operation => operation.CompletedQuantity.Amount + operation.RejectedQuantity.Amount <= 0)
            .Select(operation =>
            {
                var planned = operation.PlannedQuantity.Amount > 0
                    ? Math.Min(operation.PlannedQuantity.Amount, orderQuantity)
                    : orderQuantity;

                return new RunOperation(operation.Sequence, planned, orderUom);
            })
            .ToList();

        _outputs = [];
        var remainingOutput = orderQuantity - Order.OutputQuantity.Amount;

        if (Order.OutputLines.Count > 0)
        {
            if (remainingOutput > 0)
            {
                for (var index = 0; index < Order.OutputLines.Count; index++)
                {
                    var line = Order.OutputLines[index];
                    var outputItem = _itemById.GetValueOrDefault(line.ItemId);
                    var lotTracked = string.Equals(outputItem?.TrackingPolicy, "lot", StringComparison.Ordinal);
                    var serialTracked = string.Equals(outputItem?.TrackingPolicy, "serial", StringComparison.Ordinal);

                    if (serialTracked)
                    {
                        tracked.Add(outputItem?.Name ?? outputItem?.Code ?? UiText.T("an output item"));
                    }

                    var yieldPercentage = decimal.TryParse(line.PlannedYieldPercentage, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedYield)
                        ? parsedYield
                        : 0m;
                    var expected = decimal.Round(orderQuantity * yieldPercentage / 100m, 6, MidpointRounding.AwayFromZero);

                    if (expected <= 0)
                    {
                        continue;
                    }

                    _outputs.Add(new RunOutput(
                        index + 1,
                        line.ItemId,
                        outputItem?.Name ?? outputItem?.Code ?? UiText.T("Output"),
                        line.Uom,
                        expected,
                        lotTracked)
                    {
                        Quantity = SheetInputs.Quantity(expected),
                        LotCode = lotTracked ? $"{Order.OrderNumber}-OUT{(index == 0 ? "" : $"-{index + 1}")}" : "",
                    });
                }
            }
        }
        else if (remainingOutput > 0)
        {
            var outputItem = _itemById.GetValueOrDefault(Order.OutputItemId);
            var lotTracked = string.Equals(outputItem?.TrackingPolicy, "lot", StringComparison.Ordinal);
            var serialTracked = string.Equals(outputItem?.TrackingPolicy, "serial", StringComparison.Ordinal);

            if (serialTracked)
            {
                tracked.Add(outputItem?.Name ?? outputItem?.Code ?? UiText.T("the output item"));
            }

            _outputs.Add(new RunOutput(
                1,
                Order.OutputItemId,
                outputItem?.Name ?? outputItem?.Code ?? UiText.T("Output"),
                orderUom,
                remainingOutput,
                lotTracked)
            {
                Quantity = SheetInputs.Quantity(remainingOutput),
                LotCode = lotTracked ? $"{Order.OrderNumber}-OUT" : "",
            });
        }

        _blocked = tracked.Count == 0
            ? null
            : UiText.T("{0} is serial-tracked. Serial production output is posted from the Manufacturing page; this sheet covers non-serial runs.", string.Join(", ", tracked.Distinct(StringComparer.Ordinal)));
    }

    private async Task WarehouseChangedAsync()
    {
        _problem = null;

        if (_busy || HasProgress)
        {
            return;
        }

        await LoadWarehouseAsync();
    }

    private async Task PostRunAsync()
    {
        if (_busy || _blocked is not null)
        {
            return;
        }

        _problem = null;

        if (_warehouseId is not { } warehouseId || _locationId is not { } locationId)
        {
            _problem = Problem("FLOW_RUN_LOCATION_REQUIRED", UiText.T("Choose the warehouse and storage location used by this run."), "storageLocationId");
            return;
        }

        var materialLines = new List<(RunMaterial Material, decimal Quantity)>();

        foreach (var material in _materials)
        {
            if (!TryNonNegative(material.Quantity, out var quantity)
                || quantity > material.Required - material.Consumed)
            {
                _problem = Problem(
                    "FLOW_RUN_MATERIAL_QUANTITY_INVALID",
                    UiText.T("{0}: enter a quantity between 0 and the remaining {1} {2}.", material.Item, SheetInputs.Quantity(material.Required - material.Consumed), material.Uom),
                    "lines.quantity");
                return;
            }

            if (quantity > 0 && material.LotTracked && string.IsNullOrWhiteSpace(material.LotCode))
            {
                _problem = Problem("FLOW_RUN_LOT_REQUIRED", UiText.T("{0} is lot-tracked; enter the lot code issued to the order.", material.Item), "lines.lotCode");
                return;
            }

            if (quantity > 0)
            {
                materialLines.Add((material, quantity));
            }
        }

        var outputLines = new List<(RunOutput Output, decimal Quantity)>();

        foreach (var output in _outputs.Where(output => !output.Posted))
        {
            if (!TryNonNegative(output.Quantity, out var quantity)
                || quantity > output.MaxQuantity)
            {
                _problem = Problem(
                    "FLOW_RUN_OUTPUT_QUANTITY_INVALID",
                    UiText.T("{0}: enter an output quantity between 0 and {1} {2}.", output.Item, SheetInputs.Quantity(output.MaxQuantity), output.Uom),
                    "outputs.quantity");
                return;
            }

            if (quantity > 0 && output.LotTracked && string.IsNullOrWhiteSpace(output.LotCode))
            {
                _problem = Problem("FLOW_RUN_OUTPUT_LOT_REQUIRED", UiText.T("{0} is lot-tracked; enter the output lot code.", output.Item), "outputs.lotCode");
                return;
            }

            if (quantity > 0)
            {
                outputLines.Add((output, quantity));
            }
        }

        if (!_materialsPosted
            && materialLines.Count == 0
            && !_operations.Any(operation => !operation.Posted)
            && !OutputsPosted
            && outputLines.Count == 0)
        {
            _problem = Problem("FLOW_RUN_NOTHING_TO_POST", UiText.T("Enter a quantity for at least one material or output."), "lines.quantity");
            return;
        }

        _busy = true;

        if (!_materialsPosted && materialLines.Count > 0)
        {
            var lines = materialLines
                .Select(line => new
                {
                    materialLineId = line.Material.MaterialLineId,
                    quantity = new { value = SheetInputs.Quantity(line.Quantity), uom = line.Material.Uom },
                    warehouseId,
                    storageLocationId = locationId,
                    lotCode = line.Material.LotTracked ? line.Material.LotCode.Trim() : null
                })
                .ToList();

            var issued = await Api.PostAsync<ProductionReport>(
                $"production-orders/{Order.Id}/material-issue",
                new { lines },
                idempotencyKey: $"flow:production-material:{_runKey}",
                ifMatch: Order.Version);

            if (!issued.Ok)
            {
                _busy = false;
                _problem = issued.Problem;
                return;
            }

            if (issued.Value?.Consumptions is { Count: > 0 } consumedLines)
            {
                var sequence = Order.Operations.OrderBy(x => x.Sequence).FirstOrDefault()?.Sequence ?? 1;
                var consumed = await Api.PostAsync<ProductionReport>(
                    $"production-orders/{Order.Id}/report",
                    new
                    {
                        consumptions = consumedLines.Select(line => new
                        {
                            materialLineId = line.MaterialLineId,
                            itemId = line.ItemId,
                            operationSequence = sequence,
                            quantity = new { value = SheetInputs.Quantity(line.Quantity.Amount), uom = line.Quantity.Uom },
                            warehouseId,
                            storageLocationId = locationId,
                            lotId = line.LotId,
                        }),
                    },
                    idempotencyKey: $"flow:production-consumption:{_runKey}");

                if (!consumed.Ok)
                {
                    _busy = false;
                    _problem = consumed.Problem;
                    return;
                }
            }

            _materialsPosted = true;
            _materialsPostedCount = materialLines.Count;
        }

        foreach (var operation in _operations.Where(operation => !operation.Posted))
        {
            var reported = await Api.PostAsync<ProductionReport>(
                $"production-orders/{Order.Id}/report",
                new
                {
                    operationSequence = operation.Sequence,
                    startedQuantity = new { value = SheetInputs.Quantity(operation.Quantity), uom = operation.Uom },
                    completedQuantity = new { value = SheetInputs.Quantity(operation.Quantity), uom = operation.Uom },
                    rejectedQuantity = new { value = "0", uom = operation.Uom }
                },
                idempotencyKey: $"flow:production-operation:{_runKey}:{operation.Sequence}");

            if (!reported.Ok)
            {
                _busy = false;
                _problem = reported.Problem;
                return;
            }

            operation.Posted = true;
        }

        if (outputLines.Count > 0)
        {
            var reported = await Api.PostAsync<ProductionReport>(
                $"production-orders/{Order.Id}/report",
                new
                {
                    outputs = outputLines
                        .Select(line => new
                        {
                            itemId = line.Output.ItemId,
                            quantity = new { value = SheetInputs.Quantity(line.Quantity), uom = line.Output.Uom },
                            warehouseId,
                            storageLocationId = locationId,
                            lotCode = line.Output.LotTracked ? line.Output.LotCode.Trim() : null
                        })
                        .ToArray()
                },
                idempotencyKey: $"flow:production-output:{_runKey}");

            if (!reported.Ok)
            {
                _busy = false;
                _problem = reported.Problem;
                return;
            }

            foreach (var line in outputLines)
            {
                line.Output.Posted = true;
            }
        }

        _busy = false;

        var parts = new List<string>();
        var postedOperations = _operations.Count(operation => operation.Posted);

        if (_materialsPostedCount > 0)
        {
            parts.Add(_materialsPostedCount == 1
                ? UiText.T("{0} material line issued", _materialsPostedCount)
                : UiText.T("{0} material lines issued", _materialsPostedCount));
        }

        if (postedOperations > 0)
        {
            parts.Add(postedOperations == 1
                ? UiText.T("{0} operation reported", postedOperations)
                : UiText.T("{0} operations reported", postedOperations));
        }

        if (OutputsPosted)
        {
            parts.Add(UiText.T("output reported"));
        }

        await OnCompleted.InvokeAsync(UiText.T("{0} run posted: {1}.", Order.OrderNumber, string.Join(", ", parts)));
    }

    private async Task CancelAsync()
    {
        if (_busy)
        {
            return;
        }

        await OnCancel.InvokeAsync();
    }

    private static bool TryNonNegative(string? raw, out decimal value) =>
        decimal.TryParse(raw?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out value) && value >= 0;

    private static ApiProblem Problem(string code, string detail, string field) =>
        new(code, detail, 422, new Dictionary<string, string> { [field] = detail });

    private sealed class RunMaterial(
        Guid materialLineId,
        Guid itemId,
        string item,
        decimal required,
        decimal consumed,
        string uom,
        bool lotTracked)
    {
        public Guid MaterialLineId { get; } = materialLineId;

        public Guid ItemId { get; } = itemId;

        public string Item { get; } = item;

        public decimal Required { get; } = required;

        public decimal Consumed { get; } = consumed;

        public string Uom { get; } = uom;

        public bool LotTracked { get; } = lotTracked;

        public string Quantity { get; set; } = "";

        public string LotCode { get; set; } = "";
    }

    private sealed class RunOperation(int sequence, decimal quantity, string uom)
    {
        public int Sequence { get; } = sequence;

        public decimal Quantity { get; } = quantity;

        public string Uom { get; } = uom;

        public bool Posted { get; set; }
    }

    private sealed class RunOutput(int lineNumber, Guid itemId, string item, string uom, decimal maxQuantity, bool lotTracked)
    {
        public int LineNumber { get; } = lineNumber;

        public Guid ItemId { get; } = itemId;

        public string Item { get; } = item;

        public string Uom { get; } = uom;

        public decimal MaxQuantity { get; } = maxQuantity;

        public bool LotTracked { get; } = lotTracked;

        public string Quantity { get; set; } = "";

        public string LotCode { get; set; } = "";

        public bool Posted { get; set; }
    }
}
