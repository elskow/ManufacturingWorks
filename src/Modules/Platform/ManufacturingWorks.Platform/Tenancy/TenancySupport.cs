using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Control;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.Platform.Tenancy;

internal static class TenancySupport
{
    internal const string StructureManage = "platform.structure.manage";
    internal const string StructureRead = "platform.tenant.read";

    internal static string? WarehouseZone(string? value)
    {
        var zone = (value ?? "").Trim().ToUpperInvariant();

        if (zone.Length == 0)
        {
            return null;
        }

        if (zone.Length > 32 || zone.Any(character => !(char.IsLetterOrDigit(character) || character is '-' or '_')))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A storage zone is at most 32 letters, digits, dashes, or underscores.",
                new Dictionary<string, string> { ["zone"] = "Up to 32 letters, digits, dashes, or underscores." });
        }

        return zone;
    }

    internal static decimal? CapacityQuantity(decimal? value)
    {
        if (value is not { } quantity)
        {
            return null;
        }

        if (quantity < 0 || decimal.Round(quantity, 6) != quantity)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Capacity quantity is a non-negative amount with at most six decimal places.",
                new Dictionary<string, string> { ["capacityQuantity"] = "Non-negative, at most six decimal places." });
        }

        return ManufacturingWorks.SharedKernel.Amounts.RoundQuantity(quantity);
    }

    internal static int Priority(int value, string field)
    {
        if (value is < 0 or > 999)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} is between 0 and 999 (lower is preferred).",
                new Dictionary<string, string> { [field] = "0 to 999." });
        }

        return value;
    }

    internal static string Code(string? value, string field = "code")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length is 0 or > 32)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_INVALID,
                "A code is required and may not exceed 32 characters.",
                new Dictionary<string, string> { [field] = "Required, at most 32 characters." });
        }

        return code;
    }

    internal static string? TaxRegistrationNumber(string? value, string countryCode)
    {
        if (string.Equals(countryCode, "ID", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value))
        {
            var digits = value.Trim().Replace(".", "").Replace("-", "").Replace(" ", "");

            if (digits.Length is 15 or 16 && digits.All(char.IsAsciiDigit))
            {
                return digits;
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An Indonesian legal-entity tax registration number (NPWP/NIK) must have 15 or 16 digits.",
                new Dictionary<string, string> { ["taxRegistrationNumber"] = "15 or 16 digits after removing punctuation." });
        }

        return OptionalText(value, 32, "taxRegistrationNumber");
    }

    internal static string? TaxOfficeCode(string? value) => OptionalText(value, 8, "taxOfficeCode");

    internal static string? RegisteredAddress(string? value) => OptionalText(value, 512, "registeredAddress");

    private static string? OptionalText(string? value, int maxLength, string field)
    {
        var text = value?.Trim();

        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return text;
    }

    internal static string Name(string? value, string field = "name")
    {
        var name = value?.Trim() ?? "";

        if (name.Length is 0 or > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A name is required and may not exceed 200 characters.",
                new Dictionary<string, string> { [field] = "Required, at most 200 characters." });
        }

        return name;
    }

    internal static readonly object Unset = new();

    internal static bool TryGuid(object? value, out Guid id)
    {
        if (value is string text)
        {
            return Guid.TryParse(text, out id);
        }

        if (value is JsonElement { ValueKind: JsonValueKind.String } element)
        {
            return Guid.TryParse(element.GetString(), out id);
        }

        id = Guid.Empty;
        return false;
    }

    internal static Rejection StructureInUse(string field, Guid id, string message) =>
        new(
            RejectionCodes.PLATFORM_STRUCTURE_IN_USE,
            message,
            new Dictionary<string, string> { [field] = id.ToString() });

    internal static string CountryCode(string? value, string field = "countryCode")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length != 2 || !code.All(char.IsAsciiLetter))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A currency code is three ISO 4217 letters.",
                new Dictionary<string, string> { [field] = "Three letters." });
        }

        if (!CurrencyCodes.IsIso4217(code))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CURRENCY_INVALID,
                $"{code} is not an ISO 4217 currency code.",
                new Dictionary<string, string> { [field] = "An ISO 4217 currency code is required." });
        }

        return code;
    }

    internal static string TimeZone(string? value, string field = "timeZone")
    {
        var zone = value?.Trim() ?? "";

        if (zone.Length > 0 && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            return zone;
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "The timezone must exist in the IANA database.",
            new Dictionary<string, string> { [field] = "Unknown IANA timezone." });
    }

    internal static DateOnly ProvisionDate(string timeZone) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime)
            : DateOnly.FromDateTime(DateTimeOffset.UtcNow.UtcDateTime);

    internal static Guid? Actor(ClaimsPrincipal principal) =>
        Guid.TryParse(principal.FindFirstValue(SessionClaims.UserId), out var id) ? id : null;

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
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CODE_CONFLICT,
                $"The code {code} already exists in this scope.",
                new Dictionary<string, string> { [field] = code });
        }
    }


    internal static AuditRecord Record(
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
        object? after) =>
        new()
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
            BeforeJson = AuditJson.Serialize(before),
            AfterJson = AuditJson.Serialize(after),
            CorrelationId = http.TraceIdentifier,
            OccurredAt = DateTimeOffset.UtcNow,
        };

    internal static async Task AuditAsync(
        PlatformDbContext database,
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
        database.AuditRecords.Add(Record(
            http,
            tenantId,
            legalEntityId,
            actorUserId,
            scopeType,
            scopeId,
            action,
            entityType,
            entityId,
            before,
            after));

        await database.SaveChangesAsync(cancellationToken);
    }

    internal static void AddStructureEvent(
        PlatformDbContext database,
        HttpContext http,
        Guid tenantId,
        string nodeType,
        Guid nodeId,
        Guid? parentId,
        string changeType,
        Guid? legalEntityId,
        DateTimeOffset effectiveFrom)
    {
        var eventId = Guid.NewGuid();

        PlatformOutbox.Add(database, PlatformOutbox.Create(
            tenantId,
            eventId,
            "OrganizationStructureChanged",
            new
            {
                eventId,
                tenantId,
                nodeType,
                nodeId,
                parentId,
                changeType,
                legalEntityId,
                effectiveFrom,
            },
            effectiveFrom,
            http.TraceIdentifier));
    }

    internal static void AddDocumentSeriesConfiguredEvent(
        PlatformDbContext database,
        HttpContext http,
        DocumentSeries series)
    {
        var eventId = Guid.NewGuid();
        var occurredAt = DateTimeOffset.UtcNow;

        PlatformOutbox.Add(database, PlatformOutbox.Create(
            series.TenantId,
            eventId,
            "DocumentSeriesConfigured",
            new
            {
                eventId,
                tenantId = series.TenantId,
                legalEntityId = series.LegalEntityId,
                module = series.Module,
                docType = series.DocumentType,
                prefix = series.Prefix,
                isFinancial = series.Financial,
                seriesYear = series.Year,
            },
            occurredAt,
            http.TraceIdentifier));
    }
}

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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A facility address is required.",
                new Dictionary<string, string> { [prefix] = "Required." });
        }

        var line1 = address.Line1?.Trim() ?? "";

        if (line1.Length is 0 or > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The first address line is required and may not exceed 200 characters.",
                new Dictionary<string, string> { [$"{prefix}.line1"] = "Required, at most 200 characters." });
        }

        var line2 = string.IsNullOrWhiteSpace(address.Line2) ? null : address.Line2.Trim();

        if (line2?.Length > 200)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The second address line may not exceed 200 characters.",
                new Dictionary<string, string> { [$"{prefix}.line2"] = "At most 200 characters." });
        }

        var city = address.City?.Trim() ?? "";

        if (city.Length is 0 or > 100)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The city is required and may not exceed 100 characters.",
                new Dictionary<string, string> { [$"{prefix}.city"] = "Required, at most 100 characters." });
        }

        var postalCode = string.IsNullOrWhiteSpace(address.PostalCode) ? null : address.PostalCode.Trim();

        if (postalCode?.Length > 32)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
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
    string? TaxRegistrationNumber,
    bool IsVatRegistered,
    string? TaxOfficeCode,
    string? RegisteredAddress,
    string Status,
    bool LegalHold,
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
        entity.TaxRegistrationNumber,
        entity.IsVatRegistered,
        entity.TaxOfficeCode,
        entity.RegisteredAddress,
        entity.Status,
        entity.LegalHold,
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
    DateTimeOffset? DeactivatedAt,
    string? Zone,
    decimal? CapacityQuantity,
    int PutawayPriority,
    int PickPriority)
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
        location.DeactivatedAt,
        location.Zone,
        location.CapacityQuantity,
        location.PutawayPriority,
        location.PickPriority);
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
