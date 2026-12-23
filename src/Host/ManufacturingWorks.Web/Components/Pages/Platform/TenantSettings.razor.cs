using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class TenantSettings
{
    private bool _loading = true;
    private bool _saving;
    private ApiProblem? _problem;
    private string? _success;
    private int? _version;
    private string _mfaPolicy = "optional";
    private string _defaultTimeZone = "";
    private int _accessTokenMinutes = 15;
    private int _refreshTokenHours = 8;
    private int _idleTimeoutMinutes = 30;
    private int _auditRetentionYears = 10;
    private string _allowlist = "";

    private bool _canManage => Session.TenantId is not null && Session.HasPermission("platform.settings.manage");

    protected override async Task OnInitializedAsync()
    {
        if (!_canManage)
        {
            _loading = false;
            return;
        }

        var result = await Api.GetAsync<TenantSettingsView>("tenant-settings");

        if (result.Ok && result.Value is not null)
        {
            Apply(result.Value);
        }
        else
        {
            _problem = result.Problem;
        }

        _loading = false;
    }

    private async Task SaveAsync()
    {
        if (_version is not { } version)
        {
            return;
        }

        _saving = true;
        _problem = null;
        _success = null;

        var result = await Api.PatchAsync<TenantSettingsView>(
            "tenant-settings",
            new
            {
                mfaPolicy = _mfaPolicy,
                defaultTimeZone = _defaultTimeZone.Trim(),
                accessTokenMinutes = _accessTokenMinutes,
                refreshTokenHours = _refreshTokenHours,
                idleTimeoutMinutes = _idleTimeoutMinutes,
                auditRetentionYears = _auditRetentionYears,
                attachmentMimeAllowlist = ParseAllowlist(_allowlist),
            },
            version);

        if (result.Ok && result.Value is not null)
        {
            Apply(result.Value);
            _success = "Tenant settings saved. New limits apply to the next authenticated request.";
        }
        else
        {
            _problem = result.Problem;
        }

        _saving = false;
    }

    private void Apply(TenantSettingsView settings)
    {
        _version = settings.Version;
        _mfaPolicy = settings.MfaPolicy;
        _defaultTimeZone = settings.DefaultTimeZone;
        _accessTokenMinutes = settings.AccessTokenMinutes;
        _refreshTokenHours = settings.RefreshTokenHours;
        _idleTimeoutMinutes = settings.IdleTimeoutMinutes;
        _auditRetentionYears = settings.AuditRetentionYears;
        _allowlist = string.Join(", ", settings.AttachmentMimeAllowlist);
    }

    private static string[] ParseAllowlist(string value) =>
        value
            .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(item => item.ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
}
