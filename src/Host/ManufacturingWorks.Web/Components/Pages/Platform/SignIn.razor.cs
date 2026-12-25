using System.Globalization;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class SignIn
{
    private bool _platformScope;

    private ApiProblem? _problem;
    [SupplyParameterFromQuery] public string? Email { get; set; }

    [SupplyParameterFromQuery] public string? Tenant { get; set; }

    [SupplyParameterFromQuery] public string? ReturnUrl { get; set; }

    [SupplyParameterFromQuery] public string? Error { get; set; }

    [SupplyParameterFromQuery] public string? Detail { get; set; }

    [SupplyParameterFromQuery] public string? Notice { get; set; }

    [SupplyParameterFromQuery] public string? Mode { get; set; }

    private string CurrentCulture =>
        CultureInfo.CurrentUICulture.Name.StartsWith("id", StringComparison.OrdinalIgnoreCase)
            ? "id-ID"
            : "en-US";

    private string CultureSwitchHref
    {
        get
        {
            var target = CurrentCulture == "id-ID" ? "en-US" : "id-ID";
            var path = new Uri(Nav.Uri).PathAndQuery;
            return $"/culture/set?culture={target}&returnUrl={Uri.EscapeDataString(path)}";
        }
    }

    private bool ShowRequestReset => string.Equals(Mode, "forgot", StringComparison.OrdinalIgnoreCase);

    private bool ShowConfirmReset => string.Equals(Mode, "reset", StringComparison.OrdinalIgnoreCase);

    private bool NeedsCode =>
        string.Equals(Error, "PLATFORM_MFA_REQUIRED", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Error, "PLATFORM_MFA_INVALID", StringComparison.OrdinalIgnoreCase);

    private bool ShowWorkspaceOptions =>
        !string.IsNullOrWhiteSpace(Tenant)
        || _platformScope
        || string.Equals(Error, "WEB_TENANT_REQUIRED", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Error, "WEB_TENANT_INVALID", StringComparison.OrdinalIgnoreCase)
        || string.Equals(Error, "PLATFORM_MEMBERSHIP_SELECTION_REQUIRED", StringComparison.OrdinalIgnoreCase);

    private void OnPlatformScopeChanged(bool value)
    {
        _platformScope = value;
    }

    protected override void OnInitialized()
    {
        if (!string.IsNullOrWhiteSpace(Error))
            _problem = new ApiProblem(
                Error,
                string.IsNullOrWhiteSpace(Detail) ? "Sign-in did not complete." : Detail,
                0,
                new Dictionary<string, string>());
    }
}