using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Security
{
    private bool _enrolling;
    private bool _confirming;
    private bool _confirmed;
    private ApiProblem? _problem;
    private string? _success;
    private TotpEnrollment? _enrollment;
    private string _code = "";

    private async Task EnrollAsync()
    {
        _enrolling = true;
        _problem = null;
        _success = null;

        var result = await Api.PostAsync<TotpEnrollment>("users/current/totp/enroll");

        if (result.Ok && result.Value is not null)
        {
            _enrollment = result.Value;
            _code = "";
            _success = UiText.T("Enrollment started. Add the secret to your authenticator app, then confirm a code.");
        }
        else
        {
            _problem = result.Problem;
        }

        _enrolling = false;
    }

    private async Task ConfirmAsync()
    {
        if (string.IsNullOrWhiteSpace(_code))
        {
            _problem = new ApiProblem(
                "WEB_VALIDATION_FAILED",
                UiText.T("Enter the 6-digit code from your authenticator app."),
                0,
                new Dictionary<string, string> { ["code"] = UiText.T("A 6-digit code is required.") });
            return;
        }

        _confirming = true;
        _problem = null;
        _success = null;

        var result = await Api.PostAsync<TotpConfirmation>(
            "users/current/totp/confirm",
            new { code = _code.Trim() });

        if (result.Ok && result.Value is not null)
        {
            _confirmed = result.Value.Confirmed;
            _enrollment = null;
            _code = "";
            _success = UiText.T("Authenticator confirmed. Future sign-ins can verify your code.");
        }
        else
        {
            _problem = result.Problem;
        }

        _confirming = false;
    }
}
