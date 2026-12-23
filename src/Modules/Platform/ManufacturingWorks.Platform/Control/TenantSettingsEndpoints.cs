using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Access;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

internal static class TenantSettingsEndpoints
{
    private static readonly Regex MimePattern = new(
        "^[a-z]+/[a-z0-9.+-]+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal sealed record SettingsView(
        Guid TenantId,
        int Version,
        string MfaPolicy,
        string DefaultTimeZone,
        int AccessTokenMinutes,
        int RefreshTokenHours,
        int IdleTimeoutMinutes,
        string[] AttachmentMimeAllowlist,
        int AuditRetentionYears)
    {
        internal static SettingsView From(TenantSettings settings) => new(
            settings.TenantId,
            settings.Version,
            settings.MfaPolicy,
            settings.DefaultTimeZone,
            settings.AccessTokenMinutes,
            settings.RefreshTokenHours,
            settings.IdleTimeoutMinutes,
            settings.AttachmentMimeAllowlist,
            settings.AuditRetentionYears);
    }

    internal sealed class PatchRequest
    {
        public string? MfaPolicy { get; set; }

        public string? DefaultTimeZone { get; set; }

        public int? AccessTokenMinutes { get; set; }

        public int? RefreshTokenHours { get; set; }

        public int? IdleTimeoutMinutes { get; set; }

        public string[]? AttachmentMimeAllowlist { get; set; }

        public int? AuditRetentionYears { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Unknown { get; set; }
    }

    internal static async Task<IResult> Get(
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await AccessSupport.DemandTenantScopeAsync(authorizer, "platform.settings.manage", session.RequiredTenantId, cancellationToken);
        var settings = await database.TenantSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == session.RequiredTenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The tenant has no settings record.");

        http.SetVersionHeader(settings.Version);

        return Results.Ok(SettingsView.From(settings));
    }

    internal static async Task<IResult> Patch(
        PatchRequest request,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        ClaimsPrincipal principal,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand("platform.settings.manage");
        var tenantId = session.RequiredTenantId;
        await AccessSupport.DemandTenantScopeAsync(authorizer, "platform.settings.manage", tenantId, cancellationToken);

        var settings = await database.TenantSettings
            .FirstOrDefaultAsync(x => x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The tenant has no settings record.");

        var version = http.Request.RequireVersion(settings.Version);

        if (request.Unknown is { Count: > 0 } unknown)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_UNKNOWN,
                $"Unknown setting: {string.Join(", ", unknown.Keys)}.",
                unknown.Keys.ToDictionary(x => x, _ => "Unknown setting."));
        }

        var mfaPolicy = request.MfaPolicy is null ? settings.MfaPolicy : MfaPolicy(request.MfaPolicy);
        var defaultTimeZone = request.DefaultTimeZone is null
            ? settings.DefaultTimeZone
            : TenancySupport.TimeZone(request.DefaultTimeZone, "defaultTimeZone");
        var accessTokenMinutes = request.AccessTokenMinutes is null
            ? settings.AccessTokenMinutes
            : Range(request.AccessTokenMinutes.Value, 1, 1440, "accessTokenMinutes");
        var refreshTokenHours = request.RefreshTokenHours is null
            ? settings.RefreshTokenHours
            : Range(request.RefreshTokenHours.Value, 1, 720, "refreshTokenHours");
        var idleTimeoutMinutes = request.IdleTimeoutMinutes is null
            ? settings.IdleTimeoutMinutes
            : Range(request.IdleTimeoutMinutes.Value, 1, 10080, "idleTimeoutMinutes");
        var allowlist = request.AttachmentMimeAllowlist is null
            ? settings.AttachmentMimeAllowlist
            : MimeAllowlist(request.AttachmentMimeAllowlist);
        var auditRetentionYears = request.AuditRetentionYears is null
            ? settings.AuditRetentionYears
            : Range(
                request.AuditRetentionYears.Value,
                TenantSettings.MinimumAuditRetentionYears,
                TenantSettings.MaximumAuditRetentionYears,
                "auditRetentionYears");

        var allowlistChanged = !allowlist.SequenceEqual(settings.AttachmentMimeAllowlist, StringComparer.Ordinal);

        if (mfaPolicy == settings.MfaPolicy
            && defaultTimeZone == settings.DefaultTimeZone
            && accessTokenMinutes == settings.AccessTokenMinutes
            && refreshTokenHours == settings.RefreshTokenHours
            && idleTimeoutMinutes == settings.IdleTimeoutMinutes
            && !allowlistChanged
            && auditRetentionYears == settings.AuditRetentionYears)
        {
            http.SetVersionHeader(settings.Version);

            return Results.Ok(SettingsView.From(settings));
        }

        var updated = settings with
        {
            Version = version + 1,
            MfaPolicy = mfaPolicy,
            DefaultTimeZone = defaultTimeZone,
            AccessTokenMinutes = accessTokenMinutes,
            RefreshTokenHours = refreshTokenHours,
            IdleTimeoutMinutes = idleTimeoutMinutes,
            AttachmentMimeAllowlist = allowlist,
            AuditRetentionYears = auditRetentionYears,
        };

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var changes = new List<(string Key, object? Before, object? After)>();

        if (mfaPolicy != settings.MfaPolicy)
        {
            changes.Add(("mfaPolicy", settings.MfaPolicy, mfaPolicy));
        }

        if (defaultTimeZone != settings.DefaultTimeZone)
        {
            changes.Add(("defaultTimeZone", settings.DefaultTimeZone, defaultTimeZone));
        }

        if (accessTokenMinutes != settings.AccessTokenMinutes)
        {
            changes.Add(("accessTokenMinutes", settings.AccessTokenMinutes, accessTokenMinutes));
        }

        if (refreshTokenHours != settings.RefreshTokenHours)
        {
            changes.Add(("refreshTokenHours", settings.RefreshTokenHours, refreshTokenHours));
        }

        if (idleTimeoutMinutes != settings.IdleTimeoutMinutes)
        {
            changes.Add(("idleTimeoutMinutes", settings.IdleTimeoutMinutes, idleTimeoutMinutes));
        }

        if (allowlistChanged)
        {
            changes.Add(("attachmentMimeAllowlist", settings.AttachmentMimeAllowlist, allowlist));
        }

        if (auditRetentionYears != settings.AuditRetentionYears)
        {
            changes.Add(("auditRetentionYears", settings.AuditRetentionYears, auditRetentionYears));
        }

        var occurredAt = DateTimeOffset.UtcNow;

        foreach (var change in changes)
        {
            database.AuditRecords.Add(TenancySupport.Record(
                http,
                tenantId,
                null,
                session.UserId,
                "tenant",
                tenantId,
                "updated",
                "TenantSettings",
                tenantId,
                new { key = change.Key, value = change.Before },
                new { key = change.Key, value = change.After }));

            var eventId = Guid.NewGuid();
            PlatformOutbox.Add(database, PlatformOutbox.Create(
                tenantId,
                eventId,
                "TenantSettingsChanged",
                new
                {
                    eventId,
                    tenantId,
                    settingKey = change.Key,
                    previousValue = change.Before,
                    newValue = change.After,
                    actorId = session.UserId,
                    occurredAt,
                },
                occurredAt,
                http.TraceIdentifier));
        }

        database.Entry(settings).CurrentValues.SetValues(updated);
        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        http.SetVersionHeader(updated.Version);

        return Results.Ok(SettingsView.From(updated));
    }

    private static string MfaPolicy(string value) => value.Trim().ToLowerInvariant() switch
    {
        "optional" => "optional",
        "required" => "required",
        _ => throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "The MFA policy is optional or required.",
            new Dictionary<string, string> { ["mfaPolicy"] = "optional or required." }),
    };

    private static int Range(int value, int minimum, int maximum, string field)
    {
        if (value < minimum || value > maximum)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is between {minimum} and {maximum}.",
                new Dictionary<string, string> { [field] = $"Between {minimum} and {maximum}." });
        }

        return value;
    }

    private static string[] MimeAllowlist(string[] values)
    {
        var normalized = values
            .Select(x => x.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length > 20 || normalized.Any(x => !MimePattern.IsMatch(x)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The attachment allowlist holds at most 20 lower-case MIME types.",
                new Dictionary<string, string> { ["attachmentMimeAllowlist"] = "At most 20 lower-case MIME types." });
        }

        return normalized;
    }
}
