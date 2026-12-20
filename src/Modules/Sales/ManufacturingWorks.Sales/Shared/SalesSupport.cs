using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ManufacturingWorks.Sales;

internal static class SalesPermissions
{
    internal const string Read = "sales.read";
    internal const string OrderManage = "sales.order.manage";
    internal const string DiscountOverride = "sales.discount.override";
    internal const string CreditOverride = "sales.credit.override";
    internal const string DeliveryManage = "sales.delivery.manage";
    internal const string ReturnManage = "sales.return.manage";
}

internal static class QuotationStatuses
{
    internal const string Draft = "draft";
    internal const string Confirmed = "confirmed";
    internal const string Accepted = "accepted";
}

internal static class SalesOrderStatuses
{
    internal const string Draft = "draft";
    internal const string Confirmed = "confirmed";
    internal const string PartiallyReserved = "partially_reserved";
    internal const string Reserved = "reserved";
    internal const string PartiallyDelivered = "partially_delivered";
    internal const string Delivered = "delivered";
    internal const string PartiallyInvoiced = "partially_invoiced";
    internal const string Invoiced = "invoiced";
    internal const string Completed = "completed";
    internal const string Rejected = "rejected";
    internal const string Cancelled = "cancelled";
}

internal static class DeliveryRequestStatuses
{
    internal const string Open = "open";
    internal const string Confirmed = "confirmed";
}

internal static class SalesReturnStatuses
{
    internal const string Draft = "draft";
    internal const string Authorized = "authorized";
}

internal static class CustomerInvoiceRequestStatuses
{
    internal const string Requested = "requested";
    internal const string Posted = "posted";
    internal const string Failed = "failed";
}

internal static class SalesSources
{
    internal const string Manual = "manual";
}

internal static class SalesRejections
{
    internal const string OrderHasDeliveries = "SALES_ORDER_HAS_DELIVERIES";
}

internal static class SalesRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The sales module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static string CorrelationId(HttpContext? context) =>
        context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class SalesRequest
{
    internal static Guid DeterministicId(Guid tenantId, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}:{key}")).AsSpan(0, 16));

    internal static async Task<T?> OptionalBodyAsync<T>(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength is 0)
        {
            return default;
        }

        using var reader = new StreamReader(request.Body, Encoding.UTF8, leaveOpen: true);
        var text = await reader.ReadToEndAsync(cancellationToken);

        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(text, JsonOptions);
        }
        catch (JsonException)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The request body is not valid JSON.",
                new Dictionary<string, string> { ["body"] = "Invalid JSON." });
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

internal static class SalesFormat
{

    internal static (decimal Value, string Uom) ParseQuantity(
        QuantityPayload? payload,
        string? lineUom,
        string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Value)
            || !decimal.TryParse(payload.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A quantity value is required.",
                new Dictionary<string, string> { [$"{field}.value"] = "A decimal quantity is required." });
        }

        if (value <= 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUANTITY_INVALID,
                "A quantity must be greater than zero.",
                new Dictionary<string, string> { [$"{field}.value"] = "Greater than zero." });
        }

        var uom = payload.Uom?.Trim();

        if (string.IsNullOrWhiteSpace(uom))
        {
            uom = lineUom?.Trim();
        }
        else if (!string.IsNullOrWhiteSpace(lineUom)
            && !string.Equals(uom, lineUom.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The quantity unit and the line unit disagree.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Must match the line unit." });
        }

        if (string.IsNullOrWhiteSpace(uom) || uom.Length > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (Amounts.RoundQuantity(value), uom);
    }

    internal static (decimal Amount, string Currency) ParsePrice(
        MoneyPayload? payload,
        string baseCurrency,
        string field)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.Amount))
        {
            throw new Rejection(
                RejectionCodes.SALES_PRICE_NOT_FOUND,
                "Every line requires an explicit unit price.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Required." });
        }

        if (!decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The unit price is not a decimal amount.",
                new Dictionary<string, string> { [$"{field}.amount"] = "A decimal amount." });
        }

        if (amount < 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_PRICE_INVALID,
                "A unit price may not be negative.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Not negative." });
        }

        var currency = EnsureBaseCurrency(payload.Currency, baseCurrency, $"{field}.currency");
        return (Amounts.RoundMoney(amount), currency);
    }

    internal static string EnsureBaseCurrency(string? currency, string baseCurrency, string field)
    {
        var normalized = currency?.Trim().ToUpperInvariant() ?? "";

        if (normalized.Length == 0)
        {
            normalized = baseCurrency;
        }

        if (normalized.Length != 3)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A three-letter currency code is required.",
                new Dictionary<string, string> { [field] = "An ISO 4217 code." });
        }

        if (!string.Equals(normalized, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"The legal entity posts in {baseCurrency}.",
                new Dictionary<string, string> { [field] = baseCurrency });
        }

        return normalized;
    }

    internal static decimal ParseDiscount(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0m;
        }

        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var discount)
            || discount is < 0 or > 100)
        {
            throw new Rejection(
                RejectionCodes.SALES_DISCOUNT_INVALID,
                "A discount percentage must be between 0 and 100.",
                new Dictionary<string, string> { [field] = "Between 0 and 100." });
        }

        return Amounts.RoundPercent(discount);
    }

    internal static decimal LineAmount(decimal quantity, decimal unitPrice, decimal discountPercent) =>
        Amounts.RoundMoney(quantity * unitPrice * (1 - discountPercent / 100));

    internal static decimal NetUnitPrice(decimal unitPrice, decimal discountPercent) =>
        unitPrice * (1 - discountPercent / 100);
}

internal static class SalesPricing
{
    internal static async Task<ResolvedPrice> ResolveAsync(
        IPriceResolver resolver,
        Guid tenantId,
        Guid legalEntityId,
        Guid customerId,
        Guid itemId,
        DateOnly pricingDate,
        string pricingUom,
        string baseCurrency,
        string field,
        CancellationToken cancellationToken)
    {
        var resolved = await resolver.ResolveSales(
            new PriceQuery(tenantId, legalEntityId, customerId, itemId, pricingDate, pricingUom),
            cancellationToken);
        var currency = SalesFormat.EnsureBaseCurrency(resolved.CurrencyCode, baseCurrency, field);

        return resolved with
        {
            UnitPrice = Amounts.RoundMoney(resolved.UnitPrice),
            CurrencyCode = currency,
        };
    }
}

internal static class SalesSettings
{
    internal const string MaxDiscountPercentKey = "Sales:MaxDiscountPercent";
    internal const string QuotationValidityDaysKey = "Sales:QuotationValidityDays";

    internal static decimal MaxDiscountPercent(IConfiguration configuration)
    {
        var percent = configuration.GetValue<decimal?>(MaxDiscountPercentKey) ?? 0m;
        return percent < 0 ? 0 : percent > 100 ? 100 : Amounts.RoundPercent(percent);
    }

    internal static int QuotationValidityDays(IConfiguration configuration)
    {
        var days = configuration.GetValue<int?>(QuotationValidityDaysKey) ?? 30;
        return days < 0 ? 0 : days;
    }

}

internal static class SalesPartners
{
    internal static void EnsureIntercompanyPair(
        Guid? counterpartLegalEntityId,
        Guid? intercompanyDocumentId,
        string documentField)
    {
        if (counterpartLegalEntityId is null == intercompanyDocumentId is null)
        {
            return;
        }

        throw new Rejection(
            RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
            "An intercompany link names both the counterpart legal entity and its document.",
            new Dictionary<string, string>
            {
                ["counterpartLegalEntityId"] = "Required together with the counterpart document.",
                [documentField] = "Required together with counterpartLegalEntityId.",
            });
    }

    internal static async Task EnsureIntercompanyAsync(
        IBusinessPartnerDirectory partners,
        Guid customerId,
        Guid counterpartLegalEntityId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        if (counterpartLegalEntityId == legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An intercompany counterpart is another legal entity.",
                new Dictionary<string, string> { ["counterpartLegalEntityId"] = "Must differ from the order legal entity." });
        }

        var partner = await partners.Get(customerId, cancellationToken);

        if (partner.LegalEntityId != counterpartLegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The customer is not linked to the counterpart legal entity.",
                new Dictionary<string, string> { ["counterpartLegalEntityId"] = "The customer partner must represent this legal entity." });
        }
    }

    internal static async Task EnsureCustomerAsync(
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings creditSettings,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        try
        {
            var partner = await partners.Get(customerId, cancellationToken);

            if (!partner.IsCustomer || !partner.IsActive)
            {
                throw Ineligible($"The business partner {partner.Code} is not an active customer.");
            }
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_PARTNER_INACTIVE)
        {
            throw Ineligible("The customer is inactive for the legal entity.");
        }

        var settings = await creditSettings.Get(customerId, legalEntityId, cancellationToken);

        if (settings is null || !settings.IsActive)
        {
            throw Ineligible("The customer is inactive for the legal entity.");
        }

        Rejection Ineligible(string message) =>
            new(
                RejectionCodes.SALES_CUSTOMER_INELIGIBLE,
                message,
                new Dictionary<string, string>
                {
                    ["customerId"] = customerId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString(),
                });
    }
}

internal static class SalesItems
{
    internal static async Task<(ItemSnapshot Item, decimal Quantity, string Uom)> BaseAsync(
        IItemCatalog items,
        IUomConverter? converter,
        Guid itemId,
        decimal quantity,
        string uom,
        CancellationToken cancellationToken)
    {
        var item = await items.Get(itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.SALES_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        var baseQuantity = await QuantityConversion.ToBaseAsync(
            converter,
            item,
            quantity,
            uom,
            RejectionCodes.SALES_QUANTITY_INVALID,
            cancellationToken);

        if (baseQuantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUANTITY_INVALID,
                "The converted quantity must be greater than zero.",
                new Dictionary<string, string> { ["uom"] = uom });
        }

        return (item, baseQuantity, item.BaseUom);
    }

    internal static decimal ConvertedUnitPrice(decimal inputQuantity, decimal baseQuantity, decimal unitPrice) =>
        baseQuantity == inputQuantity
            ? unitPrice
            : Amounts.RoundMoney(unitPrice * inputQuantity / baseQuantity);

    internal static void EnsureTrackingShape(
        ItemSnapshot item,
        decimal baseQuantity,
        Guid? lotId,
        Guid? serialId,
        string field)
    {
        if (!item.Tracking.LotTracked && lotId is not null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_NOT_APPLICABLE,
                $"The item {item.Code} is not lot-tracked.",
                new Dictionary<string, string> { [$"{field}.lotId"] = "The item is not lot-tracked." });
        }

        if (!item.Tracking.SerialTracked && serialId is not null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                $"The item {item.Code} is not serial-tracked.",
                new Dictionary<string, string> { [$"{field}.serialId"] = "The item is not serial-tracked." });
        }

        if (item.Tracking.SerialTracked && baseQuantity != 1m)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                "A serial-tracked line carries a quantity of exactly one.",
                new Dictionary<string, string> { [$"{field}.quantity"] = Amounts.RoundQuantity(baseQuantity).ToString(CultureInfo.InvariantCulture) });
        }
    }

    internal static void EnsureTracking(
        ItemSnapshot item,
        decimal baseQuantity,
        Guid? lotId,
        Guid? serialId,
        string field)
    {
        if (item.Tracking.LotTracked && lotId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_REQUIRED,
                $"The item {item.Code} requires a lot.",
                new Dictionary<string, string> { [$"{field}.lotId"] = "Required for a lot-tracked item." });
        }

        if (item.Tracking.SerialTracked && serialId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                $"The item {item.Code} requires a serial number.",
                new Dictionary<string, string> { [$"{field}.serialId"] = "Required for a serial-tracked item." });
        }

        EnsureTrackingShape(item, baseQuantity, lotId, serialId, field);
    }

    internal static async Task<ItemCompanySettings> RequireSellableSettingsAsync(
        IItemCatalog items,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var settings = await items.GetCompanySettings(itemId, legalEntityId, cancellationToken);

        if (!settings.Sellable)
        {
            throw new Rejection(
                RejectionCodes.SALES_ITEM_NOT_SELLABLE,
                $"The item is not sellable for the legal entity.",
                new Dictionary<string, string>
                {
                    ["itemId"] = itemId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString(),
                });
        }

        return settings;
    }

    internal static async Task EnsureSellableAsync(
        IItemCatalog items,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var item = await items.Get(itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.SALES_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        try
        {
            var settings = await items.GetCompanySettings(itemId, legalEntityId, cancellationToken);

            if (!settings.Sellable)
            {
                throw new Rejection(
                    RejectionCodes.SALES_ITEM_NOT_SELLABLE,
                    $"The item {item.Code} is not sellable for the legal entity.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }
        }
        catch (Rejection rejection) when (rejection.Code == "MASTERDATA_ITEM_SETTINGS_MISSING")
        {
            throw new Rejection(
                RejectionCodes.SALES_CUSTOMER_INELIGIBLE,
                $"The item {item.Code} has no company settings for the legal entity.",
                new Dictionary<string, string>
                {
                    ["itemId"] = itemId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString(),
                });
        }
    }
}
