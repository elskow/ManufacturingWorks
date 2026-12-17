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
    private RunOutput? _output;
    private bool _materialsPosted;
    private int _materialsPostedCount;
    private bool _outputPosted;
    private readonly string _runKey = Guid.NewGuid().ToString("N");

    private bool NothingToReport => _materials.Count == 0 && _operations.Count == 0 && _output is null;

    private bool HasProgress => _materialsPosted || _outputPosted || _operations.Any(operation => operation.Posted);

    protected override async Task OnInitializedAsync()
    {
        _itemById = Items.ToDictionary(item => item.Id);
        var needsItems = Order.MaterialRequirements.Any(material => !_itemById.ContainsKey(material.ItemId))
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
                    tracked.Add(item?.Name ?? item?.Code ?? "a material");
                }

                return new RunMaterial(
                    material.Id,
                    material.ItemId,
                    item?.Name ?? item?.Code ?? "Material",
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

        var remainingOutput = orderQuantity - Order.OutputQuantity.Amount;
        _output = null;

        if (remainingOutput > 0)
        {
            var outputItem = _itemById.GetValueOrDefault(Order.OutputItemId);
            var lotTracked = string.Equals(outputItem?.TrackingPolicy, "lot", StringComparison.Ordinal);
            var serialTracked = string.Equals(outputItem?.TrackingPolicy, "serial", StringComparison.Ordinal);

            if (serialTracked)
            {
                tracked.Add(outputItem?.Name ?? outputItem?.Code ?? "the output item");
            }

            _output = new RunOutput(
                Order.OutputItemId,
                outputItem?.Name ?? outputItem?.Code ?? "Output",
                orderUom,
                lotTracked)
            {
                Quantity = SheetInputs.Quantity(remainingOutput),
                LotCode = lotTracked ? $"{Order.OrderNumber}-OUT" : ""
            };
        }

        _blocked = tracked.Count == 0
            ? null
            : $"{string.Join(", ", tracked.Distinct(StringComparer.Ordinal))} is serial-tracked. Serial production output is posted from the Manufacturing page; this sheet covers non-serial runs.";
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
            _problem = Problem("FLOW_RUN_LOCATION_REQUIRED", "Choose the warehouse and storage location used by this run.", "storageLocationId");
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
                    $"{material.Item}: enter a quantity between 0 and the remaining {SheetInputs.Quantity(material.Required - material.Consumed)} {material.Uom}.",
                    "lines.quantity");
                return;
            }

            if (quantity > 0 && material.LotTracked && string.IsNullOrWhiteSpace(material.LotCode))
            {
                _problem = Problem("FLOW_RUN_LOT_REQUIRED", $"{material.Item} is lot-tracked; enter the lot code issued to the order.", "lines.lotCode");
                return;
            }

            if (quantity > 0)
            {
                materialLines.Add((material, quantity));
            }
        }

        var outputQuantity = 0m;

        if (_output is { } output)
        {
            if (!TryNonNegative(output.Quantity, out outputQuantity)
                || outputQuantity > Order.PlannedQuantity.Amount - Order.OutputQuantity.Amount)
            {
                _problem = Problem(
                    "FLOW_RUN_OUTPUT_QUANTITY_INVALID",
                    $"Enter an output quantity between 0 and the remaining {SheetInputs.Quantity(Order.PlannedQuantity.Amount - Order.OutputQuantity.Amount)} {output.Uom}.",
                    "outputs.quantity");
                return;
            }

            if (outputQuantity > 0 && output.LotTracked && string.IsNullOrWhiteSpace(output.LotCode))
            {
                _problem = Problem("FLOW_RUN_OUTPUT_LOT_REQUIRED", $"{output.Item} is lot-tracked; enter the output lot code.", "outputs.lotCode");
                return;
            }
        }

        if (!_materialsPosted
            && materialLines.Count == 0
            && !_operations.Any(operation => !operation.Posted)
            && !_outputPosted
            && outputQuantity == 0)
        {
            _problem = Problem("FLOW_RUN_NOTHING_TO_POST", "Enter a quantity for at least one material or output.", "lines.quantity");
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
                idempotencyKey: $"flow:production-material:{_runKey}");

            if (!issued.Ok)
            {
                _busy = false;
                _problem = issued.Problem;
                return;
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

        if (!_outputPosted && _output is { } outputRow && outputQuantity > 0)
        {
            var reported = await Api.PostAsync<ProductionReport>(
                $"production-orders/{Order.Id}/report",
                new
                {
                    outputs = new[]
                    {
                        new
                        {
                            itemId = outputRow.ItemId,
                            quantity = new { value = SheetInputs.Quantity(outputQuantity), uom = outputRow.Uom },
                            warehouseId,
                            storageLocationId = locationId,
                            lotCode = outputRow.LotTracked ? outputRow.LotCode.Trim() : null
                        }
                    }
                },
                idempotencyKey: $"flow:production-output:{_runKey}");

            if (!reported.Ok)
            {
                _busy = false;
                _problem = reported.Problem;
                return;
            }

            _outputPosted = true;
        }

        _busy = false;

        var parts = new List<string>();
        var postedOperations = _operations.Count(operation => operation.Posted);

        if (_materialsPostedCount > 0)
        {
            parts.Add($"{_materialsPostedCount} material {(_materialsPostedCount == 1 ? "line" : "lines")} issued");
        }

        if (postedOperations > 0)
        {
            parts.Add($"{postedOperations} {(postedOperations == 1 ? "operation" : "operations")} reported");
        }

        if (_outputPosted)
        {
            parts.Add("output reported");
        }

        await OnCompleted.InvokeAsync($"{Order.OrderNumber} run posted: {string.Join(", ", parts)}.");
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

    private sealed class RunOutput(Guid itemId, string item, string uom, bool lotTracked)
    {
        public Guid ItemId { get; } = itemId;

        public string Item { get; } = item;

        public string Uom { get; } = uom;

        public bool LotTracked { get; } = lotTracked;

        public string Quantity { get; set; } = "";

        public string LotCode { get; set; } = "";
    }
}
