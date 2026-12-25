using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal sealed record PriceBreakValue(decimal MinimumQuantity, decimal UnitPrice);

internal static partial class MasterDataSupport
{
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
                    field,
                    "A valid identifier or null.");
            }

            return (true, id);
        }

        throw new Rejection(
            RejectionCodes.MASTERDATA_VALUE_INVALID,
            $"{field} must be a valid identifier or null.",
            field,
            "A valid identifier or null.");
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
            field,
            "yyyy-MM-dd or null.");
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
            field,
            "Text or null.");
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
            field,
            "Whole number or null.");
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
                field,
                "Between 1 and 36500 days.");
        }

        return days;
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
                field,
                "1 to 32 characters: A-Z, 0-9, dot, underscore, hyphen.");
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
                field,
                $"Required, at most {maximumLength} characters.");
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
                "description",
                "At most 2000 characters.");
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
                field,
                "Unknown tax code for this legal entity.");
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
                field,
                $"At most {maximumLength} characters.");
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
                field,
                "Required, zero or greater.");
        }

        if (price < 0m || price >= 100_000_000_000_000m)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_VALUE_INVALID,
                "A price is zero or greater with at most four decimals.",
                field,
                "Zero or greater, at most four decimals.");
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
                field,
                "Greater than zero, at most four decimals.");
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
                field,
                "Required.");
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
                field,
                "At most 100 price breaks.");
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
                    $"{prefix}.minimumQuantity",
                    "Greater than zero, at most six decimals.");
            }

            if (item.UnitPrice < 0m || item.UnitPrice >= 100_000_000_000_000m)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "A price-break unit price is zero or greater with at most four decimals.",
                    $"{prefix}.unitPrice",
                    "Zero or greater, at most four decimals.");
            }

            var minimumQuantity = Amounts.RoundQuantity(item.MinimumQuantity);
            var unitPrice = Amounts.RoundMoney(item.UnitPrice);

            if (minimumQuantity <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "A price-break minimum quantity is greater than zero with at most six decimals.",
                    $"{prefix}.minimumQuantity",
                    "Greater than zero, at most six decimals.");
            }

            if (normalized.Count > 0 && minimumQuantity <= normalized[^1].MinimumQuantity)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_PRICE_BREAK_INVALID,
                    "Price-break minimum quantities must strictly increase without duplicates.",
                    $"{prefix}.minimumQuantity",
                    "Must be greater than the previous break.");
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
                field,
                "Requires a conversion to the item base unit.");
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
                field,
                "An array of price breaks.");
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
                    field,
                    "Each break requires minimumQuantity and unitPrice.");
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
                "effectiveTo",
                "Must be on or after effectiveFrom.");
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
                field,
                "available or quality_hold.");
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
                field,
                "Two letters, for example DE.");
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
                "itemType",
                "raw_material, packaging, component, semi_finished, finished_good, consumable, service, non_stock.");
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
                "trackingPolicy",
                "none, lot, or serial.");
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
                "factor",
                "Greater than zero, at most eight decimals.");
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
                "factor",
                "Too large to invert.");
        }

        return inverted;
    }

    internal static string FactorText(decimal factor) =>
        factor.ToString("0.00000000", CultureInfo.InvariantCulture);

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
                field,
                "Unknown or inactive price list for this legal entity.");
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
                    "defaultWarehouseId",
                    "Unknown or inactive warehouse for this legal entity.");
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
                "defaultStorageLocationId",
                "Unknown or inactive storage location.");
        }

        if (warehouse is not null && location.WarehouseId != warehouse.WarehouseId)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The storage location does not belong to the warehouse.",
                "defaultStorageLocationId",
                "Must belong to the selected warehouse.");
        }

        if (warehouse is null)
        {
            var owningWarehouse = await warehouses.Find(location.WarehouseId, cancellationToken);

            if (owningWarehouse is null || owningWarehouse.LegalEntityId != legalEntityId || !owningWarehouse.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                    "The storage location does not belong to this legal entity.",
                    "defaultStorageLocationId",
                    "Must belong to a warehouse of this legal entity.");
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
                field,
                "Requires a conversion to the item base unit.");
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
                "uomCode",
                "Requires a conversion to the item base unit.");
        }

        return (item.BaseUomCode, Amounts.RoundMoney(unitPrice * factor.Value));
    }
}
