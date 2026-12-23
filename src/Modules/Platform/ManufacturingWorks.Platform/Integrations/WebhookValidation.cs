using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using ManufacturingWorks.SharedKernel;

namespace ManufacturingWorks.Platform.Integrations;

internal static class WebhookValidation
{
    internal const string Manage = "platform.integration.manage";
    internal const int MaxSubscriptions = 20;
    internal const int MaxEventTypes = 64;

    internal static string Name(string? value)
    {
        var name = value?.Trim() ?? "";

        if (name.Length is 0 or > 80)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_NAME_INVALID,
                "A webhook name is required and may not exceed 80 characters.",
                new Dictionary<string, string> { ["name"] = "Required, at most 80 characters." });
        }

        return name;
    }

    internal static string Url(string? value, bool development)
    {
        var url = value?.Trim() ?? "";

        if (url.Length is 0 or > WebhookUrlPolicy.MaximumLength
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || uri.Host.Length == 0
            || uri.UserInfo.Length > 0
            || uri.Fragment.Length > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_URL_INVALID,
                "A webhook URL must be an absolute http or https URL without credentials or a fragment, at most 2048 characters.",
                new Dictionary<string, string> { ["url"] = "Absolute http or https URL without credentials or a fragment." });
        }

        if (uri.Scheme == Uri.UriSchemeHttp && (!development || !WebhookUrlPolicy.IsPrivateHost(uri.Host)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_URL_INVALID,
                "Plain http is permitted only for loopback or private addresses in Development.",
                new Dictionary<string, string> { ["url"] = "Use https, or a loopback/private address in Development." });
        }

        return url;
    }

    internal static string[] EventTypes(string[]? values)
    {
        var normalized = (values ?? [])
            .Select(value => value?.Trim() ?? "")
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (normalized.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_EVENT_INVALID,
                "At least one event type is required and a subscription may select at most 64.",
                new Dictionary<string, string> { ["eventTypes"] = "1 to 64 event types." });
        }

        if (normalized.Contains(WebhookCatalog.Wildcard, StringComparer.Ordinal))
        {
            if (normalized.Length > 1)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_WEBHOOK_EVENT_INVALID,
                    "The wildcard event type cannot be combined with named event types.",
                    new Dictionary<string, string> { ["eventTypes"] = "Use * alone or name each event type." });
            }

            return [WebhookCatalog.Wildcard];
        }

        var expanded = new List<string>();
        var unknown = new List<string>();

        foreach (var entry in normalized)
        {
            if (entry.Contains(':'))
            {
                if (WebhookCatalog.IsKnownQualified(entry))
                {
                    expanded.Add(entry);
                }
                else
                {
                    unknown.Add(entry);
                }

                continue;
            }

            if (!WebhookCatalog.IsKnown(entry))
            {
                unknown.Add(entry);
                continue;
            }

            var modules = WebhookCatalog.ModulesOfType(entry);

            foreach (var module in modules)
            {
                expanded.Add(WebhookCatalog.Qualify(module, entry));
            }
        }

        if (unknown.Count > 0)
        {
            var allowed = AllowedEventTypes();
            var allowedValues = string.Join(", ", allowed);

            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_EVENT_UNKNOWN,
                $"Unknown event type: {string.Join(", ", unknown)}. Allowed event types: {allowedValues}.",
                new Dictionary<string, string>
                {
                    ["eventTypes"] = string.Join(", ", unknown),
                    ["allowedEventTypes"] = allowedValues,
                });
        }

        var qualified = expanded.Distinct(StringComparer.Ordinal).ToArray();

        if (qualified.Length is 0 or > MaxEventTypes)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_WEBHOOK_EVENT_INVALID,
                "At least one event type is required and a subscription may select at most 64.",
                new Dictionary<string, string> { ["eventTypes"] = "1 to 64 event types." });
        }

        return qualified;
    }

    private static string[] AllowedEventTypes() =>
        WebhookCatalog.Modules
            .SelectMany(module => module.Types.Select(type => WebhookCatalog.Qualify(module.Module, type)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();

    internal static string NewSecret() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');

    internal static string Truncate(string? value, int maximum) =>
        value is null ? "" : value.Length <= maximum ? value : value[..maximum];

    internal static bool IsValidJson(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(value);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}

internal static class WebhookUrlPolicy
{
    internal const int MaximumLength = 2048;

    internal static bool IsPrivateHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && !IsPublic(address));

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();

            return bytes[0] switch
            {
                0 or 10 or 127 => false,
                100 when (bytes[1] & 0xC0) == 64 => false,
                169 when bytes[1] == 254 => false,
                172 when (bytes[1] & 0xF0) == 16 => false,
                192 when bytes[1] == 168 => false,
                >= 224 => false,
                _ => true,
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return !(address.IsIPv6LinkLocal
                || address.IsIPv6SiteLocal
                || address.IsIPv6UniqueLocal
                || address.IsIPv6Multicast);
        }

        return false;
    }
}
