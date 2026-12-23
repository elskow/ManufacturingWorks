using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class SignIn
{
    [SupplyParameterFromQuery] public string? Email { get; set; }

    [SupplyParameterFromQuery] public string? Tenant { get; set; }

    [SupplyParameterFromQuery] public string? ReturnUrl { get; set; }

    [SupplyParameterFromQuery] public string? Error { get; set; }

    [SupplyParameterFromQuery] public string? Detail { get; set; }

    [SupplyParameterFromQuery] public string? Notice { get; set; }

    [SupplyParameterFromQuery] public string? Mode { get; set; }

    private ApiProblem? _problem;
    private bool _platformScope;

    private bool ShowRequestReset => string.Equals(Mode, "forgot", StringComparison.OrdinalIgnoreCase);

    private bool ShowConfirmReset => string.Equals(Mode, "reset", StringComparison.OrdinalIgnoreCase);

    private void OnPlatformScopeChanged(bool value) => _platformScope = value;

    protected override void OnInitialized()
    {
        if (!string.IsNullOrWhiteSpace(Error))
        {
            _problem = new ApiProblem(
                Error,
                string.IsNullOrWhiteSpace(Detail) ? "Sign-in did not complete." : Detail,
                0,
                new Dictionary<string, string>());
        }
    }
}
