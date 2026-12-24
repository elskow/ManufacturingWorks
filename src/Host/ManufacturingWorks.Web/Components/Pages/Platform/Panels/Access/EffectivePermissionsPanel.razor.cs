using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Access;

public partial class EffectivePermissionsPanel
{
    [Parameter] public List<Membership> Memberships { get; set; } = [];

    [Parameter] public List<Role> Roles { get; set; } = [];

    [Parameter] public List<Organization> Organizations { get; set; } = [];

    [Parameter] public List<LegalEntity> LegalEntities { get; set; } = [];

    [Parameter] public List<Facility> Facilities { get; set; } = [];

    [Parameter] public List<Warehouse> Warehouses { get; set; } = [];

    [Parameter] public IReadOnlyList<string> AssignableScopeTypes { get; set; } = [];

    [Parameter] public bool Loading { get; set; }

    private Guid? _permCheckUserId;
    private string _permCheckPermission = "inventory.stock.read";
    private string _permCheckScopeType = "tenant";
    private Guid? _permCheckScopeId;
    private AuthorizationDecision? _permCheckResult;
    private ApiProblem? _permCheckProblem;
    private bool _permCheckBusy;

    private IReadOnlyList<string> PermCheckPermissions =>
        Roles
            .SelectMany(role => role.Permissions)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<(Guid Id, string Label)> PermCheckScopeOptions =>
        _permCheckScopeType switch
        {
            "tenant" => Session.TenantId is { } tenantId ? [(tenantId, UiText.T("Tenant"))] : [],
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
            _ => [],
        };

    private string PermCheckScopeLabel(AuthorizationDecision decision)
    {
        if (decision.DecidingScopeId is not { } scopeId)
        {
            return UiText.T("None");
        }

        var name = decision.DecidingScopeType switch
        {
            "tenant" => UiText.T("Tenant"),
            "organization" => Organizations.FirstOrDefault(x => x.Id == scopeId) is { } organization ? $"{organization.Code} · {organization.Name}" : scopeId.ToString(),
            "legal_entity" => LegalEntities.FirstOrDefault(x => x.Id == scopeId) is { } entity ? $"{entity.Code} · {entity.Name}" : scopeId.ToString(),
            "facility" => Facilities.FirstOrDefault(x => x.Id == scopeId) is { } facility ? $"{facility.Code} · {facility.Name}" : scopeId.ToString(),
            "warehouse" => Warehouses.FirstOrDefault(x => x.Id == scopeId) is { } warehouse ? $"{warehouse.Code} · {warehouse.Name}" : scopeId.ToString(),
            _ => scopeId.ToString(),
        };

        return decision.DecidingScopeType is { } type ? UiText.T("{0}: {1}", ScopeTypeLabel(type), name) : name;
    }

    private void PermCheckScopeTypeChanged()
    {
        _permCheckScopeId = null;
        _permCheckResult = null;
        _permCheckProblem = null;
    }

    private async Task RunPermCheckAsync()
    {
        _permCheckResult = null;
        _permCheckProblem = null;

        if (_permCheckUserId is null)
        {
            _permCheckProblem = Missing("userId", UiText.T("Choose a user to check."));
            return;
        }

        if (string.IsNullOrWhiteSpace(_permCheckPermission))
        {
            _permCheckProblem = Missing("permission", UiText.T("Choose a permission to check."));
            return;
        }

        if (_permCheckScopeId is null)
        {
            _permCheckProblem = Missing("scopeId", UiText.T("Choose a scope to check."));
            return;
        }

        _permCheckBusy = true;

        var result = await Api.PostAsync<AuthorizationDecision>(
            "authorization/check",
            new
            {
                userId = _permCheckUserId.Value,
                permission = _permCheckPermission,
                scopeType = _permCheckScopeType,
                scopeId = _permCheckScopeId.Value,
            });

        _permCheckBusy = false;

        if (!result.Ok || result.Value is null)
        {
            _permCheckProblem = result.Problem;
            return;
        }

        _permCheckResult = result.Value;
    }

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
