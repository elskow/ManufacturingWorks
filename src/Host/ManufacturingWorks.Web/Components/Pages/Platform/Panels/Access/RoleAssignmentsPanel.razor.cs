using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Access;

public partial class RoleAssignmentsPanel
{
    [Parameter] public Membership? Membership { get; set; }

    [Parameter] public IEnumerable<Role> InviteRoles { get; set; } = [];

    [Parameter] public List<Organization> Organizations { get; set; } = [];

    [Parameter] public List<LegalEntity> LegalEntities { get; set; } = [];

    [Parameter] public List<Facility> Facilities { get; set; } = [];

    [Parameter] public List<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<string> AssignableScopeTypes { get; set; } = [];

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback ReloadRequested { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    private List<RoleAssignment> _assignments = [];
    private bool _assignmentsLoading;
    private ApiProblem? _assignmentProblem;
    private string _assignmentRoleCode = "";
    private string _assignmentScopeType = "organization";
    private Guid? _assignmentScopeId;
    private Guid? _loadedMembershipId;

    private IReadOnlyList<(Guid Id, string Label)> AssignmentScopeOptions =>
        _assignmentScopeType switch
        {
            "organization" => Organizations
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "legal_entity" => LegalEntities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "facility" => Facilities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "warehouse" => Warehouses
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            _ => []
        };

    protected override async Task OnParametersSetAsync()
    {
        if (Membership?.Id == _loadedMembershipId)
        {
            return;
        }

        _loadedMembershipId = Membership?.Id;
        _assignments = [];
        _assignmentProblem = null;
        _assignmentRoleCode = InviteRoles
            .OrderBy(role => role.Permissions.Count)
            .ThenBy(role => role.Name, StringComparer.Ordinal)
            .FirstOrDefault()?.Code ?? "";
        _assignmentScopeType = "organization";
        _assignmentScopeId = null;

        if (Membership is not null)
        {
            await LoadAssignmentsAsync();
        }
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task LoadAssignmentsAsync()
    {
        if (Membership?.Id is not { } membershipId)
        {
            _assignments = [];
            return;
        }

        _assignmentsLoading = true;
        _assignmentProblem = null;
        _assignments = [];
        var result = await Api.GetAllAsync<RoleAssignment>($"role-assignments?membershipId={membershipId}");
        _assignmentsLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _assignmentProblem = result.Problem;
            return;
        }

        _assignments = result.Value
            .OrderBy(x => x.RoleCode, StringComparer.Ordinal)
            .ThenBy(x => x.ScopeType, StringComparer.Ordinal)
            .ToList();
    }

    private void AssignmentScopeTypeChanged()
    {
        _assignmentScopeId = null;
        _assignmentProblem = null;
    }

    private async Task CreateAssignmentAsync()
    {
        _assignmentProblem = null;

        if (Membership is not { } membership)
        {
            return;
        }

        if (!InviteRoles.Any(role => string.Equals(role.Code, _assignmentRoleCode, StringComparison.OrdinalIgnoreCase)))
        {
            _assignmentProblem = Missing("roleCode", UiText.T("Choose a role for the assignment."));
            return;
        }

        if (!AssignableScopeTypes.Contains(_assignmentScopeType, StringComparer.Ordinal))
        {
            _assignmentProblem = Missing("scopeType", UiText.T("Choose a scope type."));
            return;
        }

        if (_assignmentScopeId is null)
        {
            _assignmentProblem = Missing("scopeId", UiText.T("Choose a scope for the assignment."));
            return;
        }

        await SetBusyAsync(true);

        var result = await Api.PostAsync<RoleAssignment>(
            "role-assignments",
            new
            {
                userId = membership.UserId,
                membershipId = membership.Id,
                roleCode = _assignmentRoleCode,
                scopeType = _assignmentScopeType,
                scopeId = _assignmentScopeId,
            });

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            _assignmentProblem = result.Problem;
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Role {0} assigned at {1}.", RoleName(result.Value.RoleCode), AssignmentScopeLabel(result.Value)));
        _assignmentScopeId = null;
        await ReloadRequested.InvokeAsync();
        await LoadAssignmentsAsync();
    }

    private async Task DeleteAssignmentAsync(RoleAssignment assignment)
    {
        _assignmentProblem = null;
        await SetBusyAsync(true);

        var result = await Api.DeleteAsync($"role-assignments/{assignment.Id}");

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            _assignmentProblem = result.Problem;
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Role {0} at {1} removed.", RoleName(assignment.RoleCode), AssignmentScopeLabel(assignment)));
        await ReloadRequested.InvokeAsync();
        await LoadAssignmentsAsync();
    }

    private string RoleName(string roleCode) =>
        InviteRoles.FirstOrDefault(role => string.Equals(role.Code, roleCode, StringComparison.OrdinalIgnoreCase))?.Name
        ?? Display.Label(roleCode);

    private string AssignmentScopeLabel(RoleAssignment assignment) => assignment.ScopeType switch
    {
        "organization" => Organizations.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } organization
            ? $"{organization.Code} · {organization.Name}"
            : ShortScope(assignment.ScopeId),
        "legal_entity" => LegalEntities.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } entity
            ? $"{entity.Code} · {entity.Name}"
            : ShortScope(assignment.ScopeId),
        "facility" => Facilities.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } facility
            ? $"{facility.Code} · {facility.Name}"
            : ShortScope(assignment.ScopeId),
        "warehouse" => Warehouses.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } warehouse
            ? $"{warehouse.Code} · {warehouse.Name}"
            : ShortScope(assignment.ScopeId),
        "tenant" => UiText.T("Tenant"),
        _ => Display.Label(assignment.ScopeType)
    };

    private static string ShortScope(Guid? scopeId) =>
        scopeId is { } id ? id.ToString()[..8] : UiText.T("Tenant");

    private static string ScopeTypeLabel(string scopeType) => scopeType switch
    {
        "organization" => UiText.T("Organization"),
        "legal_entity" => UiText.T("Legal entity"),
        "facility" => UiText.T("Facility"),
        "warehouse" => UiText.T("Warehouse"),
        _ => Display.Label(scopeType)
    };

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = detail });
}
