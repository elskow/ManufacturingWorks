using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Access
{
    private static readonly string[] AssignableScopeTypes =
    [
        "organization",
        "legal_entity",
        "facility",
        "warehouse",
    ];

    private bool _loading = true;
    private bool _busy;
    private bool _linkCopied;
    private bool _focusCreated;
    private ApiProblem? _pageProblem;
    private ApiProblem? _actionProblem;
    private string? _success;

    private List<Membership> _memberships = [];
    private List<Invitation> _invitations = [];
    private List<Role> _roles = [];
    private InvitationCreated? _created;
    private ElementReference _createdPanel;

    private string _invitationStatusFilter = "";

    private List<Organization> _organizations = [];
    private List<LegalEntity> _legalEntities = [];
    private List<Facility> _facilities = [];
    private List<Warehouse> _warehouses = [];
    private Guid? _selectedMembershipId;
    private Guid? _sessionMembershipId;
    private TotpStatus? _totpStatus;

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

    private IEnumerable<Role> TenantRoles =>
        _roles
            .Where(role => !string.Equals(role.Code, "platform-operator", StringComparison.OrdinalIgnoreCase))
            .OrderBy(role => role.Name, StringComparer.Ordinal);

    private IEnumerable<Role> InviteRoles =>
        TenantRoles
            .OrderBy(role => role.Permissions.Count)
            .ThenBy(role => role.Name, StringComparer.Ordinal);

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

    private void OpenAssignments(Membership membership)
    {
        _selectedMembershipId = membership.Id;
    }

    private void CloseAssignments()
    {
        _selectedMembershipId = null;
    }

    private void OpenSessions(Membership membership)
    {
        _sessionMembershipId = membership.Id;
    }

    private void CloseSessions()
    {
        _sessionMembershipId = null;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
    }

    private void SetSuccess(string? success)
    {
        _success = success;
    }

    private void SetActionProblem(ApiProblem? problem)
    {
        _actionProblem = problem;
    }

    private void InvitationCreated(InvitationCreated created)
    {
        _created = created;
        _linkCopied = false;
        _focusCreated = true;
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

    private string InvitationLink(InvitationCreated invitation) =>
        Nav.ToAbsoluteUri($"accept-invitation?invitationId={invitation.Id}&token={Uri.EscapeDataString(invitation.Token)}").AbsoluteUri;
}
