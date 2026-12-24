using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders.ProductionDetail;

public partial class MaterialIssuesPanel
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IEnumerable<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public bool CanMaterialRequest { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback<string> OnChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private ProductionOrder? _preparedOrder;
    private List<StorageLocation> _stockLocations = [];
    private Guid? _stockWarehouseId;
    private Guid? _stockLocationId;
    private List<MaterialIssueDraft> _issueLines = [];
    private Dictionary<Guid, List<LotView>> _issueLots = [];
    private Dictionary<Guid, List<SerialView>> _issueSerials = [];

    protected override async Task OnParametersSetAsync()
    {
        if (ReferenceEquals(_preparedOrder, Order))
        {
            return;
        }

        _preparedOrder = Order;
        await PrepareIssueAsync();
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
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
    }

    private async Task LoadStockLocationsAsync(Guid warehouseId)
    {
        _stockLocations = [];
        _stockLocationId = null;

        var result = await Api.GetAllAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations");

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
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
            await OnProblem.InvokeAsync(Missing("stock", UiText.T("Choose a warehouse and a storage location for the issue.")));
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
                await OnProblem.InvokeAsync(Missing("issue.quantity", UiText.T("Enter a positive quantity on every issue line.")));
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
            await OnProblem.InvokeAsync(Missing("issue.lines", UiText.T("Nothing remains to issue for this order.")));
            return;
        }

        await SetBusyAsync(true);

        var result = await Api.PostAsync<ProductionReport>(
            $"production-orders/{Order.Id}/material-issue",
            new { lines },
            idempotencyKey: NewKey("material_issue"),
            ifMatch: Order.Version);

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        await OnChanged.InvokeAsync(UiText.T("Material issue {0} recorded.", result.Value.ReportNumber));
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

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];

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
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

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
}
