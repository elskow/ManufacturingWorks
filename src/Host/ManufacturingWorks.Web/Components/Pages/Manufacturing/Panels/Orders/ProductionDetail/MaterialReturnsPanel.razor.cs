using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Manufacturing.Panels.Orders.ProductionDetail;

public partial class MaterialReturnsPanel
{
    [Parameter, EditorRequired] public ProductionOrder Order { get; set; } = default!;

    [Parameter] public IReadOnlyList<Item> Items { get; set; } = [];

    [Parameter] public IEnumerable<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public bool IsOpen { get; set; }

    [Parameter] public int OpenRequest { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback<string> OnChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> OnProblem { get; set; }

    [Parameter] public EventCallback Closed { get; set; }

    [Inject] private ApiClient Api { get; set; } = default!;

    private int _openRequestSeen = -1;
    private string _returnReason = "";
    private List<MaterialReturnDraft> _returnLines = [];
    private Dictionary<Guid, List<LotView>> _returnLots = [];
    private Dictionary<Guid, List<SerialView>> _returnSerials = [];
    private Guid? _returnWarehouseId;
    private Guid? _returnLocationId;
    private List<StorageLocation> _returnLocations = [];

    protected override async Task OnParametersSetAsync()
    {
        if (IsOpen && OpenRequest != _openRequestSeen)
        {
            _openRequestSeen = OpenRequest;
            await InitializeReturnAsync();
        }
    }

    private async Task InitializeReturnAsync()
    {
        _returnReason = "";
        _returnWarehouseId = null;
        _returnLocationId = null;
        _returnLocations = [];
        _returnLines = [new MaterialReturnDraft()];
        _returnLots = [];
        _returnSerials = [];

        foreach (var itemId in Order.MaterialRequirements.Select(x => x.ItemId).Distinct())
        {
            _returnLots[itemId] = await Api.GetLotsAsync(itemId);
            _returnSerials[itemId] = await Api.GetSerialsAsync(itemId);
        }
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task AbortReturnAsync()
    {
        _returnReason = "";
        _returnLines = [];
        _returnLocations = [];
        _returnWarehouseId = null;
        _returnLocationId = null;
        await Closed.InvokeAsync();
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
            await OnProblem.InvokeAsync(result.Problem);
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
            await OnProblem.InvokeAsync(Missing("reason", UiText.T("Say why the issued material is being returned.")));
            return;
        }

        if (_returnWarehouseId is not { } warehouseId || _returnLocationId is not { } locationId)
        {
            await OnProblem.InvokeAsync(Missing("return", UiText.T("Choose a warehouse and storage location for the returned material.")));
            return;
        }

        var lines = new List<object>();

        for (var index = 0; index < _returnLines.Count; index++)
        {
            var line = _returnLines[index];

            if (line.MaterialLineId is not { } materialLineId)
            {
                await OnProblem.InvokeAsync(Missing($"lines.{index}.materialLineId", UiText.T("Choose a material line for every return line.")));
                return;
            }

            if (string.IsNullOrWhiteSpace(line.Uom))
            {
                await OnProblem.InvokeAsync(Missing($"lines.{index}.uom", UiText.T("Enter the return unit of measure.")));
                return;
            }

            if (!decimal.TryParse(line.Quantity.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0m)
            {
                await OnProblem.InvokeAsync(Missing($"lines.{index}.quantity", UiText.T("Enter a positive return quantity.")));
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
            await OnProblem.InvokeAsync(Missing("lines", UiText.T("Add at least one material return line.")));
            return;
        }

        await OnProblem.InvokeAsync(null);
        await SetBusyAsync(true);

        var result = await Api.PostAsync<MaterialReturn>(
            $"production-orders/{Order.Id}/material-returns",
            new
            {
                lines,
                reason = _returnReason.Trim(),
            },
            idempotencyKey: NewKey("material_return"),
            ifMatch: Order.Version);

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await OnProblem.InvokeAsync(result.Problem);
            return;
        }

        await AbortReturnAsync();
        await OnChanged.InvokeAsync(UiText.T("Material return {0} recorded.", result.Value.ReturnNumber));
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

    private string ItemLabel(Guid itemId)
    {
        var item = Items.FirstOrDefault(x => x.Id == itemId);
        return item is null ? ShortId(itemId) : $"{item.Code} · {item.Name}";
    }

    private static string NewKey(string kind) =>
        $"web:{kind}:{Guid.NewGuid():N}:1";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });

    private sealed class MaterialReturnDraft
    {
        public Guid? MaterialLineId { get; set; }

        public string Quantity { get; set; } = "";

        public string Uom { get; set; } = "";

        public Guid? LotId { get; set; }

        public Guid? SerialId { get; set; }

        public string Reason { get; set; } = "";
    }

    private static string ShortId(Guid? id) =>
        id is null ? UiText.T("None") : id.Value.ToString()[..8];
}
