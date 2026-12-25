using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Access;

public partial class MembershipsPanel
{
    [Parameter] public List<Membership> Memberships { get; set; } = [];

    [Parameter] public List<Role> Roles { get; set; } = [];

    [Parameter] public IEnumerable<Role> TenantRoles { get; set; } = [];

    [Parameter] public bool CanAssignRoles { get; set; }

    [Parameter] public bool Loading { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<Membership> OnManageRoles { get; set; }

    [Parameter] public EventCallback<Membership> OnViewSessions { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback ReloadRequested { get; set; }

    private string _memberSearch = "";
    private string _newMemberEmail = "";
    private string _newMemberRoleCode = "viewer";
    private bool _creatingMember;

    private IReadOnlyList<DistributionBar.Segment> MembershipStatuses =>
        Memberships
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
                return Memberships;
            }

            return Memberships
                .Where(membership =>
                    membership.Email.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || membership.Roles.Any(roleCode =>
                        RoleName(roleCode).Contains(term, StringComparison.OrdinalIgnoreCase)
                        || roleCode.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task ClearParentAlertsAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
    }

    private void ClearMemberSearch()
    {
        _memberSearch = "";
    }

    private bool IsSelf(Membership membership) =>
        !string.IsNullOrWhiteSpace(Session.Email)
        && string.Equals(membership.Email, Session.Email, StringComparison.OrdinalIgnoreCase);

    private static bool IsLocked(Membership membership) =>
        membership.LockedUntil is { } until && until > DateTimeOffset.UtcNow;

    private string RoleName(string roleCode) =>
        Roles.FirstOrDefault(role => string.Equals(role.Code, roleCode, StringComparison.OrdinalIgnoreCase))?.Name
        ?? Display.Label(roleCode);

    private string RoleNames(IEnumerable<string> roleCodes)
    {
        var names = roleCodes
            .Select(RoleName)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return names.Length == 0 ? UiText.T("None") : string.Join(", ", names);
    }

    private static string ToneForStatus(string status) => status switch
    {
        "active" => "ok",
        "invited" => "warn",
        "suspended" => "danger",
        _ => "muted"
    };

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = detail });

    private async Task UnlockUserAsync(Membership membership)
    {
        await ClearParentAlertsAsync();
        await SetBusyAsync(true);

        var result = await Api.PostAsync<System.Text.Json.JsonElement>($"users/{membership.UserId}/unlock");

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("User {0} unlocked.", membership.Email));
        await ReloadRequested.InvokeAsync();
    }

    private async Task SuspendAsync(Membership membership)
    {
        await ClearParentAlertsAsync();
        await SetBusyAsync(true);

        var result = await Api.PostAsync<Membership>(
            $"memberships/{membership.Id}/suspend",
            new { reasonCode = "web_access_review" });

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Membership for {0} suspended.", membership.Email));
        await ReloadRequested.InvokeAsync();
    }

    private async Task ReactivateAsync(Membership membership)
    {
        await ClearParentAlertsAsync();
        await SetBusyAsync(true);

        var result = await Api.PostAsync<Membership>($"memberships/{membership.Id}/reactivate");

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Membership for {0} reactivated.", membership.Email));
        await ReloadRequested.InvokeAsync();
    }

    private async Task ResetTotpAsync(Membership membership)
    {
        await ClearParentAlertsAsync();
        await SetBusyAsync(true);

        var result = await Api.PostAsync<Membership>($"users/{membership.UserId}/totp/reset", new { });

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Authenticator reset for {0}; their sessions were revoked.", membership.Email));
        await ReloadRequested.InvokeAsync();
    }

    private async Task DeactivateUserAsync(Membership membership)
    {
        await ClearParentAlertsAsync();
        await SetBusyAsync(true);

        var result = await Api.PostAsync<Membership>($"users/{membership.UserId}/deactivate", new { });

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("User {0} deactivated; their sessions were revoked.", membership.Email));
        await ReloadRequested.InvokeAsync();
    }

    private async Task ReactivateUserAsync(Membership membership)
    {
        await ClearParentAlertsAsync();
        await SetBusyAsync(true);

        var result = await Api.PostAsync<Membership>($"users/{membership.UserId}/reactivate", new { });

        await SetBusyAsync(false);

        if (!result.Ok)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("User {0} reactivated.", membership.Email));
        await ReloadRequested.InvokeAsync();
    }

    private async Task CreateMemberAsync()
    {
        await ClearParentAlertsAsync();

        var email = _newMemberEmail.Trim().ToLowerInvariant();

        if (email.Length == 0)
        {
            await ActionProblemChanged.InvokeAsync(Missing("email", UiText.T("Enter the email address of an existing user.")));
            return;
        }

        if (!TenantRoles.Any(role => string.Equals(role.Code, _newMemberRoleCode, StringComparison.OrdinalIgnoreCase)))
        {
            await ActionProblemChanged.InvokeAsync(Missing("roleCode", UiText.T("Choose a role for the new membership.")));
            return;
        }

        _creatingMember = true;

        var result = await Api.PostAsync<Membership>(
            "memberships",
            new { email, roleCode = _newMemberRoleCode });

        _creatingMember = false;

        if (!result.Ok || result.Value is null)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        _newMemberEmail = "";
        await SuccessChanged.InvokeAsync(UiText.T("Membership created for {0}.", result.Value.Email));
        await Js.InvokeVoidAsync("mwShell.closeCreatePanel", "add-member");
        await ReloadRequested.InvokeAsync();
    }
}
