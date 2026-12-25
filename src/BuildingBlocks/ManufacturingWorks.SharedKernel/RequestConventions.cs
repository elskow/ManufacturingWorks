using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.SharedKernel;

public static class RequestConventions
{
    public static string IdempotencyKey(this HttpRequest request)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();

        if (key.Length is 0 or > Limits.IdempotencyKeyMaxLength)
        {
            throw InvalidKey();
        }

        return key;
    }

    public static int Limit(this HttpRequest request)
    {
        var raw = request.Query["limit"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, out var limit) || limit is < 1 or > 200)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PAGE_SIZE_EXCEEDED, "limit must be between 1 and 200.");
        }

        return limit;
    }

    public static Guid? Cursor(this HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var bytes = CursorCodec.Decode(raw);

        if (bytes.Length != 16)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }

        return new Guid(bytes);
    }

    public static int ParseVersion(this HttpRequest request)
    {
        var raw = request.Headers.IfMatch.ToString().Trim();

        if (raw.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[2..].Trim();
        }

        raw = raw.Trim('"');

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
        {
            throw new Rejection(RejectionCodes.PLATFORM_PRECONDITION_REQUIRED, "If-Match is required and must carry the current version.");
        }

        return version;
    }

    public static int RequireVersion(this HttpRequest request, int currentVersion)
    {
        var version = request.ParseVersion();

        if (version != currentVersion)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {currentVersion}.",
                new Dictionary<string, string> { ["version"] = currentVersion.ToString(CultureInfo.InvariantCulture) });
        }

        return currentVersion;
    }

    public static void SetVersionHeader(this HttpContext context, int version) =>
        context.Response.Headers.ETag = $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    private static Rejection InvalidKey() =>
        new(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            $"Idempotency-Key is required and may not exceed {Limits.IdempotencyKeyMaxLength} characters.",
            new Dictionary<string, string> { ["Idempotency-Key"] = $"Required, at most {Limits.IdempotencyKeyMaxLength} characters." });
}

public static class CursorCodec
{
    public static string Encode(Guid id) => Encode(id.ToByteArray());

    public static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static byte[] Decode(string raw)
    {
        var normalized = raw.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');

        try
        {
            return Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid for this collection.");
        }
    }
}
