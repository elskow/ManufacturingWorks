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

public partial class WarehousesPanel
{
    [Parameter] public bool Active { get; set; }

    [Parameter] public EventCallback<StructureNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<string> OnReload { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public IReadOnlyList<Facility> Facilities { get; set; } = [];

    [Parameter] public IReadOnlyList<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public EventCallback<Guid> OnWarehouseCreated { get; set; }

    private bool _busy;
    private string _warehouseFilter = "";

    private Guid? _newWarehouseFacilityId;
    private string _newWarehouseCode = "";
    private string _newWarehouseName = "";
    private ApiProblem? _warehouseFormProblem;

    private Warehouse? _editingWarehouse;
    private ApiProblem? _editWarehouseProblem;

    private string _editWarehouseName = "";
    private Guid? _editWarehouseFacilityId;

    private bool HasActiveFacility => Facilities.Any(x => x.Status == "active");

    private IReadOnlyList<Warehouse> FilteredWarehouses
    {
        get
        {
            var token = _warehouseFilter.Trim();

            if (token.Length == 0)
            {
                return Warehouses;
            }

            return Warehouses
                .Where(warehouse => Contains(token, warehouse.Code, warehouse.Name, EntityLabel(warehouse.LegalEntityId), FacilityLabel(warehouse.FacilityId), Display.Label(warehouse.Status)))
                .ToList();
        }
    }

    private async Task CreateWarehouseAsync()
    {
        _busy = true;
        _warehouseFormProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

        if (_newWarehouseFacilityId is not { } facilityId)
        {
            _warehouseFormProblem = Missing("facilityId", UiText.T("Choose an active facility."));
            _busy = false;
            return;
        }

        var facility = Facilities.FirstOrDefault(x => x.Id == facilityId);

        if (facility is null)
        {
            _warehouseFormProblem = Missing("facilityId", UiText.T("The facility is no longer in this list."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<Warehouse>("warehouses", new
        {
            facilityId,
            legalEntityId = facility.LegalEntityId,
            code = _newWarehouseCode.Trim(),
            name = _newWarehouseName.Trim(),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _warehouseFormProblem = result.Problem;
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Warehouse {0} created with its default storage location.", result.Value.Code)));
        _newWarehouseCode = "";
        _newWarehouseName = "";
        await OnWarehouseCreated.InvokeAsync(result.Value.Id);
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-warehouse");
        await OnReload.InvokeAsync("all");
    }

    private async Task StartEditWarehouse(Warehouse warehouse)
    {
        ClearEdit();
        _editingWarehouse = warehouse;
        _editWarehouseName = warehouse.Name;
        _editWarehouseFacilityId = warehouse.FacilityId;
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
        _editingWarehouse = null;
        _editWarehouseProblem = null;
    }

    private async Task SaveWarehouseAsync()
    {
        if (_editingWarehouse is not { } warehouse)
        {
            return;
        }

        _busy = true;
        _editWarehouseProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

        var result = await Api.PatchAsync<Warehouse>(
            $"warehouses/{warehouse.Id}",
            new Dictionary<string, object?>
            {
                ["name"] = _editWarehouseName.Trim(),
                ["facilityId"] = _editWarehouseFacilityId,
            },
            warehouse.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editWarehouseProblem = result.Problem;
            return;
        }

        ClearEdit();
        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Warehouse {0} updated.", result.Value.Code)));
        await OnReload.InvokeAsync("warehouses");
    }

    private async Task DeactivateWarehouseAsync(Warehouse warehouse)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PostAsync<Warehouse>($"warehouses/{warehouse.Id}/deactivate", ifMatch: warehouse.Version);
        _busy = false;

        if (!result.Ok)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Warehouse {0} deactivated.", warehouse.Code)));
        await OnReload.InvokeAsync("all");
    }

    private async Task ReactivateWarehouseAsync(Warehouse warehouse)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PatchAsync<Warehouse>(
            $"warehouses/{warehouse.Id}",
            new { status = "active" },
            warehouse.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Warehouse {0} reactivated with its default storage location.", warehouse.Code)));
        await OnReload.InvokeAsync("all");
    }

    private static string DeactivateWarehousePrompt(Warehouse warehouse) =>
        UiText.T("Deactivate warehouse {0} · {1}? It must have no active storage locations other than its default; the default location deactivates with the warehouse and is restored on reactivation.", warehouse.Code, warehouse.Name);

    private string EntityLabel(Guid id) =>
        Entities.FirstOrDefault(x => x.Id == id) is { } entity ? $"{entity.Code} · {entity.Name}" : UiText.T("Unassigned");

    private string FacilityLabel(Guid? id) =>
        id is { } facilityId && Facilities.FirstOrDefault(x => x.Id == facilityId) is { } facility
            ? $"{facility.Code} · {facility.Name}"
            : UiText.T("Unassigned");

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
