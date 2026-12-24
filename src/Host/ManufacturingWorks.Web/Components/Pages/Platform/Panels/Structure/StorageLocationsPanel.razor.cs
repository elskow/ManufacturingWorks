using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using ManufacturingWorks.Web;
using ManufacturingWorks.Web.Components;
using ManufacturingWorks.Web.Components.Layout;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;


namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Structure;

public partial class StorageLocationsPanel
{
    [Parameter] public bool Active { get; set; }

    [Parameter] public EventCallback<StructureNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<string> OnReload { get; set; }

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyDictionary<Guid, List<StorageLocation>> LocationsByWarehouse { get; set; } = new Dictionary<Guid, List<StorageLocation>>();

    [Parameter] public int LocationTotal { get; set; }

    [Parameter] public Guid? SelectedWarehouseId { get; set; }

    [Parameter] public EventCallback<Guid?> SelectedWarehouseIdChanged { get; set; }

    private bool _busy;
    private string _locationFilter = "";

    private Guid? _newLocationWarehouseId;
    private string _newLocationCode = "";
    private string _newLocationName = "";
    private ApiProblem? _locationFormProblem;

    private StorageLocation? _editingLocation;
    private ApiProblem? _editLocationProblem;

    private string _editLocationName = "";
    private string _editLocationZone = "";
    private int _editLocationPutawayPriority;
    private int _editLocationPickPriority;

    private bool HasActiveWarehouse => Warehouses.Any(x => x.Status == "active");

    protected override void OnParametersSet()
    {
        var activeIds = Warehouses.Where(x => x.Status == "active").Select(x => x.Id).ToHashSet();

        if (_newLocationWarehouseId is null || !activeIds.Contains(_newLocationWarehouseId.Value))
        {
            _newLocationWarehouseId = SelectedWarehouseId is { } selected && activeIds.Contains(selected)
                ? selected
                : Warehouses.FirstOrDefault(x => x.Status == "active")?.Id;
        }
    }

    private IReadOnlyList<StorageLocation> SelectedLocations =>
        SelectedWarehouseId is { } warehouseId && LocationsByWarehouse.TryGetValue(warehouseId, out var locations)
            ? locations
            : [];

    private IReadOnlyList<StorageLocation> FilteredLocations
    {
        get
        {
            var locations = SelectedLocations;
            var token = _locationFilter.Trim();

            if (token.Length == 0)
            {
                return locations;
            }

            return locations
                .Where(location => Contains(token, location.Code, location.Name, WarehouseLabel(location.WarehouseId), Display.Label(location.Status), location.IsDefault ? "default" : ""))
                .ToList();
        }
    }

    private void WarehouseSelectionChanged()
    {
        _locationFilter = "";
    }

    private async Task CreateLocationAsync()
    {
        _busy = true;
        _locationFormProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

        if (_newLocationWarehouseId is not { } warehouseId)
        {
            _locationFormProblem = Missing("warehouseId", UiText.T("Choose an active warehouse."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<StorageLocation>($"warehouses/{warehouseId}/storage-locations", new
        {
            code = _newLocationCode.Trim(),
            name = NullIfEmpty(_newLocationName),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _locationFormProblem = result.Problem;
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Storage location {0} created.", result.Value.Code)));
        _newLocationCode = "";
        _newLocationName = "";
        await SelectedWarehouseIdChanged.InvokeAsync(result.Value.WarehouseId);
        _locationFilter = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-storage-location");
        await OnReload.InvokeAsync("locations");
    }

    private async Task StartEditLocation(StorageLocation location)
    {
        ClearEdit();
        _editingLocation = location;
        _editLocationName = location.Name;
        _editLocationZone = location.Zone ?? "";
        _editLocationPutawayPriority = location.PutawayPriority;
        _editLocationPickPriority = location.PickPriority;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
    }

    private void CloseEdit()
    {
        if (_busy)
        {
            return;
        }

        ClearEdit();
    }

    private void ClearEdit()
    {
        _editingLocation = null;
        _editLocationProblem = null;
    }

    private async Task SaveLocationAsync()
    {
        if (_editingLocation is not { } location)
        {
            return;
        }

        _busy = true;
        _editLocationProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

        var result = await Api.PatchAsync<StorageLocation>(
            $"storage-locations/{location.Id}",
            new
            {
                name = _editLocationName.Trim(),
                zone = _editLocationZone.Trim(),
                putawayPriority = _editLocationPutawayPriority,
                pickPriority = _editLocationPickPriority,
            },
            location.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editLocationProblem = result.Problem;
            return;
        }

        ClearEdit();
        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Storage location {0} updated.", result.Value.Code)));
        await OnReload.InvokeAsync("locations");
    }

    private async Task DeactivateLocationAsync(StorageLocation location)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PostAsync<StorageLocation>($"storage-locations/{location.Id}/deactivate", ifMatch: location.Version);
        _busy = false;

        if (!result.Ok)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Storage location {0} deactivated.", location.Code)));
        await OnReload.InvokeAsync("locations");
    }

    private async Task ReactivateLocationAsync(StorageLocation location)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PatchAsync<StorageLocation>(
            $"storage-locations/{location.Id}",
            new { status = "active" },
            location.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Storage location {0} reactivated.", location.Code)));
        await OnReload.InvokeAsync("all");
    }

    private string DeactivateLocationPrompt(StorageLocation location) =>
        UiText.T("Deactivate storage location {0} · {1} in warehouse {2}? It will no longer be available for stock movements; the default location of an active warehouse cannot be deactivated.", location.Code, location.Name, WarehouseLabel(location.WarehouseId));

    private string WarehouseLabel(Guid id) =>
        Warehouses.FirstOrDefault(x => x.Id == id) is { } warehouse ? $"{warehouse.Code} · {warehouse.Name}" : UiText.T("Unassigned");

    private int LocationCount(Guid warehouseId) =>
        LocationsByWarehouse.TryGetValue(warehouseId, out var locations) ? locations.Count : 0;

    private string LocationCountLabel(Guid warehouseId)
    {
        var count = LocationCount(warehouseId);
        return UiText.T(count == 1 ? "{0} location" : "{0} locations", count);
    }

    private static bool Contains(string token, params string?[] values) =>
        values.Any(value => value is not null && value.Contains(token, StringComparison.OrdinalIgnoreCase));

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? FieldMessage(ApiProblem? problem, string field)
    {
        if (problem is null || !problem.Fields.TryGetValue(field, out var value))
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(value) && value.Any(char.IsWhiteSpace))
        {
            return value;
        }

        return string.IsNullOrWhiteSpace(problem.Detail) ? UiText.T("Check this field.") : problem.Detail;
    }

    private static string? Invalid(ApiProblem? problem, string field) =>
        problem?.Fields.ContainsKey(field) == true ? "true" : null;


    private static string? DescribedBy(string? hintId, string errorId, ApiProblem? problem, string field) =>
        Invalid(problem, field) is null
            ? hintId
            : hintId is null
                ? errorId
                : $"{hintId} {errorId}";

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = UiText.T("Required.") });
}
