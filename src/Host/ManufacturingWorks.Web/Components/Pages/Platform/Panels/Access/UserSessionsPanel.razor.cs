using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Access;

public partial class UserSessionsPanel
{
    [Parameter] public Membership? Membership { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback OnClose { get; set; }

    private List<UserSessionView> _userSessions = [];
    private bool _sessionsLoading;
    private ApiProblem? _sessionsProblem;
    private Guid? _loadedMembershipId;

    protected override async Task OnParametersSetAsync()
    {
        if (Membership?.Id == _loadedMembershipId)
        {
            return;
        }

        _loadedMembershipId = Membership?.Id;
        _userSessions = [];
        _sessionsProblem = null;

        if (Membership is not null)
        {
            await LoadUserSessionsAsync();
        }
    }

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task LoadUserSessionsAsync()
    {
        if (Membership is not { } membership)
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
        if (Membership is not { } membership)
        {
            return;
        }

        _sessionsProblem = null;
        await SuccessChanged.InvokeAsync(null);
        await SetBusyAsync(true);
        var result = await Api.DeleteAsync($"users/{membership.UserId}/sessions/{target.Id}");
        await SetBusyAsync(false);

        if (!result.Ok)
        {
            _sessionsProblem = result.Problem;
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Session {0} revoked for {1}.", target.Id.ToString()[..8], membership.Email));
        await LoadUserSessionsAsync();
    }

    private async Task RevokeAllUserSessionsAsync(Membership membership)
    {
        _sessionsProblem = null;
        await SuccessChanged.InvokeAsync(null);
        await SetBusyAsync(true);
        var result = await Api.PostAsync<System.Text.Json.JsonElement>(
            $"users/{membership.UserId}/sessions/revoke-all",
            new { });
        await SetBusyAsync(false);

        if (!result.Ok)
        {
            _sessionsProblem = result.Problem;
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("All active sessions for {0} were revoked.", membership.Email));
        await LoadUserSessionsAsync();
    }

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
}
