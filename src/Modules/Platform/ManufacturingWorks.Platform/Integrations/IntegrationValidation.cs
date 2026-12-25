using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Platform.Integrations;

internal static class IntegrationValidation
{
    internal const string Manage = "platform.integration.manage";
    internal const int MaxModuleLength = 64;
    internal const int MaxEntityTypeLength = 128;
    internal const int MaxExternalSystemLength = 128;
    internal const int MaxExternalIdLength = 256;
    internal const int MaxSourceLength = 128;
    internal const int MaxKeyLength = 256;
    internal const int MaxPayloadLength = 1_000_000;
    internal const int MaxErrorLength = 1000;
    internal const int MaxDetailLength = 1000;

    internal static async Task<(SessionIdentity Session, Guid TenantId)> AuthorizeAsync(
        ClaimsPrincipal principal,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(Manage, ScopeType.Tenant, tenantId, cancellationToken);
        return (session, tenantId);
    }

    internal static string Required(
        string? value,
        string field,
        int maxLength,
        string code)
    {
        var text = value?.Trim() ?? "";

        if (text.Length == 0 || text.Length > maxLength)
        {
            throw new Rejection(
                code,
                $"{field} is required and may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"Required, at most {maxLength} characters." });
        }

        return text;
    }

    internal static string? Optional(
        string? value,
        string field,
        int maxLength,
        string code)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength)
        {
            throw new Rejection(
                code,
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return text;
    }

    internal static Guid RequiredEntityId(Guid? value)
    {
        if (value is null || value == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_EXTERNAL_REFERENCE_INVALID,
                "entityId is required.",
                new Dictionary<string, string> { ["entityId"] = "A non-empty UUID is required." });
        }

        return value.Value;
    }

    internal static string? QueryString(HttpRequest request, string field)
    {
        var value = request.Query[field].ToString().Trim();
        return value.Length == 0 ? null : value;
    }

    internal static Guid? QueryGuid(HttpRequest request, string field)
    {
        var value = QueryString(request, field);

        if (value is null)
        {
            return null;
        }

        if (!Guid.TryParse(value, out var id) || id == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be a UUID.",
                new Dictionary<string, string> { [field] = "A UUID is required." });
        }

        return id;
    }

    internal static DateTimeOffset? QueryDate(HttpRequest request, string field)
    {
        var value = QueryString(request, field);

        if (value is null)
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} must be an ISO-8601 timestamp.",
                new Dictionary<string, string> { [field] = "An ISO-8601 timestamp is required." });
        }

        return parsed;
    }

    internal static void ValidateDateRange(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (from is { } start && to is { } end && start > end)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "from must not be after to.",
                new Dictionary<string, string> { ["from"] = "Must not be after to." });
        }
    }

    internal static string PayloadFromJsonElement(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            throw InvalidPayload();
        }

        var raw = value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : value.GetRawText();

        return ValidatePayload(raw);
    }

    internal static string ValidatePayload(string? payload)
    {
        if (string.IsNullOrEmpty(payload) || payload.Length > MaxPayloadLength)
        {
            throw InvalidPayload();
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            throw InvalidPayload();
        }

        return payload;
    }

    internal static string? ResponseJson(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value.Length > MaxPayloadLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                $"responseJson may not exceed {MaxPayloadLength} characters.",
                new Dictionary<string, string> { ["responseJson"] = $"At most {MaxPayloadLength} characters." });
        }

        try
        {
            using var document = JsonDocument.Parse(value);
        }
        catch (JsonException)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                "responseJson must be valid JSON.",
                new Dictionary<string, string> { ["responseJson"] = "Valid JSON is required." });
        }

        return value;
    }

    internal static string InboxSource(string? value) =>
        Required(value, "source", MaxSourceLength, RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID);

    internal static string? InboxKey(string? value, string field) =>
        Optional(value, field, MaxKeyLength, RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID);

    internal static void RequireInboxKey(string? externalId, string? idempotencyKey)
    {
        if (externalId is not null || idempotencyKey is not null)
        {
            return;
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
            "An externalId or idempotencyKey is required.",
            new Dictionary<string, string>
            {
                ["externalId"] = "Provide externalId or idempotencyKey.",
                ["idempotencyKey"] = "Provide externalId or idempotencyKey."
            });
    }

    internal static string InboxError(string? value)
    {
        var text = value?.Trim() ?? "";

        if (text.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                "error is required.",
                new Dictionary<string, string> { ["error"] = "Required." });
        }

        return text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];
    }

    internal static string HashPayload(string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

    internal static string? TruncateOrNull(string? value, int maximum) =>
        string.IsNullOrEmpty(value)
            ? null
            : value.Length <= maximum
                ? value
                : value[..maximum];

    private static Rejection InvalidPayload() =>
        new(
            RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
            $"A valid JSON payload is required and may not exceed {MaxPayloadLength} characters.",
            new Dictionary<string, string> { ["payload"] = "Valid JSON is required." });
}

internal static class IntegrationCursor
{
    internal static string Encode(DateTimeOffset occurredAt, Guid id) =>
        CursorCodec.Encode(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{occurredAt.UtcTicks}:{id:N}")));

    internal static (DateTimeOffset OccurredAt, Guid Id) Decode(string raw)
    {
        var bytes = CursorCodec.Decode(raw);
        var payload = Encoding.UTF8.GetString(bytes);
        var separator = payload.IndexOf(':');

        if (separator <= 0
            || !long.TryParse(payload.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTimeOffset.MinValue.UtcTicks
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParse(payload.AsSpan(separator + 1), out var id))
        {
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }

        return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }
}
