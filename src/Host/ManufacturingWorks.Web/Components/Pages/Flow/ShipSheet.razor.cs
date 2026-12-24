using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using System.Globalization;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class ShipSheet
{
    [Parameter, EditorRequired] public SalesOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public DateOnly Today { get; set; }

    [Parameter] public EventCallback<string> OnCompleted { get; set; }

    [Parameter] public EventCallback OnCancel { get; set; }

    private bool _loading = true;
    private bool _busy;
    private ApiProblem? _problem;
    private string? _notice;
    private List<Warehouse> _warehouses = [];
    private List<StorageLocation> _locations = [];
    private Guid? _warehouseId;
    private string _shipDate = "";
    private List<ShipLine> _lines = [];
    private DeliveryRequest? _created;
    private string _deliveryKey = SheetInputs.NewKey("delivery");
    private bool _confirmAttempted;

    protected override async Task OnInitializedAsync()
    {
        _shipDate = (Today == default ? DateOnly.FromDateTime(DateTime.UtcNow) : Today).ToString("yyyy-MM-dd");

        var warehouses = await Api.GetAllAsync<Warehouse>($"warehouses?legalEntityId={Order.LegalEntityId}");

        if (!warehouses.Ok || warehouses.Value is null)
        {
            _problem = warehouses.Problem;
            _loading = false;
            return;
        }

        var orderWarehouses = Order.Lines.Select(line => line.WarehouseId).Distinct().ToHashSet();

        _warehouses = warehouses.Value
            .Where(warehouse => warehouse.Status == "active" && orderWarehouses.Contains(warehouse.Id))
            .OrderBy(warehouse => warehouse.Code, StringComparer.Ordinal)
            .ToList();

        _warehouseId = _warehouses
            .OrderByDescending(warehouse => Order.Lines.Count(line => line.WarehouseId == warehouse.Id && line.ReservedQuantity.Amount > 0))
            .Select(warehouse => (Guid?)warehouse.Id)
            .FirstOrDefault();

        await LoadWarehouseAsync();
        _loading = false;
    }

    private async Task LoadWarehouseAsync()
    {
        _locations = [];
        _lines = [];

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

        var fallbackLocation = _locations.FirstOrDefault(location => location.IsDefault)?.Id
            ?? _locations.FirstOrDefault()?.Id;

        _lines = Order.Lines
            .Where(line => line.WarehouseId == warehouseId && line.ReservedQuantity.Amount > 0)
            .Select(line => new ShipLine(
                line.Id,
                ItemName(line.ItemId),
                line.ReservedQuantity.Amount,
                line.Uom,
                line.LotId,
                line.StorageLocationId ?? fallbackLocation)
            {
                Quantity = SheetInputs.Quantity(line.ReservedQuantity.Amount)
            })
            .ToList();
    }

    private async Task WarehouseChangedAsync()
    {
        _problem = null;
        _notice = null;
        _created = null;
        _confirmAttempted = false;
        _deliveryKey = SheetInputs.NewKey("delivery");

        if (_busy)
        {
            return;
        }

        await LoadWarehouseAsync();
    }

    private string ItemName(Guid itemId) =>
        Items.FirstOrDefault(item => item.Id == itemId)?.Name
        ?? Items.FirstOrDefault(item => item.Id == itemId)?.Code
        ?? UiText.T("Item");

    private async Task ShipAsync()
    {
        if (_busy)
        {
            return;
        }

        _problem = null;
        _notice = null;

        if (_created is null)
        {
            if (!SheetInputs.TryDate(_shipDate, out var shipDate))
            {
                _problem = Problem("FLOW_SHIP_DATE_INVALID", UiText.T("Enter the ship date as yyyy-MM-dd."), "shipDate");
                return;
            }

            if (_warehouseId is not { } warehouseId)
            {
                _problem = Problem("FLOW_SHIP_WAREHOUSE_REQUIRED", UiText.T("Choose the warehouse that ships the order."), "warehouseId");
                return;
            }

            var lines = new List<object>();

            foreach (var line in _lines)
            {
                if (!TryNonNegative(line.Quantity, out var quantity) || quantity > line.Reserved)
                {
                    _problem = Problem(
                        "FLOW_SHIP_QUANTITY_INVALID",
                        UiText.T("{0}: enter a quantity between 0 and the reserved {1} {2}.", line.Item, SheetInputs.Quantity(line.Reserved), line.Uom),
                        "lines.quantity");
                    return;
                }

                if (quantity == 0)
                {
                    continue;
                }

                if (line.StorageLocationId is not { } locationId)
                {
                    _problem = Problem("FLOW_SHIP_LOCATION_MISSING", UiText.T("{0}: the warehouse has no storage location to issue from.", line.Item), "storageLocationId");
                    return;
                }

                lines.Add(new
                {
                    salesOrderLineId = line.SalesOrderLineId,
                    quantity = new { value = SheetInputs.Quantity(quantity), uom = line.Uom },
                    lotId = line.LotId,
                    storageLocationId = locationId
                });
            }

            if (lines.Count == 0)
            {
                _problem = Problem("FLOW_SHIP_LINES_REQUIRED", UiText.T("Enter a quantity for at least one reserved line."), "lines");
                return;
            }

            _busy = true;
            var created = await Api.PostAsync<DeliveryRequest>(
                "delivery-requests",
                new
                {
                    salesOrderId = Order.Id,
                    warehouseId,
                    shipDate = shipDate.ToString("yyyy-MM-dd"),
                    lines
                },
                idempotencyKey: _deliveryKey);

            _busy = false;

            if (!created.Ok || created.Value is null)
            {
                _problem = created.Problem;
                return;
            }

            _created = created.Value;
            _confirmAttempted = false;
        }

        if (_confirmAttempted)
        {
            var latest = await Api.GetAsync<DeliveryRequest>($"delivery-requests/{_created.Id}");

            if (!latest.Ok || latest.Value is null)
            {
                _problem = latest.Problem;
                return;
            }

            if (latest.Value.Status == "confirmed")
            {
                await OnCompleted.InvokeAsync(UiText.T("{0} shipped as {1}.", Order.OrderNumber, latest.Value.DeliveryRequestNumber));
                return;
            }

            _created = latest.Value;
        }

        _confirmAttempted = true;
        _busy = true;
        var confirmed = await Api.PostAsync<DeliveryRequest>(
            $"delivery-requests/{_created.Id}/confirm",
            null,
            idempotencyKey: $"flow:delivery-confirm:{_created.Id}:{_created.Version}",
            ifMatch: _created.Version);
        _busy = false;

        if (!confirmed.Ok || confirmed.Value is null)
        {
            _problem = confirmed.Problem;
            _notice = UiText.T("Delivery {0} exists but is still open. Fix the cause and press Confirm delivery, or confirm it later from Sales.", _created.DeliveryRequestNumber);
            return;
        }

        var message = UiText.T("{0} shipped as {1}.", Order.OrderNumber, confirmed.Value.DeliveryRequestNumber);
        await OnCompleted.InvokeAsync(message);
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
        decimal.TryParse(raw?.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0;

    private static ApiProblem Problem(string code, string detail, string field) =>
        new(code, detail, 422, new Dictionary<string, string> { [field] = detail });

    private sealed class ShipLine(
        Guid salesOrderLineId,
        string item,
        decimal reserved,
        string uom,
        Guid? lotId,
        Guid? storageLocationId)
    {
        public Guid SalesOrderLineId { get; } = salesOrderLineId;

        public string Item { get; } = item;

        public decimal Reserved { get; } = reserved;

        public string Uom { get; } = uom;

        public Guid? LotId { get; } = lotId;

        public Guid? StorageLocationId { get; } = storageLocationId;

        public string Quantity { get; set; } = "";
    }
}
