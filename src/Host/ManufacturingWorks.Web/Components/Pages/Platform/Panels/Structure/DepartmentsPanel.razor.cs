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

public partial class DepartmentsPanel
{
    [Parameter] public bool Active { get; set; }

    [Parameter] public EventCallback<StructureNotice> OnNotice { get; set; }

    [Parameter] public EventCallback<string> OnReload { get; set; }

    [Parameter] public IReadOnlyList<LegalEntity> Entities { get; set; } = [];

    [Parameter] public IReadOnlyList<Facility> Facilities { get; set; } = [];

    [Parameter] public IReadOnlyList<Department> Departments { get; set; } = [];

    private bool _busy;
    private string _departmentFilter = "";
    private Guid? _departmentEntityFilter;
    private Guid? _departmentFacilityFilter;

    private Guid? _newDepartmentEntityId;
    private Guid? _newDepartmentFacilityId;
    private string _newDepartmentCode = "";
    private string _newDepartmentName = "";
    private string _newDepartmentCostCenter = "";
    private ApiProblem? _departmentFormProblem;

    private Department? _editingDepartment;
    private ApiProblem? _editDepartmentProblem;

    private string _editDepartmentName = "";
    private string _editDepartmentCostCenter = "";
    private Guid? _editDepartmentFacilityId;

    private bool HasActiveEntity => Entities.Any(x => x.Status == "active");

    private IReadOnlyList<Department> FilteredDepartments
    {
        get
        {
            var token = _departmentFilter.Trim();

            return Departments
                .Where(department => _departmentEntityFilter is null || department.LegalEntityId == _departmentEntityFilter)
                .Where(department => _departmentFacilityFilter is null || department.FacilityId == _departmentFacilityFilter)
                .Where(department => token.Length == 0 || Contains(token, department.Code, department.Name, department.CostCenterCode, EntityLabel(department.LegalEntityId), DepartmentFacilityLabel(department.FacilityId), Display.Label(department.Status)))
                .ToList();
        }
    }

    private IReadOnlyList<Facility> DepartmentFilterFacilities =>
        _departmentEntityFilter is { } entityId
            ? Facilities.Where(facility => facility.LegalEntityId == entityId).ToList()
            : Facilities;

    private IReadOnlyList<Facility> NewDepartmentFacilities =>
        _newDepartmentEntityId is { } entityId
            ? Facilities.Where(facility => facility.Status == "active" && facility.LegalEntityId == entityId).ToList()
            : [];

    private async Task CreateDepartmentAsync()
    {
        _busy = true;
        _departmentFormProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

        if (_newDepartmentEntityId is not { } entityId)
        {
            _departmentFormProblem = Missing("legalEntityId", UiText.T("Choose a legal entity."));
            _busy = false;
            return;
        }

        var result = await Api.PostAsync<Department>("departments", new
        {
            legalEntityId = entityId,
            facilityId = _newDepartmentFacilityId,
            code = _newDepartmentCode.Trim(),
            name = _newDepartmentName.Trim(),
            costCenterCode = NullIfEmpty(_newDepartmentCostCenter),
        });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _departmentFormProblem = result.Problem;
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Department {0} created.", result.Value.Code)));
        _newDepartmentCode = "";
        _newDepartmentName = "";
        _newDepartmentCostCenter = "";
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "create-department");
        await OnReload.InvokeAsync("departments");
    }

    private async Task StartEditDepartment(Department department)
    {
        ClearEdit();
        _editingDepartment = department;
        _editDepartmentName = department.Name;
        _editDepartmentCostCenter = department.CostCenterCode ?? "";
        _editDepartmentFacilityId = department.FacilityId;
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
        _editingDepartment = null;
        _editDepartmentProblem = null;
    }

    private async Task SaveDepartmentAsync()
    {
        if (_editingDepartment is not { } department)
        {
            return;
        }

        _busy = true;
        _editDepartmentProblem = null;
        await OnNotice.InvokeAsync(new StructureNotice(null, null));

        var result = await Api.PatchAsync<Department>(
            $"departments/{department.Id}",
            new Dictionary<string, object?>
            {
                ["name"] = _editDepartmentName.Trim(),
                ["costCenterCode"] = NullIfEmpty(_editDepartmentCostCenter),
                ["facilityId"] = _editDepartmentFacilityId,
            },
            department.Version);

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _editDepartmentProblem = result.Problem;
            return;
        }

        ClearEdit();
        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Department {0} updated.", result.Value.Code)));
        await OnReload.InvokeAsync("departments");
    }

    private async Task DeactivateDepartmentAsync(Department department)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PostAsync<Department>($"departments/{department.Id}/deactivate", ifMatch: department.Version);
        _busy = false;

        if (!result.Ok)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Department {0} deactivated.", department.Code)));
        await OnReload.InvokeAsync("departments");
    }

    private async Task ReactivateDepartmentAsync(Department department)
    {
        await OnNotice.InvokeAsync(new StructureNotice(null, null));
        _busy = true;
        var result = await Api.PatchAsync<Department>(
            $"departments/{department.Id}",
            new { status = "active" },
            department.Version);
        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            await OnNotice.InvokeAsync(new StructureNotice(result.Problem, null));
            return;
        }

        await OnNotice.InvokeAsync(new StructureNotice(null, UiText.T("Department {0} reactivated.", department.Code)));
        await OnReload.InvokeAsync("all");
    }

    private static string DeactivateDepartmentPrompt(Department department) =>
        UiText.T("Deactivate department {0} · {1}? It stays in history and inactive departments cannot be selected on new documents.", department.Code, department.Name);

    private string EntityLabel(Guid id) =>
        Entities.FirstOrDefault(x => x.Id == id) is { } entity ? $"{entity.Code} · {entity.Name}" : UiText.T("Unassigned");

    private string FacilityLabel(Guid? id) =>
        id is { } facilityId && Facilities.FirstOrDefault(x => x.Id == facilityId) is { } facility
            ? $"{facility.Code} · {facility.Name}"
            : UiText.T("Unassigned");

    private string DepartmentFacilityLabel(Guid? id) =>
        id is { } facilityId ? FacilityLabel(facilityId) : UiText.T("Legal entity-wide");

    private void DepartmentEntityFilterChanged()
    {
        if (_departmentFacilityFilter is { } facilityId
            && Facilities.FirstOrDefault(x => x.Id == facilityId)?.LegalEntityId != _departmentEntityFilter)
        {
            _departmentFacilityFilter = null;
        }
    }

    private void NewDepartmentEntityChanged()
    {
        if (_newDepartmentFacilityId is { } facilityId
            && Facilities.FirstOrDefault(x => x.Id == facilityId)?.LegalEntityId != _newDepartmentEntityId)
        {
            _newDepartmentFacilityId = null;
        }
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
