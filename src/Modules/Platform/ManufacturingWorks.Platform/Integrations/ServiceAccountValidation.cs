using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ManufacturingWorks.Platform.Identity;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal static class ServiceAccountValidation
{
    internal const string Manage = "platform.integration.manage";
    internal const int MaxServiceAccounts = 20;
    internal const int MaxActiveKeys = 10;
    internal const int MaxNameLength = 120;
    internal const int MaxDescriptionLength = 500;
    internal const string KeyTokenPrefix = "mwk_";

    private static readonly IReadOnlySet<string> AllowedPermissions = RoleCatalog.RoleCodes
        .Where(roleCode => !RoleCatalog.IsPlatformRole(roleCode))
        .SelectMany(roleCode => RoleCatalog.PermissionsFor(roleCode))
        .ToHashSet(StringComparer.Ordinal);

    internal static string Name(string? value)
    {
        var name = value?.Trim() ?? "";

        if (name.Length is 0 or > MaxNameLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SERVICE_ACCOUNT_NAME_INVALID,
                $"A service account name is required and may not exceed {MaxNameLength} characters.",
                new Dictionary<string, string> { ["name"] = $"Required, at most {MaxNameLength} characters." });
        }

        return name;
    }

    internal static string? Description(string? value)
    {
        var description = value?.Trim();

        if (string.IsNullOrEmpty(description))
        {
            return null;
        }

        if (description.Length > MaxDescriptionLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"A service account description may not exceed {MaxDescriptionLength} characters.",
                new Dictionary<string, string> { ["description"] = $"At most {MaxDescriptionLength} characters." });
        }

        return description;
    }

    internal static (bool Present, string? Value) OptionalDescription(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A service account description must be a string or null.",
                new Dictionary<string, string> { ["description"] = "String or null." });
        }

        return (true, Description(value.GetString()));
    }

    internal static string[] Permissions(string[]? values)
    {
        var normalized = new List<string>();
        var invalid = new List<string>();

        foreach (var value in values ?? [])
        {
            var permission = value?.Trim() ?? "";

            if (permission.Length == 0 || !AllowedPermissions.Contains(permission))
            {
                invalid.Add(permission);
                continue;
            }

            normalized.Add(permission);
        }

        if (invalid.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SERVICE_ACCOUNT_PERMISSION_INVALID,
                $"Unknown permission: {string.Join(", ", invalid)}.",
                new Dictionary<string, string> { ["permissions"] = string.Join(", ", invalid) });
        }

        return normalized
            .Distinct(StringComparer.Ordinal)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();
    }

    internal static async Task<Guid[]> LegalEntityIdsAsync(
        PlatformDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid>? values,
        bool allLegalEntities,
        CancellationToken cancellationToken)
    {
        if (allLegalEntities)
        {
            if (values is { Count: > 0 })
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SERVICE_ACCOUNT_LEGAL_ENTITY_INVALID,
                    "Legal entity ids cannot be set when allLegalEntities is true.",
                    new Dictionary<string, string> { ["legalEntityIds"] = "Must be empty when allLegalEntities is true." });
            }

            return [];
        }

        var ids = (values ?? []).Distinct().OrderBy(id => id).ToArray();

        if (ids.Length == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SERVICE_ACCOUNT_LEGAL_ENTITY_INVALID,
                "At least one legal entity id is required when allLegalEntities is false.",
                new Dictionary<string, string> { ["legalEntityIds"] = "At least one legal entity id is required." });
        }

        var valid = await database.LegalEntities
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && ids.Contains(x.Id))
            .Select(x => x.Id)
            .ToListAsync(cancellationToken);
        var validSet = valid.ToHashSet();
        var invalid = ids.Where(id => !validSet.Contains(id)).ToArray();

        if (invalid.Length > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SERVICE_ACCOUNT_LEGAL_ENTITY_INVALID,
                "Every legal entity must belong to the tenant.",
                new Dictionary<string, string> { ["legalEntityIds"] = string.Join(", ", invalid) });
        }

        return ids;
    }

    internal static string[] IpRanges(string[]? values)
    {
        var normalized = new List<string>();
        var invalid = new List<string>();

        foreach (var value in values ?? [])
        {
            var text = value?.Trim() ?? "";

            if (!IpRule.TryParse(text, out _))
            {
                invalid.Add(text);
                continue;
            }

            normalized.Add(text);
        }

        if (invalid.Count > 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SERVICE_ACCOUNT_IP_RANGE_INVALID,
                $"Invalid IP address or CIDR range: {string.Join(", ", invalid)}.",
                new Dictionary<string, string> { ["allowedIpRanges"] = string.Join(", ", invalid) });
        }

        return normalized
            .Distinct(StringComparer.Ordinal)
            .OrderBy(range => range, StringComparer.Ordinal)
            .ToArray();
    }

    internal static bool IsIpAllowed(IPAddress? remoteAddress, string[] ranges)
    {
        if (ranges.Length == 0)
        {
            return true;
        }

        if (remoteAddress is null)
        {
            return false;
        }

        foreach (var range in ranges)
        {
            if (IpRule.TryParse(range, out var rule) && rule.Contains(remoteAddress))
            {
                return true;
            }
        }

        return false;
    }

    internal static string KeyName(string? value)
    {
        var name = value?.Trim() ?? "";

        if (name.Length is 0 or > MaxNameLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_API_KEY_NAME_INVALID,
                $"An API key name is required and may not exceed {MaxNameLength} characters.",
                new Dictionary<string, string> { ["name"] = $"Required, at most {MaxNameLength} characters." });
        }

        return name;
    }

    internal static DateTimeOffset? ExpiresAt(DateTimeOffset? value, DateTimeOffset now)
    {
        if (value is { } expiresAt && expiresAt <= now)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_API_KEY_EXPIRES_AT_INVALID,
                "API key expiry must be in the future.",
                new Dictionary<string, string> { ["expiresAt"] = "A future timestamp is required." });
        }

        return value;
    }

    internal static (Guid Id, string Prefix, string Secret, string Token, string Hash) NewKey()
    {
        var id = Guid.NewGuid();
        var prefix = $"{KeyTokenPrefix}{id:N}";
        var secret = TokenIssuer.CreateOpaqueToken();

        return (id, prefix, secret, $"{prefix}.{secret}", TokenIssuer.HashOpaqueToken(secret));
    }

    internal static bool TryParseKeyToken(string? token, out Guid keyId, out string secret)
    {
        keyId = Guid.Empty;
        secret = "";

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var value = token.Trim();

        if (value.Length > 256 || !value.StartsWith(KeyTokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var separator = value.IndexOf('.');

        if (separator != KeyTokenPrefix.Length + 32 || separator != value.LastIndexOf('.'))
        {
            return false;
        }

        if (!Guid.TryParseExact(value[KeyTokenPrefix.Length..separator], "N", out keyId))
        {
            return false;
        }

        secret = value[(separator + 1)..];

        return secret.Length > 0
            && secret.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }
}

internal sealed record IpRule(IPAddress Address, int PrefixLength)
{
    internal static bool TryParse(string? value, out IpRule rule)
    {
        rule = new IpRule(IPAddress.None, 0);
        var text = value?.Trim() ?? "";

        if (text.Length == 0)
        {
            return false;
        }

        var separator = text.IndexOf('/');
        var addressText = text;
        var prefixLength = -1;

        if (separator >= 0)
        {
            if (separator == 0 || separator != text.LastIndexOf('/') || separator == text.Length - 1)
            {
                return false;
            }

            addressText = text[..separator];

            if (!int.TryParse(text[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out prefixLength))
            {
                return false;
            }
        }

        if (!IPAddress.TryParse(addressText, out var address) || address is null)
        {
            return false;
        }

        var maximumPrefix = address.AddressFamily switch
        {
            AddressFamily.InterNetwork => 32,
            AddressFamily.InterNetworkV6 => 128,
            _ => -1,
        };

        if (maximumPrefix < 0)
        {
            return false;
        }

        if (separator < 0)
        {
            prefixLength = maximumPrefix;
        }

        if (prefixLength < 0 || prefixLength > maximumPrefix)
        {
            return false;
        }

        rule = new IpRule(address, prefixLength);
        return true;
    }

    internal bool Contains(IPAddress candidate)
    {
        var address = Normalize(Address);
        var remote = Normalize(candidate);

        if (address.AddressFamily != remote.AddressFamily)
        {
            return false;
        }

        var ruleBytes = address.GetAddressBytes();
        var candidateBytes = remote.GetAddressBytes();
        var fullBytes = PrefixLength / 8;
        var remainingBits = PrefixLength % 8;

        for (var index = 0; index < fullBytes; index++)
        {
            if (ruleBytes[index] != candidateBytes[index])
            {
                return false;
            }
        }

        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - remainingBits));
        return (ruleBytes[fullBytes] & mask) == (candidateBytes[fullBytes] & mask);
    }

    private static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
