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

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Access
{
    private static readonly string[] ModuleOrder =
    [
        "platform",
        "masterdata",
        "inventory",
        "procurement",
        "manufacturing",
        "accounting",
        "quality",
        "sales",
        "reporting",
    ];

    private static readonly string[] AssignableScopeTypes =
    [
        "organization",
        "legal_entity",
        "facility",
        "warehouse",
    ];

    private static readonly IReadOnlyDictionary<string, string> PermissionLabels =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["platform.tenant.provision"] = "Provision tenants",
            ["platform.tenant.read"] = "View tenant details",
            ["platform.audit.read"] = "View audit log",
            ["platform.approval.configure"] = "Configure approvals",
            ["platform.integration.manage"] = "Manage integrations",
            ["platform.role.assign"] = "Assign roles",
            ["platform.series.manage"] = "Manage number series",
            ["platform.settings.manage"] = "Manage tenant settings",
            ["platform.structure.manage"] = "Manage organization structure",
            ["platform.user.manage"] = "Manage users and access",
            ["masterdata.category.manage"] = "Manage item categories",
            ["masterdata.item.manage"] = "Manage items",
            ["masterdata.item.read"] = "View items",
            ["masterdata.uom.manage"] = "Manage units of measure",
            ["masterdata.partner.manage"] = "Manage business partners",
            ["masterdata.partner.read"] = "View business partners",
            ["masterdata.payment-term.manage"] = "Manage payment terms",
            ["inventory.adjust.approve"] = "Approve stock adjustments",
            ["inventory.adjust.manage"] = "Manage stock adjustments",
            ["inventory.reservation.manage"] = "Manage stock reservations",
            ["inventory.stock.post"] = "Post stock movements",
            ["inventory.stock.read"] = "View stock",
            ["inventory.transfer.manage"] = "Manage stock transfers",
            ["procurement.order.approve"] = "Approve purchase orders",
            ["procurement.order.manage"] = "Manage purchase orders",
            ["procurement.match.override"] = "Override purchase match exceptions",
            ["procurement.read"] = "View purchasing",
            ["procurement.receipt.post"] = "Post goods receipts",
            ["procurement.requisition.approve"] = "Approve purchase requisitions",
            ["procurement.requisition.manage"] = "Manage purchase requisitions",
            ["procurement.return.manage"] = "Manage purchase returns",
            ["manufacturing.definition.manage"] = "Manage production definitions",
            ["manufacturing.order.approve"] = "Approve production orders",
            ["manufacturing.order.manage"] = "Manage production orders",
            ["manufacturing.operation.override"] = "Override operation sequence, quantity, and output limits",
            ["manufacturing.planning.run"] = "Run material planning",
            ["manufacturing.read"] = "View manufacturing",
            ["accounting.account.manage"] = "Manage chart of accounts",
            ["accounting.journal.manage"] = "Manage journals",
            ["accounting.journal.post"] = "Post journals",
            ["accounting.ledger.post"] = "Post to ledger",
            ["accounting.invoice.match.override"] = "Override invoice matching",
            ["accounting.period.close"] = "Close fiscal periods",
            ["accounting.period.reopen"] = "Reopen fiscal periods",
            ["accounting.read"] = "View accounting",
            ["accounting.subledger.manage"] = "Manage subledgers",
            ["quality.capa.manage"] = "Manage corrective actions",
            ["quality.disposition.decide"] = "Decide quality dispositions",
            ["quality.equipment.manage"] = "Manage measuring equipment and calibrations",
            ["quality.history.read"] = "View quality history",
            ["quality.inspect"] = "Perform quality inspections",
            ["quality.inspection.record"] = "Record quality inspections",
            ["quality.nonconformance.record"] = "Record nonconformances",
            ["quality.plan.manage"] = "Manage quality plans",
            ["quality.read"] = "View quality",
            ["sales.credit.override"] = "Override sales credit blocks",
            ["sales.delivery.manage"] = "Manage deliveries",
            ["sales.discount.override"] = "Override sales discounts",
            ["sales.order.manage"] = "Manage sales orders",
            ["sales.read"] = "View sales",
            ["sales.return.manage"] = "Manage sales returns",
            ["reporting.view"] = "View reports",
        };

    private bool _loading = true;
    private bool _busy;
    private bool _linkCopied;
    private bool _focusCreated;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private ApiProblem? _inviteProblem;
    private ApiProblem? _inviteSummary;
    private string? _success;

    private List<Membership> _memberships = [];
    private List<Invitation> _invitations = [];
    private List<Role> _roles = [];
    private InvitationCreated? _created;
    private ElementReference _createdPanel;

    private string _email = "";
    private string _memberSearch = "";
    private string _invitationStatusFilter = "";

    private List<Organization> _organizations = [];
    private List<LegalEntity> _legalEntities = [];
    private List<Facility> _facilities = [];
    private List<Warehouse> _warehouses = [];
    private List<RoleAssignment> _assignments = [];
    private Guid? _selectedMembershipId;
    private bool _assignmentsLoading;
    private ApiProblem? _assignmentProblem;
    private Guid? _sessionMembershipId;
    private List<UserSessionView> _userSessions = [];
    private bool _sessionsLoading;
    private ApiProblem? _sessionsProblem;
    private TotpStatus? _totpStatus;
    private string _newMemberEmail = "";
    private string _newMemberRoleCode = "viewer";
    private bool _creatingMember;

    private string _assignmentRoleCode = "";
    private string _assignmentScopeType = "organization";
    private Guid? _assignmentScopeId;
    private Guid? _permCheckUserId;
    private string _permCheckPermission = "inventory.stock.read";
    private string _permCheckScopeType = "tenant";
    private Guid? _permCheckScopeId;
    private AuthorizationDecision? _permCheckResult;
    private ApiProblem? _permCheckProblem;
    private bool _permCheckBusy;

    private bool _canManage => Session.HasPermission("platform.user.manage");

    private bool _canAssignRoles => Session.HasPermission("platform.role.assign");

    private Membership? SelectedMembership =>
        _selectedMembershipId is { } membershipId
            ? _memberships.FirstOrDefault(membership => membership.Id == membershipId)
            : null;

    private Membership? SelectedSessionMembership =>
        _sessionMembershipId is { } membershipId
            ? _memberships.FirstOrDefault(membership => membership.Id == membershipId)
            : null;

    private IReadOnlyList<(Guid Id, string Label)> AssignmentScopeOptions =>
        _assignmentScopeType switch
        {
            "organization" => _organizations
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "legal_entity" => _legalEntities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "facility" => _facilities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "warehouse" => _warehouses
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            _ => []
        };

    private IReadOnlyList<string> PermCheckPermissions =>
        _roles
            .SelectMany(role => role.Permissions)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();

    private IReadOnlyList<(Guid Id, string Label)> PermCheckScopeOptions =>
        _permCheckScopeType switch
        {
            "tenant" => Session.TenantId is { } tenantId ? [(tenantId, UiText.T("Tenant"))] : [],
            "organization" => _organizations
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "legal_entity" => _legalEntities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "facility" => _facilities
                .Where(x => x.Status == "active")
                .OrderBy(x => x.Code, StringComparer.Ordinal)
                .Select(x => (x.Id, $"{x.Code} · {x.Name}"))
                .ToList(),
            "warehouse" => _warehouses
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
            "organization" => _organizations.FirstOrDefault(x => x.Id == scopeId) is { } organization ? $"{organization.Code} · {organization.Name}" : scopeId.ToString(),
            "legal_entity" => _legalEntities.FirstOrDefault(x => x.Id == scopeId) is { } entity ? $"{entity.Code} · {entity.Name}" : scopeId.ToString(),
            "facility" => _facilities.FirstOrDefault(x => x.Id == scopeId) is { } facility ? $"{facility.Code} · {facility.Name}" : scopeId.ToString(),
            "warehouse" => _warehouses.FirstOrDefault(x => x.Id == scopeId) is { } warehouse ? $"{warehouse.Code} · {warehouse.Name}" : scopeId.ToString(),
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

    private IEnumerable<Role> TenantRoles =>
        _roles
            .Where(role => !string.Equals(role.Code, "platform-operator", StringComparison.OrdinalIgnoreCase))
            .OrderBy(role => role.Name, StringComparer.Ordinal);

    private IEnumerable<Role> InviteRoles =>
        TenantRoles
            .OrderBy(role => role.Permissions.Count)
            .ThenBy(role => role.Name, StringComparer.Ordinal);

    private IReadOnlyList<DistributionBar.Segment> MembershipStatuses =>
        _memberships
            .GroupBy(membership => membership.Status)
            .OrderByDescending(group => group.Count())
            .Select(group => new DistributionBar.Segment(Display.Label(group.Key), group.Count(), ToneForStatus(group.Key)))
            .ToArray();

    private IReadOnlyList<Membership> FilteredMemberships
    {
        get
        {
            var term = _memberSearch.Trim();
            if (term.Length == 0)
            {
                return _memberships;
            }

            return _memberships
                .Where(membership =>
                    membership.Email.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || membership.Roles.Any(roleCode =>
                        RoleName(roleCode).Contains(term, StringComparison.OrdinalIgnoreCase)
                        || roleCode.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    private string? InviteEmailError => InviteFieldError("email");

    private string? InviteEmailInvalid => InviteEmailError is null ? null : "true";

    private string? InviteEmailDescribedBy => InviteEmailError is null ? null : "invite-email-error";

    protected override async Task OnInitializedAsync()
    {
        if (!Session.IsAuthenticated || !_canManage)
        {
            _loading = false;
            return;
        }

        await LoadAsync();
        await LoadTotpStatusAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusCreated)
        {
            _focusCreated = false;
            await JS.InvokeVoidAsync("mwShell.focusPanel", _createdPanel);
        }
    }

    private async Task LoadTotpStatusAsync()
    {
        var result = await Api.GetAsync<TotpStatus>("users/current/totp/status");

        if (result.Ok)
        {
            _totpStatus = result.Value;
        }
    }

    private async Task LoadAsync()
    {
        var memberships = await Api.GetAllAsync<Membership>("memberships");
        var invitations = await Api.GetAllAsync<Invitation>(InvitationQuery());
        var roles = await Api.GetAsync<RoleCatalog>("roles");

        if (!memberships.Ok || memberships.Value is null)
        {
            _pageProblem = memberships.Problem;
            _loading = false;
            return;
        }

        if (!invitations.Ok || invitations.Value is null)
        {
            _pageProblem = invitations.Problem;
            _loading = false;
            return;
        }

        if (!roles.Ok || roles.Value is null)
        {
            _pageProblem = roles.Problem;
            _loading = false;
            return;
        }

        _memberships = memberships.Value.OrderBy(x => x.Email, StringComparer.Ordinal).ToList();
        _invitations = invitations.Value.OrderByDescending(x => x.IssuedAt).ToList();
        _roles = roles.Value.Items.ToList();

        if (_canAssignRoles)
        {
            await LoadAssignmentReferencesAsync();
        }

        _loading = false;
    }

    private async Task LoadAssignmentReferencesAsync()
    {
        var organizations = await Api.GetAllAsync<Organization>("organizations");
        var legalEntities = await Api.GetAllAsync<LegalEntity>("legal-entities");
        var facilities = await Api.GetAllAsync<Facility>("facilities");
        var warehouses = await Api.GetAllAsync<Warehouse>("warehouses");

        if (organizations.Ok && organizations.Value is not null)
        {
            _organizations = organizations.Value;
        }

        if (legalEntities.Ok && legalEntities.Value is not null)
        {
            _legalEntities = legalEntities.Value;
        }

        if (facilities.Ok && facilities.Value is not null)
        {
            _facilities = facilities.Value;
        }

        if (warehouses.Ok && warehouses.Value is not null)
        {
            _warehouses = warehouses.Value;
        }
    }

    private async Task OpenAssignmentsAsync(Membership membership)
    {
        _selectedMembershipId = membership.Id;
        _assignments = [];
        _assignmentProblem = null;
        _assignmentRoleCode = TenantRoles
            .OrderBy(role => role.Permissions.Count)
            .ThenBy(role => role.Name, StringComparer.Ordinal)
            .FirstOrDefault()?.Code ?? "";
        _assignmentScopeType = "organization";
        _assignmentScopeId = null;
        await LoadAssignmentsAsync();
    }

    private void CloseAssignments()
    {
        _selectedMembershipId = null;
        _assignments = [];
        _assignmentProblem = null;
    }

    private async Task OpenSessionsAsync(Membership membership)
    {
        _sessionMembershipId = membership.Id;
        _userSessions = [];
        _sessionsProblem = null;
        await LoadUserSessionsAsync();
    }

    private void CloseSessions()
    {
        _sessionMembershipId = null;
        _userSessions = [];
        _sessionsProblem = null;
    }

    private async Task LoadUserSessionsAsync()
    {
        if (SelectedSessionMembership is not { } membership)
        {
            _userSessions = [];
            return;
        }

        _sessionsLoading = true;
        _sessionsProblem = null;
        var result = await Api.GetAllAsync<UserSessionView>($"users/{membership.UserId}/sessions");
        _sessionsLoading = false;

        if (!result.Ok || result.Value is null)
        {
            _userSessions = [];
            _sessionsProblem = result.Problem;
            return;
        }

        _userSessions = result.Value
            .OrderBy(session => session.RevokedAt is not null)
            .ThenByDescending(session => session.IssuedAt)
            .ToList();
    }

    private async Task RevokeUserSessionAsync(UserSessionView target)
    {
        if (SelectedSessionMembership is not { } membership)
        {
            return;
        }

        _sessionsProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.DeleteAsync($"users/{membership.UserId}/sessions/{target.Id}");
        _busy = false;

        if (!result.Ok)
        {
            _sessionsProblem = result.Problem;
            return;
        }

        _success = UiText.T("Session {0} revoked for {1}.", target.Id.ToString()[..8], membership.Email);
        await LoadUserSessionsAsync();
    }

    private async Task RevokeAllUserSessionsAsync(Membership membership)
    {
        _sessionsProblem = null;
        _success = null;
        _busy = true;
        var result = await Api.PostAsync<System.Text.Json.JsonElement>(
            $"users/{membership.UserId}/sessions/revoke-all",
            new { });
        _busy = false;

        if (!result.Ok)
        {
            _sessionsProblem = result.Problem;
            return;
        }

        _success = UiText.T("All active sessions for {0} were revoked.", membership.Email);
        await LoadUserSessionsAsync();
    }

    private async Task LoadAssignmentsAsync()
    {
        if (_selectedMembershipId is not { } membershipId)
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

        if (SelectedMembership is not { } membership)
        {
            return;
        }

        if (!TenantRoles.Any(role => string.Equals(role.Code, _assignmentRoleCode, StringComparison.OrdinalIgnoreCase)))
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

        _busy = true;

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

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _assignmentProblem = result.Problem;
            return;
        }

        _success = UiText.T("Role {0} assigned at {1}.", RoleName(result.Value.RoleCode), AssignmentScopeLabel(result.Value));
        _assignmentScopeId = null;
        await ReloadAsync();
        await LoadAssignmentsAsync();
    }

    private async Task DeleteAssignmentAsync(RoleAssignment assignment)
    {
        _assignmentProblem = null;
        _busy = true;

        var result = await Api.DeleteAsync($"role-assignments/{assignment.Id}");

        _busy = false;

        if (!result.Ok)
        {
            _assignmentProblem = result.Problem;
            return;
        }

        _success = UiText.T("Role {0} at {1} removed.", RoleName(assignment.RoleCode), AssignmentScopeLabel(assignment));
        await ReloadAsync();
        await LoadAssignmentsAsync();
    }

    private string AssignmentScopeLabel(RoleAssignment assignment) => assignment.ScopeType switch
    {
        "organization" => _organizations.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } organization
            ? $"{organization.Code} · {organization.Name}"
            : ShortScope(assignment.ScopeId),
        "legal_entity" => _legalEntities.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } entity
            ? $"{entity.Code} · {entity.Name}"
            : ShortScope(assignment.ScopeId),
        "facility" => _facilities.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } facility
            ? $"{facility.Code} · {facility.Name}"
            : ShortScope(assignment.ScopeId),
        "warehouse" => _warehouses.FirstOrDefault(x => x.Id == assignment.ScopeId) is { } warehouse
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

    private async Task InviteAsync()
    {
        _actionProblem = null;
        _success = null;
        SetInviteProblem(null);

        var email = _email.Trim();

        if (email.Length == 0)
        {
            SetInviteProblem(Missing("email", UiText.T("Enter the email address to invite.")));
            return;
        }

        _busy = true;

        var result = await Api.PostAsync<InvitationCreated>(
            "user-invitations",
            new { email, scopeType = "tenant", scopeId = Session.TenantId });

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            SetInviteProblem(result.Problem ?? new ApiProblem("INVITATION_FAILED", UiText.T("The invitation could not be created. Try again."), result.Status, new Dictionary<string, string>()));
            return;
        }

        _created = result.Value;
        _linkCopied = false;
        _email = "";
        _focusCreated = true;
        SetInviteProblem(null);
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "invite-user");
        await ReloadAsync();
    }

    private async Task RevokeAsync(Invitation invitation)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Invitation>($"invitations/{invitation.Id}/revoke");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Invitation for {0} revoked.", invitation.Email);
        await ReloadAsync();
    }

    private async Task LoadInvitationsFilteredAsync()
    {
        _pageProblem = null;
        var result = await Api.GetAllAsync<Invitation>(InvitationQuery());

        if (!result.Ok || result.Value is null)
        {
            _pageProblem = result.Problem;
            return;
        }

        _invitations = result.Value.OrderByDescending(x => x.IssuedAt).ToList();
    }

    private string InvitationQuery() =>
        string.IsNullOrWhiteSpace(_invitationStatusFilter)
            ? "user-invitations"
            : $"user-invitations?status={Uri.EscapeDataString(_invitationStatusFilter)}";

    private async Task UnlockUserAsync(Membership membership)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<System.Text.Json.JsonElement>($"users/{membership.UserId}/unlock");

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("User {0} unlocked.", membership.Email);
        await ReloadAsync();
    }

    private async Task SuspendAsync(Membership membership)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Membership>(
            $"memberships/{membership.Id}/suspend",
            new { reasonCode = "web_access_review" });

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Membership for {0} suspended.", membership.Email);
        await ReloadAsync();
    }

    private async Task ReactivateAsync(Membership membership)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Membership>($"memberships/{membership.Id}/reactivate");

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Membership for {0} reactivated.", membership.Email);
        await ReloadAsync();
    }

    private async Task ResetTotpAsync(Membership membership)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Membership>($"users/{membership.UserId}/totp/reset", new { });

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("Authenticator reset for {0}; their sessions were revoked.", membership.Email);
        await ReloadAsync();
    }

    private async Task DeactivateUserAsync(Membership membership)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Membership>($"users/{membership.UserId}/deactivate", new { });

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("User {0} deactivated; their sessions were revoked.", membership.Email);
        await ReloadAsync();
    }

    private async Task ReactivateUserAsync(Membership membership)
    {
        _actionProblem = null;
        _success = null;
        _busy = true;

        var result = await Api.PostAsync<Membership>($"users/{membership.UserId}/reactivate", new { });

        _busy = false;

        if (!result.Ok)
        {
            _actionProblem = result.Problem;
            return;
        }

        _success = UiText.T("User {0} reactivated.", membership.Email);
        await ReloadAsync();
    }

    private async Task CreateMemberAsync()
    {
        _actionProblem = null;
        _success = null;

        var email = _newMemberEmail.Trim().ToLowerInvariant();

        if (email.Length == 0)
        {
            _actionProblem = Missing("email", UiText.T("Enter the email address of an existing user."));
            return;
        }

        if (!TenantRoles.Any(role => string.Equals(role.Code, _newMemberRoleCode, StringComparison.OrdinalIgnoreCase)))
        {
            _actionProblem = Missing("roleCode", UiText.T("Choose a role for the new membership."));
            return;
        }

        _creatingMember = true;

        var result = await Api.PostAsync<Membership>(
            "memberships",
            new { email, roleCode = _newMemberRoleCode });

        _creatingMember = false;

        if (!result.Ok || result.Value is null)
        {
            _actionProblem = result.Problem;
            return;
        }

        _newMemberEmail = "";
        _success = UiText.T("Membership created for {0}.", result.Value.Email);
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "add-member");
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        var memberships = await Api.GetAllAsync<Membership>("memberships");
        var invitations = await Api.GetAllAsync<Invitation>(InvitationQuery());

        if (memberships.Ok && memberships.Value is not null)
        {
            _memberships = memberships.Value.OrderBy(x => x.Email, StringComparer.Ordinal).ToList();
        }

        if (invitations.Ok && invitations.Value is not null)
        {
            _invitations = invitations.Value.OrderByDescending(x => x.IssuedAt).ToList();
        }
    }

    private async Task CopyInvitationLinkAsync()
    {
        if (_created is null)
        {
            return;
        }

        if (!await JS.InvokeAsync<bool>("mwShell.copyText", InvitationLink(_created)))
        {
            return;
        }

        _linkCopied = true;
        StateHasChanged();
        await Task.Delay(1600);
        _linkCopied = false;
        StateHasChanged();
    }

    private void DismissCreated()
    {
        _created = null;
        _linkCopied = false;
    }

    private void ClearMemberSearch()
    {
        _memberSearch = "";
    }

    private string InvitationLink(InvitationCreated invitation) =>
        Nav.ToAbsoluteUri($"accept-invitation?invitationId={invitation.Id}&token={Uri.EscapeDataString(invitation.Token)}").AbsoluteUri;

    private bool IsSelf(Membership membership) =>
        !string.IsNullOrWhiteSpace(Session.Email)
        && string.Equals(membership.Email, Session.Email, StringComparison.OrdinalIgnoreCase);

    private static bool IsLocked(Membership membership) =>
        membership.LockedUntil is { } until && until > DateTimeOffset.UtcNow;

    private static string SessionState(UserSessionView session) =>
        session.RevokedAt is not null
            ? "revoked"
            : session.RefreshExpiresAt <= DateTimeOffset.UtcNow || session.AccessExpiresAt <= DateTimeOffset.UtcNow
                ? "expired"
                : "active";

    private string SessionTenantLabel(UserSessionView session) =>
        session.TenantId is { } tenantId
            ? tenantId == Session.TenantId
                ? UiText.T("This tenant ({0})", tenantId.ToString()[..8])
                : UiText.T("Tenant {0}", tenantId.ToString()[..8])
            : UiText.T("Platform");

    private string RoleName(string roleCode) =>
        _roles.FirstOrDefault(role => string.Equals(role.Code, roleCode, StringComparison.OrdinalIgnoreCase))?.Name
        ?? Display.Label(roleCode);

    private string RoleNames(IEnumerable<string> roleCodes)
    {
        var names = roleCodes
            .Select(RoleName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return names.Length == 0 ? UiText.T("None") : string.Join(", ", names);
    }

    private int RoleMemberCount(string roleCode) =>
        _memberships.Count(membership => membership.Roles.Any(role => string.Equals(role, roleCode, StringComparison.OrdinalIgnoreCase)));

    private static string InvitationStatus(Invitation invitation) =>
        invitation.Status == "pending" && invitation.ExpiresAt <= DateTimeOffset.UtcNow ? "expired" : invitation.Status;

    private static string RoleSummary(Role role)
    {
        if (role.Permissions.Count == 0)
        {
            return UiText.T("No permissions assigned.");
        }

        var groups = PermissionGroups(role);
        var permissions = role.Permissions.Count == 1 ? UiText.T("1 permission") : UiText.T("{0} permissions", role.Permissions.Count);
        var areas = groups.Count == 1 ? UiText.T("1 area") : UiText.T("{0} areas", groups.Count);
        return UiText.T("Tenant-wide access with {0} across {1}.", permissions, areas);
    }

    private static IReadOnlyList<PermissionGroup> PermissionGroups(Role role) =>
        role.Permissions
            .GroupBy(permission => permission.Split('.')[0], StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => ModuleRank(group.Key))
            .ThenBy(group => ModuleLabel(group.Key), StringComparer.Ordinal)
            .Select(group => new PermissionGroup(ModuleLabel(group.Key), group.Count()))
            .ToArray();

    private static int ModuleRank(string module)
    {
        var index = Array.FindIndex(ModuleOrder, candidate => string.Equals(candidate, module, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? ModuleOrder.Length : index;
    }

    private static string ModuleLabel(string module) => module.ToLowerInvariant() switch
    {
        "platform" => UiText.T("Platform"),
        "masterdata" => UiText.T("Master data"),
        "inventory" => UiText.T("Inventory"),
        "procurement" => UiText.T("Purchasing"),
        "manufacturing" => UiText.T("Manufacturing"),
        "accounting" => UiText.T("Accounting"),
        "quality" => UiText.T("Quality"),
        "sales" => UiText.T("Sales"),
        "reporting" => UiText.T("Reporting"),
        _ => Display.Label(module)
    };

    private static string PermissionLabel(string permission)
    {
        if (PermissionLabels.TryGetValue(permission, out var label))
        {
            return UiText.T(label);
        }

        var parts = permission.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return Display.Label(permission);
        }

        var verb = parts[^1].ToLowerInvariant() switch
        {
            "read" or "view" => UiText.T("View"),
            "manage" => UiText.T("Manage"),
            "approve" => UiText.T("Approve"),
            "post" => UiText.T("Post"),
            "configure" => UiText.T("Configure"),
            "assign" => UiText.T("Assign"),
            "inspect" => UiText.T("Inspect"),
            "provision" => UiText.T("Provision"),
            "override" => UiText.T("Override"),
            _ => Display.Label(parts[^1])
        };
        var subject = string.Join(' ', parts[..^1].Select(part => Display.Label(part).ToLowerInvariant()));
        return $"{verb} {subject}";
    }

    private void SetInviteProblem(ApiProblem? problem)
    {
        _inviteProblem = problem;

        if (problem is null)
        {
            _inviteSummary = null;
            return;
        }

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in problem.Fields)
        {
            if (IsInlineInviteField(field.Key))
            {
                continue;
            }

            fields[InviteFieldLabel(field.Key)] = field.Value;
        }

        _inviteSummary = new ApiProblem(problem.Code, problem.Detail, problem.Status, fields);
    }

    private string? InviteFieldError(string field)
    {
        if (_inviteProblem is null)
        {
            return null;
        }

        foreach (var entry in _inviteProblem.Fields)
        {
            if (string.Equals(entry.Key, field, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry.Value))
            {
                return entry.Value;
            }
        }

        return null;
    }

    private static bool IsInlineInviteField(string field) =>
        string.Equals(field, "email", StringComparison.OrdinalIgnoreCase)
        || string.Equals(field, "roleCode", StringComparison.OrdinalIgnoreCase)
        || string.Equals(field, "role", StringComparison.OrdinalIgnoreCase);

    private static string InviteFieldLabel(string field) => field.ToLowerInvariant() switch
    {
        "email" => UiText.T("Email"),
        "rolecode" or "role" => UiText.T("Role"),
        "scopetype" or "scopeid" => UiText.T("Scope"),
        "tenantid" => UiText.T("Tenant"),
        _ => Display.Label(field.Replace('.', '_').Replace('-', '_'))
    };

    private static string ToneForStatus(string status) => status switch
    {
        "active" => "ok",
        "invited" => "warn",
        "suspended" => "danger",
        _ => "muted"
    };

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = detail });

    private sealed record PermissionGroup(string Label, int Count);
}
