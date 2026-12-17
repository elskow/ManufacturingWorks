using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal static class MasterDataSupport
{
    private static readonly JsonSerializerOptions EventSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static (SessionIdentity Session, Guid TenantId) Authenticate(HttpContext context, string permission)
    {
        var session = context.User.Session();
        var tenantId = session.RequiredTenantId;
        session.Demand(permission);
        return (session, tenantId);
    }

    internal static Guid RequiredTenant(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "A tenant session is required.");
        return context.User.Session().RequiredTenantId;
    }

    internal static string Code(string? value, string field = "code")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length is 0 or > 32 || code.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CODE_INVALID,
                "A code is 1 to 32 characters and uses letters, digits, dot, underscore, or hyphen.",
                new Dictionary<string, string> { [field] = "1 to 32 characters: A-Z, 0-9, dot, underscore, hyphen." });
        }

        return code;
    }

    internal static string Name(string? value, int maximumLength, string field = "name")
    {
        var name = value?.Trim() ?? "";

        if (name.Length is 0 || name.Length > maximumLength)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"A name is required and may not exceed {maximumLength} characters.",
                new Dictionary<string, string> { [field] = $"Required, at most {maximumLength} characters." });
        }

        return name;
    }

    internal static string? Description(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var description = value.Trim();

        if (description.Length == 0)
        {
            return null;
        }

        if (description.Length > 2000)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A description may not exceed 2000 characters.",
                new Dictionary<string, string> { ["description"] = "At most 2000 characters." });
        }

        return description;
    }

    internal static string? TaxCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Code(value, "defaultTaxCode");
    }

    internal static string CountryCode(string? value, string field = "countryCode")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length != 2 || !code.All(char.IsAsciiLetter))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A country code is two ISO 3166-1 letters.",
                new Dictionary<string, string> { [field] = "Two letters, for example DE." });
        }

        return code;
    }

    internal static string ItemType(string? value)
    {
        var itemType = value?.Trim().ToLowerInvariant() ?? "";

        if (!ItemTypes.All.Contains(itemType))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_ITEM_TYPE_UNKNOWN,
                "The item type is not part of the release enumeration.",
                new Dictionary<string, string> { ["itemType"] = "raw_material, packaging, component, semi_finished, finished_good, consumable, service, non_stock." });
        }

        return itemType;
    }

    internal static string TrackingPolicy(string? value)
    {
        var policy = value?.Trim().ToLowerInvariant() ?? "";

        if (policy is not (TrackingPolicies.None or TrackingPolicies.Lot or TrackingPolicies.Serial))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_TRACKING_POLICY_INVALID,
                "The tracking policy is none, lot, or serial.",
                new Dictionary<string, string> { ["trackingPolicy"] = "none, lot, or serial." });
        }

        return policy;
    }

    internal static decimal Factor(string? value)
    {
        var text = value?.Trim() ?? "";
        var decimalPoint = text.IndexOf('.');

        if (text.Length == 0
            || (decimalPoint >= 0 && text.Length - decimalPoint - 1 > 8)
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var factor)
            || factor <= 0
            || factor >= 10_000_000_000m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_FACTOR_INVALID,
                "A conversion factor is greater than zero with at most eight decimals.",
                new Dictionary<string, string> { ["factor"] = "Greater than zero, at most eight decimals." });
        }

        return factor;
    }

    internal static decimal Invert(decimal factor)
    {
        var inverted = Math.Round(1m / factor, 8, MidpointRounding.AwayFromZero);

        if (inverted <= 0)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_FACTOR_INVALID,
                "The conversion factor is too large to invert.",
                new Dictionary<string, string> { ["factor"] = "Too large to invert." });
        }

        return inverted;
    }

    internal static string FactorText(decimal factor) =>
        factor.ToString("0.00000000", CultureInfo.InvariantCulture);

    internal static int RequiredVersion(HttpRequest request, int currentVersion)
    {
        var value = IfMatch(request);

        if (value is null)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PRECONDITION_REQUIRED, "If-Match is required and must carry the current version.");
        }

        return ParseVersion(value, currentVersion);
    }

    internal static int VersionOrCurrent(HttpRequest request, int currentVersion)
    {
        var value = IfMatch(request);
        return value is null ? currentVersion : ParseVersion(value, currentVersion);
    }

    private static string? IfMatch(HttpRequest request)
    {
        var value = request.Headers.IfMatch.ToString().Trim();

        if (value.Length == 0)
        {
            return null;
        }

        if (value.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..].Trim();
        }

        return value.Trim('"');
    }

    private static int ParseVersion(string value, int currentVersion)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version != currentVersion)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_CONCURRENCY_CONFLICT,
                $"The record is at version {currentVersion}.",
                new Dictionary<string, string> { ["version"] = currentVersion.ToString(CultureInfo.InvariantCulture) });
        }

        return currentVersion;
    }

    internal static ItemResponse View(Item item) => new(
        item.Id,
        item.Version,
        item.Code,
        item.Name,
        item.Description,
        item.ItemType,
        item.BaseUomCode,
        item.CategoryId,
        TrackingPolicyFor(item),
        item.ExpiryRequired,
        item.IsActive,
        item.CreatedAt,
        item.UpdatedAt);

    internal static string TrackingPolicyFor(Item item) =>
        item.LotTracked ? TrackingPolicies.Lot
        : item.SerialTracked ? TrackingPolicies.Serial
        : TrackingPolicies.None;

    internal static ItemSnapshotPayload Snapshot(Item item) => new(
        item.Id,
        item.Code,
        item.Name,
        item.Description,
        item.ItemType,
        item.BaseUomCode,
        new TrackingPayload(item.LotTracked, item.SerialTracked, item.ExpiryRequired),
        item.IsActive);

    internal static ItemEventPayload ItemEvent(Guid eventId, Guid tenantId, Item item, Item? before = null) => new(
        eventId,
        tenantId,
        item.Id,
        item.Code,
        item.Name,
        item.Description,
        item.ItemType,
        item.BaseUomCode,
        new TrackingPayload(item.LotTracked, item.SerialTracked, item.ExpiryRequired),
        item.IsActive,
        before is null ? null : Snapshot(before));

    internal static ItemCompanySettingsResponse SettingsView(ItemCompanySetting settings) => new(
        settings.ItemId,
        settings.LegalEntityId,
        settings.Purchasable,
        settings.Sellable,
        settings.StockManaged,
        settings.DefaultTaxCode,
        settings.Version);

    internal static ItemCategoryResponse CategoryView(ItemCategory category) => new(
        category.Id,
        category.Version,
        category.Code,
        category.Name,
        category.ParentId,
        category.IsActive);

    internal static UomResponse UomView(Uom uom) => new(
        uom.Id,
        uom.Version,
        uom.Code,
        uom.Name,
        uom.IsActive);

    internal static UomConversionResponse ConversionView(ItemUomConversion conversion, string baseUomCode) => new(
        conversion.Id,
        conversion.ItemId,
        baseUomCode,
        conversion.UomCode,
        FactorText(conversion.Factor),
        conversion.Version);

    internal static BusinessPartnerResponse PartnerView(
        BusinessPartner partner,
        bool hasCustomerProfile,
        bool hasSupplierProfile) => new(
        partner.Id,
        partner.Version,
        partner.Code,
        partner.Name,
        partner.CountryCode,
        partner.IsActive,
        partner.IsCustomer,
        partner.IsSupplier,
        hasCustomerProfile,
        hasSupplierProfile,
        partner.CreatedAt,
        partner.UpdatedAt);

    internal static PartnerAddressResponse AddressView(PartnerAddress address) => new(
        address.Id,
        address.Version,
        address.Role,
        address.LegalEntityId,
        address.Line1,
        address.Line2,
        address.City,
        address.PostalCode,
        address.CountryCode,
        address.IsDefault,
        address.IsDefault && address.Role == AddressRoles.Billing,
        address.IsDefault && address.Role == AddressRoles.Shipping);

    internal static PartnerContactResponse ContactView(PartnerContact contact) => new(
        contact.Id,
        contact.Name,
        contact.Email,
        contact.Phone,
        contact.Role);

    internal static TaxRegistrationResponse TaxRegistrationView(TaxRegistration registration) => new(
        registration.Id,
        registration.Version,
        registration.CountryCode,
        registration.TaxType,
        registration.RegistrationNumber,
        registration.IsActive);

    internal static PaymentTermResponse PaymentTermView(PaymentTerm term) => new(
        term.Id,
        term.Version,
        term.Code,
        term.Name,
        term.NetDays,
        term.DiscountDays,
        term.DiscountPercent,
        term.DueDateRule,
        term.IsActive);

    internal static BusinessPartnerSnapshotPayload PartnerSnapshot(BusinessPartner partner) => new(
        partner.Id,
        partner.Code,
        partner.Name,
        partner.CountryCode,
        partner.IsCustomer,
        partner.IsSupplier,
        partner.IsActive);

    internal static BusinessPartnerEventPayload PartnerEvent(
        Guid eventId,
        Guid tenantId,
        BusinessPartner partner,
        BusinessPartner? before = null) => new(
        eventId,
        tenantId,
        partner.Id,
        partner.Code,
        partner.Name,
        partner.CountryCode,
        partner.IsCustomer,
        partner.IsSupplier,
        partner.IsActive,
        before is null ? null : PartnerSnapshot(before));

    internal static void Enqueue(
        MasterDataDbContext database,
        Guid eventId,
        Guid tenantId,
        string type,
        object payload,
        DateTimeOffset occurredAt)
    {
        database.OutboxMessages.Add(new OutboxMessage
        {
            Id = eventId,
            TenantId = tenantId,
            Type = type,
            Payload = JsonSerializer.Serialize(payload, EventSerializerOptions),
            OccurredAt = occurredAt,
        });
    }

    internal static void EnqueuePartnerUpdated(
        MasterDataDbContext database,
        Guid eventId,
        Guid tenantId,
        BusinessPartner partner,
        DateTimeOffset occurredAt,
        BusinessPartner? before = null) =>
        Enqueue(
            database,
            eventId,
            tenantId,
            "BusinessPartnerUpdated",
            PartnerEvent(eventId, tenantId, partner, before),
            occurredAt);

    internal static async Task<Item> RequireItem(
        MasterDataDbContext database,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        return await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");
    }

    internal static async Task<BusinessPartner> RequirePartner(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        return await database.BusinessPartners
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == partnerId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner does not exist.");
    }

    internal static async Task RequireUom(
        MasterDataDbContext database,
        Guid tenantId,
        string code,
        CancellationToken cancellationToken)
    {
        var exists = await database.Uoms
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_UOM_UNKNOWN,
                "The unit of measure does not exist in the tenant catalog.",
                new Dictionary<string, string> { ["uomCode"] = code });
        }
    }

    internal static async Task RequireCategory(
        MasterDataDbContext database,
        Guid tenantId,
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        var exists = await database.ItemCategories
            .AsNoTracking()
            .AnyAsync(x => x.Id == categoryId && x.TenantId == tenantId && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CATEGORY_NOT_FOUND,
                "The item category does not exist in the tenant catalog.",
                new Dictionary<string, string> { ["categoryId"] = categoryId.ToString() });
        }
    }

    internal static async Task RequireLegalEntity(
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        try
        {
            await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);
        }
        catch (Rejection)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The legal entity does not belong to this tenant.",
                new Dictionary<string, string> { ["legalEntityId"] = legalEntityId.ToString() });
        }
    }

    internal static async Task<bool> HasStockAsync(
        MasterDataDbContext database,
        IStockAvailabilityReader stockAvailability,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        foreach (var legalEntityId in await StockEntityIds(database, tenantId, itemId, cancellationToken))
        {
            var rows = await stockAvailability.GetMany(legalEntityId, new[] { itemId }, cancellationToken);

            if (rows.Count > 0)
            {
                return true;
            }
        }

        return false;
    }

    internal static async Task<bool> HasStockOnHandAsync(
        MasterDataDbContext database,
        IStockAvailabilityReader stockAvailability,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        foreach (var legalEntityId in await StockEntityIds(database, tenantId, itemId, cancellationToken))
        {
            var rows = await stockAvailability.GetMany(legalEntityId, new[] { itemId }, cancellationToken);

            if (rows.Any(row => row.OnHand != 0 || row.InTransit != 0))
            {
                return true;
            }
        }

        return false;
    }

    private static Task<List<Guid>> StockEntityIds(
        MasterDataDbContext database,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken) =>
        database.ItemCompanySettings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ItemId == itemId)
            .Select(x => x.LegalEntityId)
            .Distinct()
            .ToListAsync(cancellationToken);

}
