using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class TenancySupport
{
    internal const string StructureManage = "platform.structure.manage";
    internal const string StructureRead = "platform.tenant.read";

    internal static string Code(string? value, string field = "code")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length is 0 or > 32)
        {
            throw new Rejection(
                "PLATFORM_CODE_INVALID",
                "A code is required and may not exceed 32 characters.",
                new Dictionary<string, string> { [field] = "Required, at most 32 characters." });
        }

        return code;
    }

    internal static string Name(string? value, string field = "name")
    {
        var name = value?.Trim() ?? "";

        if (name.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A name is required and may not exceed 200 characters.",
                new Dictionary<string, string> { [field] = "Required, at most 200 characters." });
        }

        return name;
    }

    internal static string CountryCode(string? value, string field = "countryCode")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length != 2 || !code.All(char.IsAsciiLetter))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A country code is two ISO 3166-1 letters.",
                new Dictionary<string, string> { [field] = "Two letters." });
        }

        return code;
    }

    internal static string Currency(string? value, string field = "baseCurrency")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length != 3 || !code.All(char.IsAsciiLetter))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A currency code is three ISO 4217 letters.",
                new Dictionary<string, string> { [field] = "Three letters." });
        }

        return code;
    }

    internal static string TimeZone(string? value, string field = "timeZone")
    {
        var zone = value?.Trim() ?? "";

        try
        {
            if (zone.Length > 0)
            {
                TimeZoneInfo.FindSystemTimeZoneById(zone);
                return zone;
            }
        }
        catch (TimeZoneNotFoundException)
        {
        }
        catch (InvalidTimeZoneException)
        {
        }

        throw new Rejection(
            "PLATFORM_SETTING_VALUE_INVALID",
            "The timezone must exist in the IANA database.",
            new Dictionary<string, string> { [field] = "Unknown IANA timezone." });
    }

    internal static Guid? Actor(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(SessionClaims.UserId), out var id) ? id : null;

    internal static int Limit(HttpRequest request)
    {
        var raw = request.Query["limit"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, out var limit) || limit is < 1 or > 200)
        {
            throw new Rejection("PLATFORM_PAGE_SIZE_EXCEEDED", "limit must be between 1 and 200.");
        }

        return limit;
    }

    internal static Guid? Cursor(HttpRequest request)
    {
        var raw = request.Query["cursor"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var normalized = raw.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');

        byte[] bytes;

        try
        {
            bytes = Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }

        if (bytes.Length != 16)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }

        return new Guid(bytes);
    }

    internal static string EncodeCursor(Guid id) =>
        Convert.ToBase64String(id.ToByteArray()).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    internal static async Task<(List<T> Items, bool HasMore)> PageAsync<T>(
        IQueryable<T> query,
        int limit,
        CancellationToken cancellationToken)
    {
        var rows = await query.Take(limit + 1).ToListAsync(cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(limit);
        }

        return (rows, hasMore);
    }

    internal static int RequireVersion(HttpRequest request, int currentVersion)
    {
        var raw = request.Headers.IfMatch.ToString().Trim().Trim('"');

        if (!int.TryParse(raw, out var version))
        {
            throw new Rejection("PLATFORM_PRECONDITION_REQUIRED", "If-Match is required and must carry the current version.");
        }

        if (version != currentVersion)
        {
            throw new Rejection(
                "PLATFORM_CONCURRENCY_CONFLICT",
                $"The record is at version {currentVersion}.",
                new Dictionary<string, string> { ["version"] = currentVersion.ToString() });
        }

        return currentVersion;
    }

    internal static async Task SaveCodesAsync(
        PlatformDbContext database,
        string code,
        string field,
        CancellationToken cancellationToken)
    {
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            throw new Rejection(
                "PLATFORM_CODE_CONFLICT",
                $"The code {code} already exists in this scope.",
                new Dictionary<string, string> { [field] = code });
        }
    }

    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };

    internal static async Task AuditAsync(
        PlatformDbContext database,
        IServiceProvider services,
        HttpContext http,
        Guid tenantId,
        Guid? legalEntityId,
        Guid? actorUserId,
        string scopeType,
        Guid scopeId,
        string action,
        string entityType,
        Guid entityId,
        object? before,
        object? after,
        CancellationToken cancellationToken)
    {
        if (services.GetService<IAuditTrail>() is { } trail)
        {
            await trail.Append(
                new AuditEntry(action, entityType, entityId, legalEntityId ?? Guid.Empty, before, after),
                cancellationToken);
            return;
        }

        database.AuditRecords.Add(new AuditRecord
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = legalEntityId,
            ActorUserId = actorUserId,
            ScopeType = scopeType,
            ScopeId = scopeId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            BeforeJson = before is null ? null : JsonSerializer.Serialize(before),
            AfterJson = after is null ? null : JsonSerializer.Serialize(after),
            CorrelationId = http.TraceIdentifier,
            OccurredAt = DateTimeOffset.UtcNow,
        });
    }
}

internal sealed record PageView<T>(IReadOnlyList<T> Items, PageMetaView Page);

internal sealed record PageMetaView(string? NextCursor, bool HasMore);

internal sealed record AddressRequest(string? Line1, string? Line2, string? City, string? PostalCode, string? CountryCode);

internal sealed record AddressView(
    string Line1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Line2,
    string City,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PostalCode,
    string CountryCode);

internal static class AddressNormalization
{
    internal static AddressView Normalize(AddressRequest? address, string prefix = "address")
    {
        if (address is null)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A facility address is required.",
                new Dictionary<string, string> { [prefix] = "Required." });
        }

        var line1 = address.Line1?.Trim() ?? "";

        if (line1.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The first address line is required and may not exceed 200 characters.",
                new Dictionary<string, string> { [$"{prefix}.line1"] = "Required, at most 200 characters." });
        }

        var line2 = string.IsNullOrWhiteSpace(address.Line2) ? null : address.Line2.Trim();

        if (line2?.Length > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The second address line may not exceed 200 characters.",
                new Dictionary<string, string> { [$"{prefix}.line2"] = "At most 200 characters." });
        }

        var city = address.City?.Trim() ?? "";

        if (city.Length is 0 or > 100)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The city is required and may not exceed 100 characters.",
                new Dictionary<string, string> { [$"{prefix}.city"] = "Required, at most 100 characters." });
        }

        var postalCode = string.IsNullOrWhiteSpace(address.PostalCode) ? null : address.PostalCode.Trim();

        if (postalCode?.Length > 32)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The postal code may not exceed 32 characters.",
                new Dictionary<string, string> { [$"{prefix}.postalCode"] = "At most 32 characters." });
        }

        var countryCode = TenancySupport.CountryCode(address.CountryCode, $"{prefix}.countryCode");

        return new AddressView(line1, line2, city, postalCode, countryCode);
    }
}

internal sealed record TenantView(
    Guid Id,
    int Version,
    string LegalName,
    string CountryCode,
    string TimeZone,
    string BaseCurrency,
    string Status,
    DateTimeOffset ProvisionedAt)
{
    internal static TenantView From(Tenant tenant) => new(
        tenant.Id,
        tenant.Version,
        tenant.LegalName,
        tenant.CountryCode,
        tenant.TimeZone,
        tenant.BaseCurrency,
        tenant.Status,
        tenant.ProvisionedAt);
}

internal sealed record OrganizationView(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string Status,
    DateTimeOffset CreatedAt)
{
    internal static OrganizationView From(Organization organization) => new(
        organization.Id,
        organization.Version,
        organization.Code,
        organization.Name,
        organization.Status,
        organization.CreatedAt);
}

internal sealed record LegalEntityView(
    Guid Id,
    int Version,
    Guid OrganizationId,
    string Code,
    string Name,
    string CountryCode,
    string TimeZone,
    string BaseCurrency,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeactivatedAt)
{
    internal static LegalEntityView From(LegalEntity entity) => new(
        entity.Id,
        entity.Version,
        entity.OrganizationId,
        entity.Code,
        entity.Name,
        entity.CountryCode,
        entity.TimeZone,
        entity.BaseCurrency,
        entity.Status,
        entity.CreatedAt,
        entity.DeactivatedAt);
}

internal sealed record FacilityView(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    string Code,
    string Name,
    AddressView Address,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeactivatedAt)
{
    internal static FacilityView From(Facility facility) => new(
        facility.Id,
        facility.Version,
        facility.LegalEntityId,
        facility.Code,
        facility.Name,
        new AddressView(
            facility.AddressLine1,
            facility.AddressLine2,
            facility.City,
            facility.PostalCode,
            facility.CountryCode),
        facility.Status,
        facility.CreatedAt,
        facility.DeactivatedAt);
}

internal sealed record WarehouseView(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    Guid? FacilityId,
    string Code,
    string Name,
    Guid? DefaultStorageLocationId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeactivatedAt)
{
    internal static WarehouseView From(Warehouse warehouse, Guid? defaultStorageLocationId) => new(
        warehouse.Id,
        warehouse.Version,
        warehouse.LegalEntityId,
        warehouse.FacilityId,
        warehouse.Code,
        warehouse.Name,
        defaultStorageLocationId,
        warehouse.Status,
        warehouse.CreatedAt,
        warehouse.DeactivatedAt);
}

internal sealed record StorageLocationView(
    Guid Id,
    int Version,
    Guid WarehouseId,
    string Code,
    string Name,
    bool IsDefault,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DeactivatedAt)
{
    internal static StorageLocationView From(StorageLocation location) => new(
        location.Id,
        location.Version,
        location.WarehouseId,
        location.Code,
        location.Name,
        location.IsDefault,
        location.Status,
        location.CreatedAt,
        location.DeactivatedAt);
}

internal sealed record DepartmentView(
    Guid Id,
    int Version,
    Guid LegalEntityId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? FacilityId,
    string Code,
    string Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CostCenterCode,
    string Status,
    DateTimeOffset CreatedAt)
{
    internal static DepartmentView From(Department department) => new(
        department.Id,
        department.Version,
        department.LegalEntityId,
        department.FacilityId,
        department.Code,
        department.Name,
        department.CostCenterCode,
        department.Status,
        department.CreatedAt);
}
