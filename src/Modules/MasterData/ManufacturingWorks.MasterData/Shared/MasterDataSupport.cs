using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal sealed record PriceBreakValue(decimal MinimumQuantity, decimal UnitPrice);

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

    internal static (bool Present, Guid? Value) OptionalGuid(JsonElement value, string field)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();

            if (string.IsNullOrWhiteSpace(text))
            {
                return (true, null);
            }

            if (!Guid.TryParse(text, out var id))
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_VALUE_INVALID,
                    $"{field} must be a valid identifier or null.",
                    new Dictionary<string, string> { [field] = "A valid identifier or null." });
            }

            return (true, id);
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_VALUE_INVALID,
            $"{field} must be a valid identifier or null.",
            new Dictionary<string, string> { [field] = "A valid identifier or null." });
    }

    internal static (bool Present, DateOnly? Value) OptionalDate(JsonElement value, string field)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();

            if (string.IsNullOrWhiteSpace(text))
            {
                return (true, null);
            }

            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return (true, date);
            }
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_VALUE_INVALID,
            $"{field} must be a yyyy-MM-dd date or null.",
            new Dictionary<string, string> { [field] = "yyyy-MM-dd or null." });
    }

    internal static (bool Present, string? Value) OptionalString(JsonElement value, string field)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            return (true, value.GetString());
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_VALUE_INVALID,
            $"{field} must be text or null.",
            new Dictionary<string, string> { [field] = "Text or null." });
    }

    internal static (bool Present, int? Value) OptionalInt(JsonElement value, string field)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, null);
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return (true, number);
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_VALUE_INVALID,
            $"{field} must be a whole number or null.",
            new Dictionary<string, string> { [field] = "Whole number or null." });
    }

    internal static int? ShelfLifeDays(int? value, string field = "shelfLifeDays")
    {
        if (value is not { } days)
        {
            return null;
        }

        if (days is < 1 or > 36500)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "Shelf life is between 1 and 36500 days.",
                new Dictionary<string, string> { [field] = "Between 1 and 36500 days." });
        }

        return days;
    }

    internal static decimal? OptionalPositivePrice(decimal? value, string field)
    {
        if (value is not { } price)
        {
            return null;
        }

        if (price <= 0m || price >= 100_000_000_000_000m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A price is greater than zero with at most four decimals.",
                new Dictionary<string, string> { [field] = "Greater than zero, at most four decimals." });
        }

        return Amounts.RoundMoney(price);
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

    internal static string? TaxCode(string? value, string field = "defaultTaxCode")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return Code(value, field);
    }

    internal static async Task<string?> ResolveTaxCodeAsync(
        ITaxCodeDirectory taxCodes,
        Guid tenantId,
        Guid legalEntityId,
        string? value,
        string field,
        CancellationToken cancellationToken)
    {
        var code = TaxCode(value, field);

        if (code is null)
        {
            return null;
        }

        var taxCode = await taxCodes.Find(tenantId, legalEntityId, code, cancellationToken);

        if (taxCode is null || !taxCode.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The tax code does not belong to this legal entity.",
                new Dictionary<string, string> { [field] = "Unknown tax code for this legal entity." });
        }

        return code;
    }

    internal static string? OptionalText(string? value, int maximumLength, string field)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();

        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length > maximumLength)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"The value may not exceed {maximumLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maximumLength} characters." });
        }

        return text;
    }

    internal static decimal Price(decimal? value, string field)
    {
        if (value is not { } price)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A price is required.",
                new Dictionary<string, string> { [field] = "Required, zero or greater." });
        }

        if (price < 0m || price >= 100_000_000_000_000m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A price is zero or greater with at most four decimals.",
                new Dictionary<string, string> { [field] = "Zero or greater, at most four decimals." });
        }

        return Amounts.RoundMoney(price);
    }

    internal static decimal? OptionalPrice(decimal? value, string field) =>
        value is null ? null : Price(value, field);

    internal static decimal PositivePrice(decimal? value, string field)
    {
        var price = Price(value, field);

        if (price <= 0m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A price is greater than zero with at most four decimals.",
                new Dictionary<string, string> { [field] = "Greater than zero, at most four decimals." });
        }

        return price;
    }

    internal static DateOnly Date(DateOnly? value, string field)
    {
        if (value is not { } date || date == default)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        return date;
    }

    internal static IReadOnlyList<PriceBreakValue> NormalizePriceBreaks(
        IEnumerable<PriceBreakValue>? breaks,
        string field)
    {
        var source = breaks?.ToList() ?? [];
        var normalized = new List<PriceBreakValue>(source.Count);

        if (source.Count > 100)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                "A price-list entry accepts at most 100 price breaks.",
                new Dictionary<string, string> { [field] = "At most 100 price breaks." });
        }

        for (var index = 0; index < source.Count; index++)
        {
            var item = source[index];
            var prefix = $"{field}[{index}]";

            if (item.MinimumQuantity <= 0m || item.MinimumQuantity >= 100_000_000_000_000m)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "A price-break minimum quantity is greater than zero with at most six decimals.",
                    new Dictionary<string, string> { [$"{prefix}.minimumQuantity"] = "Greater than zero, at most six decimals." });
            }

            if (item.UnitPrice < 0m || item.UnitPrice >= 100_000_000_000_000m)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "A price-break unit price is zero or greater with at most four decimals.",
                    new Dictionary<string, string> { [$"{prefix}.unitPrice"] = "Zero or greater, at most four decimals." });
            }

            var minimumQuantity = Amounts.RoundQuantity(item.MinimumQuantity);
            var unitPrice = Amounts.RoundMoney(item.UnitPrice);

            if (minimumQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "A price-break minimum quantity is greater than zero with at most six decimals.",
                    new Dictionary<string, string> { [$"{prefix}.minimumQuantity"] = "Greater than zero, at most six decimals." });
            }

            if (normalized.Count > 0 && minimumQuantity <= normalized[^1].MinimumQuantity)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "Price-break minimum quantities must strictly increase without duplicates.",
                    new Dictionary<string, string> { [$"{prefix}.minimumQuantity"] = "Must be greater than the previous break." });
            }

            normalized.Add(new PriceBreakValue(minimumQuantity, unitPrice));
        }

        return normalized;
    }

    internal static async Task<IReadOnlyList<PriceBreakValue>> NormalizePriceBreaksForUnitAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Item item,
        string? requestedUom,
        IReadOnlyList<PriceBreakValue>? breaks,
        string field,
        CancellationToken cancellationToken)
    {
        var source = breaks ?? [];

        if (source.Count == 0)
        {
            return NormalizePriceBreaks(source, field);
        }

        var requested = string.IsNullOrWhiteSpace(requestedUom)
            ? item.BaseUomCode
            : Code(requestedUom, field);

        if (requested == item.BaseUomCode)
        {
            return NormalizePriceBreaks(source, field);
        }

        await RequireUom(database, tenantId, requested, cancellationToken);
        var factor = await database.ItemUomConversions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ItemId == item.Id && x.UomCode == requested)
            .Select(x => (decimal?)x.Factor)
            .SingleOrDefaultAsync(cancellationToken);

        if (factor is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_MISSING,
                $"The unit {requested} has no conversion to the base unit {item.BaseUomCode}.",
                new Dictionary<string, string> { [field] = "Requires a conversion to the item base unit." });
        }

        var converted = source
            .Select(value => new PriceBreakValue(
                Amounts.RoundQuantity(value.MinimumQuantity / factor.Value),
                Amounts.RoundMoney(value.UnitPrice * factor.Value)))
            .ToList();
        return NormalizePriceBreaks(converted, field);
    }

    internal static (bool Present, IReadOnlyList<PriceBreakValue>? Value) OptionalPriceBreaks(
        JsonElement value,
        string field)
    {
        if (value.ValueKind == JsonValueKind.Undefined)
        {
            return (false, null);
        }

        if (value.ValueKind == JsonValueKind.Null)
        {
            return (true, []);
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                "Price breaks must be an array of minimum quantity and unit price.",
                new Dictionary<string, string> { [field] = "An array of price breaks." });
        }

        var raw = new List<PriceBreakValue>();

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !TryNumber(item, "minimumQuantity", out var minimumQuantity)
                || !TryNumber(item, "unitPrice", out var unitPrice))
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "Every price break requires numeric minimumQuantity and unitPrice.",
                    new Dictionary<string, string> { [field] = "Each break requires minimumQuantity and unitPrice." });
            }

            raw.Add(new PriceBreakValue(minimumQuantity, unitPrice));
        }

        return (true, NormalizePriceBreaks(raw, field));
    }

    private static bool TryNumber(JsonElement element, string property, out decimal value)
    {
        value = 0m;

        if (!element.TryGetProperty(property, out var node))
        {
            foreach (var candidate in element.EnumerateObject())
            {
                if (string.Equals(candidate.Name, property, StringComparison.OrdinalIgnoreCase))
                {
                    node = candidate.Value;
                    break;
                }
            }
        }

        if (node.ValueKind != JsonValueKind.Number || !node.TryGetDecimal(out value))
        {
            value = 0m;
            return false;
        }

        return true;
    }

    internal static void ValidateDateRange(DateOnly effectiveFrom, DateOnly? effectiveTo)
    {
        if (effectiveTo is { } end && end < effectiveFrom)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The effective-to date cannot precede the effective-from date.",
                new Dictionary<string, string> { ["effectiveTo"] = "Must be on or after effectiveFrom." });
        }
    }

    internal static string ReceiptStockStatus(string? value, string field = "receiptStockStatus")
    {
        var status = value?.Trim().ToLowerInvariant() ?? "";

        if (!ReceiptStockStatuses.All.Contains(status))
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "The receipt stock status is available or quality_hold.",
                new Dictionary<string, string> { [field] = "available or quality_hold." });
        }

        return status;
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
        item.ShelfLifeDays,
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
        item.ShelfLifeDays,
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
        item.ShelfLifeDays,
        item.IsActive,
        before is null ? null : Snapshot(before));

    internal static ItemCompanySettingsResponse SettingsView(ItemCompanySetting settings) => new(
        settings.ItemId,
        settings.LegalEntityId,
        settings.Purchasable,
        settings.Sellable,
        settings.StockManaged,
        settings.DefaultTaxCode,
        settings.PurchasingUomCode,
        settings.PurchasingTaxCode,
        settings.BuyerGroup,
        settings.SalesUomCode,
        settings.PriceListId,
        settings.SalesTaxCode,
        settings.DefaultWarehouseId,
        settings.DefaultStorageLocationId,
        settings.ReceiptStockStatus,
        settings.BaseSalesPrice,
        settings.BasePurchasePrice,
        settings.SafetyStockQuantity,
        settings.MinimumOrderQuantity,
        settings.LotMultipleQuantity,
        settings.Version);

    internal static ItemCategoryResponse CategoryView(ItemCategory category) => new(
        category.Id,
        category.Version,
        category.Code,
        category.Name,
        category.ParentId,
        category.DefaultTrackingPolicy,
        category.DefaultReceiptStockStatus,
        category.IsActive);

    internal static PriceListResponse PriceListView(PriceList priceList) => new(
        priceList.Id,
        priceList.Version,
        priceList.LegalEntityId,
        priceList.Code,
        priceList.Name,
        priceList.CurrencyCode,
        priceList.IsActive);

    internal static PriceListEntryResponse PriceListEntryView(
        PriceListEntry entry,
        IEnumerable<PriceBreak>? breaks = null) => new(
        entry.Id,
        entry.Version,
        entry.PriceListId,
        entry.ItemId,
        entry.UomCode,
        entry.UnitPrice,
        entry.EffectiveFrom,
        entry.EffectiveTo,
        entry.IsActive,
        (breaks ?? [])
            .OrderBy(x => x.MinimumQuantity)
            .Select(x => new PriceBreakResponse(x.Id, x.MinimumQuantity, x.UnitPrice, x.Version))
            .ToList());

    internal static SupplierItemPriceResponse SupplierItemPriceView(SupplierItemPrice price) => new(
        price.Id,
        price.Version,
        price.LegalEntityId,
        price.SupplierId,
        price.ItemId,
        price.UomCode,
        price.UnitPrice,
        price.CurrencyCode,
        price.EffectiveFrom,
        price.EffectiveTo,
        price.IsActive);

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
        bool hasSupplierProfile,
        IReadOnlyList<BusinessPartnerBankAccountResponse>? bankAccounts = null) => new(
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
        partner.UpdatedAt,
        partner.LegalEntityId,
        bankAccounts);

    internal static BusinessPartnerBankAccountResponse BankAccountView(BusinessPartnerBankAccount account) => new(
        account.Id,
        account.Version,
        account.PartnerId,
        account.BankName,
        account.AccountNumber,
        account.AccountHolderName,
        account.Branch,
        account.SwiftCode,
        account.CurrencyCode,
        account.IsPrimary,
        account.IsActive,
        account.CreatedAt,
        account.UpdatedAt);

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
        address.IsDefault && address.Role == AddressRoles.Shipping,
        address.IsActive);

    internal static PartnerContactResponse ContactView(PartnerContact contact) => new(
        contact.Id,
        contact.Version,
        contact.Name,
        contact.Email,
        contact.Phone,
        contact.Role,
        contact.IsActive);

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
        DateTimeOffset occurredAt,
        string correlationId)
    {
        database.OutboxMessages.Add(new OutboxMessage
        {
            Id = eventId,
            TenantId = tenantId,
            Type = type,
            Payload = JsonSerializer.Serialize(payload, EventSerializerOptions),
            OccurredAt = occurredAt,
            CorrelationId = correlationId,
        });
    }

    internal static void EnqueuePartnerUpdated(
        MasterDataDbContext database,
        Guid eventId,
        Guid tenantId,
        BusinessPartner partner,
        DateTimeOffset occurredAt,
        BusinessPartner? before,
        string correlationId) =>
        Enqueue(
            database,
            eventId,
            tenantId,
            "BusinessPartnerUpdated",
            PartnerEvent(eventId, tenantId, partner, before),
            occurredAt,
            correlationId);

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

    internal static async Task<ItemCategory> RequireCategory(
        MasterDataDbContext database,
        Guid tenantId,
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        return await database.ItemCategories
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == categoryId && x.TenantId == tenantId && x.IsActive, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MASTERDATA_CATEGORY_NOT_FOUND,
                "The item category does not exist in the tenant catalog.",
                new Dictionary<string, string> { ["categoryId"] = categoryId.ToString() });
    }

    internal static async Task<LegalEntitySnapshot> RequireLegalEntity(
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);
        }
        catch (Rejection)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The legal entity does not belong to this tenant.",
                new Dictionary<string, string> { ["legalEntityId"] = legalEntityId.ToString() });
        }
    }

    internal static async Task<LegalEntitySnapshot> AuthorizeLegalEntity(
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        Guid legalEntityId,
        string permission,
        CancellationToken cancellationToken)
    {
        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A legal entity is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var entity = await RequireLegalEntity(legalEntities, tenantId, legalEntityId, cancellationToken);
        await scopeAuthorizer.Demand(permission, legalEntityId, cancellationToken);
        return entity;
    }

    internal static async Task<PriceList?> ResolvePriceListAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid? priceListId,
        string field,
        CancellationToken cancellationToken)
    {
        if (priceListId is not { } id)
        {
            return null;
        }

        var priceList = await database.PriceLists
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.TenantId == tenantId && x.Id == id, cancellationToken);

        if (priceList is null || priceList.LegalEntityId != legalEntityId || !priceList.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The price list does not belong to this legal entity.",
                new Dictionary<string, string> { [field] = "Unknown or inactive price list for this legal entity." });
        }

        return priceList;
    }

    internal static async Task ValidateWarehouseAndLocationAsync(
        IWarehouseDirectory warehouses,
        Guid legalEntityId,
        Guid? warehouseId,
        Guid? storageLocationId,
        CancellationToken cancellationToken)
    {
        WarehouseSnapshot? warehouse = null;

        if (warehouseId is { } requestedWarehouseId)
        {
            warehouse = await warehouses.Find(requestedWarehouseId, cancellationToken);

            if (warehouse is null || warehouse.LegalEntityId != legalEntityId || !warehouse.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                    "The warehouse does not belong to this legal entity.",
                    new Dictionary<string, string> { ["defaultWarehouseId"] = "Unknown or inactive warehouse for this legal entity." });
            }
        }

        if (storageLocationId is not { } requestedLocationId)
        {
            return;
        }

        var location = await warehouses.FindLocation(requestedLocationId, cancellationToken);

        if (location is null || !location.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The storage location does not exist for this legal entity.",
                new Dictionary<string, string> { ["defaultStorageLocationId"] = "Unknown or inactive storage location." });
        }

        if (warehouse is not null && location.WarehouseId != warehouse.WarehouseId)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The storage location does not belong to the warehouse.",
                new Dictionary<string, string> { ["defaultStorageLocationId"] = "Must belong to the selected warehouse." });
        }

        if (warehouse is null)
        {
            var owningWarehouse = await warehouses.Find(location.WarehouseId, cancellationToken);

            if (owningWarehouse is null || owningWarehouse.LegalEntityId != legalEntityId || !owningWarehouse.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                    "The storage location does not belong to this legal entity.",
                    new Dictionary<string, string> { ["defaultStorageLocationId"] = "Must belong to a warehouse of this legal entity." });
            }
        }
    }

    internal static async Task<string?> SettingsUomAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Item item,
        string? value,
        string field,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var uomCode = Code(value, field);
        await RequireUom(database, tenantId, uomCode, cancellationToken);

        if (uomCode == item.BaseUomCode)
        {
            return uomCode;
        }

        var hasConversion = await database.ItemUomConversions
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId && x.ItemId == item.Id && x.UomCode == uomCode,
                cancellationToken);

        if (!hasConversion)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_MISSING,
                $"The unit {uomCode} has no conversion to the base unit {item.BaseUomCode}.",
                new Dictionary<string, string> { [field] = "Requires a conversion to the item base unit." });
        }

        return uomCode;
    }

    internal static async Task<(string UomCode, decimal UnitPrice)> NormalizePriceAsync(
        MasterDataDbContext database,
        Guid tenantId,
        Item item,
        string? requestedUom,
        decimal unitPrice,
        CancellationToken cancellationToken)
    {
        var requested = string.IsNullOrWhiteSpace(requestedUom)
            ? item.BaseUomCode
            : Code(requestedUom, "uomCode");

        if (requested == item.BaseUomCode)
        {
            return (item.BaseUomCode, Amounts.RoundMoney(unitPrice));
        }

        await RequireUom(database, tenantId, requested, cancellationToken);

        var factor = await database.ItemUomConversions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ItemId == item.Id && x.UomCode == requested)
            .Select(x => (decimal?)x.Factor)
            .SingleOrDefaultAsync(cancellationToken);

        if (factor is null)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_CONVERSION_MISSING,
                $"The unit {requested} has no conversion to the base unit {item.BaseUomCode}.",
                new Dictionary<string, string> { ["uomCode"] = "Requires a conversion to the item base unit." });
        }

        return (item.BaseUomCode, Amounts.RoundMoney(unitPrice * factor.Value));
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
