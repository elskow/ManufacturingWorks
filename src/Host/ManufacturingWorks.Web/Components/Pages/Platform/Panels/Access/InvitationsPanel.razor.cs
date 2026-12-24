using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform.Panels.Access;

public partial class InvitationsPanel
{
    [Parameter] public List<Invitation> Invitations { get; set; } = [];

    [Parameter] public IEnumerable<Role> TenantRoles { get; set; } = [];

    [Parameter] public bool Loading { get; set; }

    [Parameter] public bool Busy { get; set; }

    [Parameter] public string StatusFilter { get; set; } = "";

    [Parameter] public EventCallback<string> StatusFilterChanged { get; set; }

    [Parameter] public EventCallback OnFilterChanged { get; set; }

    [Parameter] public EventCallback<ApiProblem?> ActionProblemChanged { get; set; }

    [Parameter] public EventCallback<string?> SuccessChanged { get; set; }

    [Parameter] public EventCallback<bool> BusyChanged { get; set; }

    [Parameter] public EventCallback ReloadRequested { get; set; }

    [Parameter] public EventCallback<InvitationCreated> OnCreated { get; set; }

    private ApiProblem? _inviteProblem;
    private ApiProblem? _inviteSummary;
    private string _email = "";

    private string? InviteEmailError => InviteFieldError("email");

    private string? InviteEmailInvalid => InviteEmailError is null ? null : "true";

    private string? InviteEmailDescribedBy => InviteEmailError is null ? null : "invite-email-error";

    private async Task SetBusyAsync(bool busy)
    {
        Busy = busy;
        await BusyChanged.InvokeAsync(busy);
    }

    private async Task LoadInvitationsFilteredAsync()
    {
        await OnFilterChanged.InvokeAsync();
    }

    private async Task InviteAsync()
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
        SetInviteProblem(null);

        var email = _email.Trim();

        if (email.Length == 0)
        {
            SetInviteProblem(Missing("email", UiText.T("Enter the email address to invite.")));
            return;
        }

        await SetBusyAsync(true);

        var result = await Api.PostAsync<InvitationCreated>(
            "user-invitations",
            new { email, scopeType = "tenant", scopeId = Session.TenantId });

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            SetInviteProblem(result.Problem ?? new ApiProblem("INVITATION_FAILED", UiText.T("The invitation could not be created. Try again."), result.Status, new Dictionary<string, string>()));
            return;
        }

        _email = "";
        SetInviteProblem(null);
        await OnCreated.InvokeAsync(result.Value);
        await JS.InvokeVoidAsync("mwShell.closeCreatePanel", "invite-user");
        await ReloadRequested.InvokeAsync();
    }

    private async Task RevokeAsync(Invitation invitation)
    {
        await ActionProblemChanged.InvokeAsync(null);
        await SuccessChanged.InvokeAsync(null);
        await SetBusyAsync(true);

        var result = await Api.PostAsync<Invitation>($"invitations/{invitation.Id}/revoke");

        await SetBusyAsync(false);

        if (!result.Ok || result.Value is null)
        {
            await ActionProblemChanged.InvokeAsync(result.Problem);
            return;
        }

        await SuccessChanged.InvokeAsync(UiText.T("Invitation for {0} revoked.", invitation.Email));
        await ReloadRequested.InvokeAsync();
    }

    private static string InvitationStatus(Invitation invitation) =>
        invitation.Status == "pending" && invitation.ExpiresAt <= DateTimeOffset.UtcNow ? "expired" : invitation.Status;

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

    private static ApiProblem Missing(string field, string detail) =>
        new("WEB_FIELD_REQUIRED", detail, 400, new Dictionary<string, string> { [field] = detail });
}
