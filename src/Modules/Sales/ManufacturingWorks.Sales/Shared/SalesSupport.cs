using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace ManufacturingWorks.Sales;

internal static class SalesPermissions
{
    internal const string Read = "sales.read";
    internal const string OrderManage = "sales.order.manage";
    internal const string DiscountOverride = "sales.discount.override";
    internal const string CreditOverride = "sales.credit.override";
    internal const string DeliveryManage = "sales.delivery.manage";
    internal const string ReturnManage = "sales.return.manage";
    internal const string IntegrationManage = "platform.integration.manage";
}

internal static class QuotationStatuses
{
    internal const string Draft = "draft";
    internal const string Confirmed = "confirmed";
    internal const string Accepted = "accepted";
    internal const string Rejected = "rejected";
    internal const string Superseded = "superseded";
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
    internal const string PackedReady = "packed_ready";
    internal const string Packed = "packed";
    internal const string Confirmed = "confirmed";
    internal const string Delivered = "delivered";
    internal const string Cancelled = "cancelled";

    internal static bool IsIssued(string status) => status is Confirmed or Delivered;

    internal static bool IsActive(string status) => status is Open or PackedReady or Packed;
}

internal static class PickTaskStatuses
{
    internal const string Open = "open";
    internal const string InProgress = "in_progress";
    internal const string Completed = "completed";
    internal const string Cancelled = "cancelled";

    internal static bool IsActive(string status) => status is Open or InProgress;
}

internal static class PickTaskLineStatuses
{
    internal const string Open = "open";
    internal const string Picked = "picked";
}

internal static class ShipmentStatuses
{
    internal const string Planned = "planned";
    internal const string InTransit = "in_transit";
    internal const string Delivered = "delivered";
    internal const string Cancelled = "cancelled";

    internal static bool IsTerminal(string status) => status is Delivered or Cancelled;

    internal static bool IsValid(string status) => status is Planned or InTransit or Delivered or Cancelled;
}

internal static class SalesReturnStatuses
{
    internal const string Draft = "draft";
    internal const string Authorized = "authorized";
    internal const string Cancelled = "cancelled";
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
    internal const string QuotationAlreadyConverted = "SALES_QUOTATION_ALREADY_CONVERTED";
    internal const string InvoiceDateFuture = "SALES_INVOICE_DATE_FUTURE";
    internal const string AmendmentOperation = "sales_order_amendment";
}

internal static class SalesIndexes
{
    internal const string SourceQuotation = "ux_sales_orders_source_quotation";
}

internal sealed record SalesShipToValues(
    string Name,
    string Line1,
    string? Line2,
    string? City,
    string? PostalCode,
    string? CountryCode,
    string? ContactName,
    string? ContactEmail,
    string? ContactPhone);

internal static class SalesShipTo
{
    internal static SalesShipToValues? Parse(ShipToSnapshotPayload? payload, string field)
    {
        if (payload is null)
        {
            return null;
        }

        var any = new[]
        {
            payload.Name,
            payload.Line1,
            payload.Line2,
            payload.City,
            payload.PostalCode,
            payload.CountryCode,
            payload.ContactName,
            payload.ContactEmail,
            payload.ContactPhone
        }.Any(value => !string.IsNullOrWhiteSpace(value));

        if (!any)
        {
            return null;
        }

        var name = Format.Text(payload.Name, $"{field}.name", 200, true);
        var line1 = Format.Text(payload.Line1, $"{field}.line1", 200, true);
        var line2 = OptionalText(payload.Line2, $"{field}.line2", 200);
        var city = OptionalText(payload.City, $"{field}.city", 120);
        var postalCode = OptionalText(payload.PostalCode, $"{field}.postalCode", 20);
        var countryCode = OptionalText(payload.CountryCode, $"{field}.countryCode", 2)?.ToUpperInvariant();

        if (countryCode is not null
            && (countryCode.Length != 2 || !countryCode.All(char.IsLetter)))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The country code must be a two-letter code.",
                $"{field}.countryCode",
                "Two letters.");
        }

        var contactName = OptionalText(payload.ContactName, $"{field}.contactName", 120);
        var contactEmail = OptionalText(payload.ContactEmail, $"{field}.contactEmail", 254);

        if (contactEmail is not null)
        {
            var at = contactEmail.IndexOf('@');

            if (at <= 0
                || at == contactEmail.Length - 1
                || contactEmail.Any(character => char.IsWhiteSpace(character) || character == ','))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "The contact email address is not valid.",
                    $"{field}.contactEmail",
                    "A valid email address.");
            }
        }

        var contactPhone = OptionalText(payload.ContactPhone, $"{field}.contactPhone", 32);
        return new SalesShipToValues(
            name,
            line1,
            line2,
            city,
            postalCode,
            countryCode,
            contactName,
            contactEmail,
            contactPhone);
    }

    internal static SalesShipToValues? FromOrder(SalesOrder order) =>
        string.IsNullOrWhiteSpace(order.ShipToName)
            ? null
            : new SalesShipToValues(
                order.ShipToName,
                order.ShipToLine1 ?? "",
                order.ShipToLine2,
                order.ShipToCity,
                order.ShipToPostalCode,
                order.ShipToCountryCode,
                order.ShipToContactName,
                order.ShipToContactEmail,
                order.ShipToContactPhone);

    internal static ShipToView? View(
        string? name,
        string? line1,
        string? line2,
        string? city,
        string? postalCode,
        string? countryCode,
        string? contactName,
        string? contactEmail,
        string? contactPhone) =>
        string.IsNullOrWhiteSpace(name)
            ? null
            : new ShipToView(
                name,
                line1 ?? "",
                line2,
                city,
                postalCode,
                countryCode,
                contactName,
                contactEmail,
                contactPhone);

    private static string? OptionalText(string? value, string field, int maxLength)
    {
        var text = Format.Text(value, field, maxLength, false);
        return text.Length == 0 ? null : text;
    }
}

internal static class SalesOrderLineValidation
{
    internal static async Task EnsureWarehouseAsync(
        IWarehouseDirectory warehouses,
        IScopeAuthorizer scopeAuthorizer,
        string permission,
        Guid tenantId,
        Guid legalEntityId,
        Guid warehouseId,
        Guid? storageLocationId,
        string field,
        CancellationToken cancellationToken)
    {
        await ValidateWarehouseAsync(
            warehouses,
            tenantId,
            legalEntityId,
            warehouseId,
            storageLocationId,
            field,
            cancellationToken);
        await scopeAuthorizer.DemandWarehouse(permission, warehouseId, cancellationToken);
    }

    internal static async Task ValidateWarehouseAsync(
        IWarehouseDirectory warehouses,
        Guid tenantId,
        Guid legalEntityId,
        Guid warehouseId,
        Guid? storageLocationId,
        string field,
        CancellationToken cancellationToken)
    {
        var warehouse = await warehouses.Find(warehouseId, cancellationToken);

        if (warehouse is null || warehouse.TenantId != tenantId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No warehouse matches the identifier.",
                $"{field}.warehouseId",
                "Unknown warehouse.");
        }

        if (warehouse.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.SALES_WAREHOUSE_ENTITY_MISMATCH,
                "The warehouse belongs to another legal entity.",
                new Dictionary<string, string>
                {
                    [$"{field}.warehouseId"] = "Must belong to the legal entity.",
                    ["legalEntityId"] = legalEntityId.ToString()
                });
        }

        if (!warehouse.IsActive)
        {
            throw new Rejection(
                RejectionCodes.SALES_LOCATION_INVALID,
                "The warehouse is inactive.",
                $"{field}.warehouseId",
                "Must be active.");
        }

        if (storageLocationId is { } locationId)
        {
            if (locationId == Guid.Empty)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No storage location matches the identifier.",
                    $"{field}.storageLocationId",
                    "Unknown storage location.");
            }

            var location = await warehouses.FindLocation(locationId, cancellationToken);

            if (location is null)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "No storage location matches the identifier.",
                    $"{field}.storageLocationId",
                    "Unknown storage location.");
            }

            if (location.WarehouseId != warehouseId)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_WAREHOUSE_MISMATCH,
                    "The storage location belongs to another warehouse.",
                    new Dictionary<string, string>
                    {
                        [$"{field}.storageLocationId"] = "Must belong to the selected warehouse.",
                        [$"{field}.warehouseId"] = warehouseId.ToString()
                    });
            }

            if (!location.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.SALES_LOCATION_INVALID,
                    "The storage location is inactive.",
                    $"{field}.storageLocationId",
                    "Must be active.");
            }
        }
    }

    internal static async Task EnsureLotAsync(
        ILotContextReader lotContexts,
        Guid legalEntityId,
        Guid itemId,
        Guid? lotId,
        string field,
        CancellationToken cancellationToken)
    {
        if (lotId is not { } id || id == Guid.Empty)
        {
            return;
        }

        var context = await lotContexts.GetLotContext(id, legalEntityId, cancellationToken);

        if (context is not null && context.ItemId != itemId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_ITEM_MISMATCH,
                "The lot belongs to another item.",
                $"{field}.lotId",
                "Must belong to the selected item.");
        }
    }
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

internal static class SalesOutbox
{
    internal static Guid Publish(
        SalesDbContext database,
        Guid tenantId,
        string eventType,
        Func<Guid, object> payloadFactory,
        DateTimeOffset now,
        string correlationId)
    {
        var eventId = Guid.NewGuid();

        OutboxWriter<OutboxMessage>.Add(
            database,
            OutboxWriter<OutboxMessage>.Create(
                tenantId,
                eventId,
                eventType,
                payloadFactory(eventId),
                now,
                correlationId));

        return eventId;
    }
}

internal static class SalesIdempotency
{
    internal static Task<IdempotencyKey?> FindAsync(
        SalesDbContext database,
        Guid tenantId,
        string operation,
        string key,
        CancellationToken cancellationToken) =>
        database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId
                    && x.Operation == operation
                    && x.Key == key,
                cancellationToken);

    internal static void Record(
        SalesDbContext database,
        Guid tenantId,
        string operation,
        string key,
        Guid resourceId,
        string? fingerprint,
        DateTimeOffset now)
    {
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = operation,
            Key = key,
            ResourceId = resourceId,
            RequestFingerprint = fingerprint,
            CreatedAt = now
        });
    }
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
                "body",
                "Invalid JSON.");
        }
    }

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static string Fingerprint(object payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOptions))))
            .ToLowerInvariant();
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
                $"{field}.value",
                "A decimal quantity is required.");
        }

        if (value <= 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_QUANTITY_INVALID,
                "A quantity must be greater than zero.",
                $"{field}.value",
                "Greater than zero.");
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
                $"{field}.uom",
                "Must match the line unit.");
        }

        if (string.IsNullOrWhiteSpace(uom) || uom.Length > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                $"{field}.uom",
                "Required, at most 16 characters.");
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
                $"{field}.amount",
                "Required.");
        }

        if (!decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The unit price is not a decimal amount.",
                $"{field}.amount",
                "A decimal amount.");
        }

        if (amount < 0)
        {
            throw new Rejection(
                RejectionCodes.SALES_PRICE_INVALID,
                "A unit price may not be negative.",
                $"{field}.amount",
                "Not negative.");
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
                field,
                "An ISO 4217 code.");
        }

        if (!string.Equals(normalized, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.SALES_CURRENCY_UNSUPPORTED,
                $"The legal entity posts in {baseCurrency}.",
                field,
                baseCurrency);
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
                field,
                "Between 0 and 100.");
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
        decimal quantity,
        string pricingUom,
        string baseCurrency,
        string field,
        CancellationToken cancellationToken)
    {
        var resolved = await resolver.ResolveSales(
            new PriceQuery(tenantId, legalEntityId, customerId, itemId, pricingDate, pricingUom, quantity),
            cancellationToken);
        var currency = SalesFormat.EnsureBaseCurrency(resolved.CurrencyCode, baseCurrency, field);

        return resolved with
        {
            UnitPrice = Amounts.RoundMoney(resolved.UnitPrice),
            CurrencyCode = currency
        };
    }
}

internal static class SalesSettings
{
    internal const string MaxDiscountPercentKey = "Sales:MaxDiscountPercent";
    internal const string QuotationValidityDaysKey = "Sales:QuotationValidityDays";
    internal const string RequirePackingKey = "Sales:RequirePacking";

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

    internal static bool RequirePacking(IConfiguration configuration) =>
        configuration.GetValue<bool?>(RequirePackingKey) ?? true;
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
                [documentField] = "Required together with counterpartLegalEntityId."
            });
    }

    internal static async Task EnsureIntercompanyAsync(
        IBusinessPartnerDirectory partners,
        Guid tenantId,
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
                "counterpartLegalEntityId",
                "Must differ from the order legal entity.");
        }

        var partner = await partners.Get(tenantId, customerId, cancellationToken);

        if (partner.LegalEntityId != counterpartLegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The customer is not linked to the counterpart legal entity.",
                "counterpartLegalEntityId",
                "The customer partner must represent this legal entity.");
        }
    }

    internal static async Task EnsureCustomerAsync(
        IBusinessPartnerDirectory partners,
        ICustomerCreditSettings creditSettings,
        Guid tenantId,
        Guid customerId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        try
        {
            var partner = await partners.Get(tenantId, customerId, cancellationToken);

            if (!partner.IsCustomer || !partner.IsActive)
            {
                throw Ineligible($"The business partner {partner.Code} is not an active customer.");
            }
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_PARTNER_INACTIVE)
        {
            throw Ineligible("The customer is inactive for the legal entity.");
        }

        var settings = await creditSettings.Get(tenantId, customerId, legalEntityId, cancellationToken);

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
                    ["legalEntityId"] = legalEntityId.ToString()
                });
    }
}

internal static class SalesItems
{
    internal static async Task<(ItemSnapshot Item, decimal Quantity, string Uom)> BaseAsync(
        IItemCatalog items,
        IUomConverter? converter,
        Guid tenantId,
        Guid itemId,
        decimal quantity,
        string uom,
        CancellationToken cancellationToken)
    {
        var item = await items.Get(tenantId, itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.SALES_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                "itemId",
                itemId.ToString());
        }

        var baseQuantity = await QuantityConversion.ToBaseAsync(
            tenantId,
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
                "uom",
                uom);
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
                $"{field}.lotId",
                "The item is not lot-tracked.");
        }

        if (!item.Tracking.SerialTracked && serialId is not null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_APPLICABLE,
                $"The item {item.Code} is not serial-tracked.",
                $"{field}.serialId",
                "The item is not serial-tracked.");
        }

        if (item.Tracking.LotTracked && lotId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOT_NOT_FOUND,
                "The lot identifier is empty.",
                $"{field}.lotId",
                "Unknown lot.");
        }

        if (item.Tracking.SerialTracked && serialId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_NOT_FOUND,
                "The serial identifier is empty.",
                $"{field}.serialId",
                "Unknown serial number.");
        }

        if (item.Tracking.SerialTracked && baseQuantity != 1m)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_QUANTITY_INVALID,
                "A serial-tracked line carries a quantity of exactly one.",
                $"{field}.quantity",
                Amounts.RoundQuantity(baseQuantity).ToString(CultureInfo.InvariantCulture));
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
                $"{field}.lotId",
                "Required for a lot-tracked item.");
        }

        if (item.Tracking.SerialTracked && serialId is null)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_SERIAL_REQUIRED,
                $"The item {item.Code} requires a serial number.",
                $"{field}.serialId",
                "Required for a serial-tracked item.");
        }

        EnsureTrackingShape(item, baseQuantity, lotId, serialId, field);
    }

    internal static async Task<ItemCompanySettings> RequireSellableSettingsAsync(
        IItemCatalog items,
        Guid tenantId,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var settings = await items.GetCompanySettings(tenantId, itemId, legalEntityId, cancellationToken);

        if (!settings.Sellable)
        {
            throw new Rejection(
                RejectionCodes.SALES_ITEM_NOT_SELLABLE,
                $"The item is not sellable for the legal entity.",
                new Dictionary<string, string>
                {
                    ["itemId"] = itemId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString()
                });
        }

        return settings;
    }

    internal static async Task<ItemSnapshot> EnsureSellableAsync(
        IItemCatalog items,
        Guid tenantId,
        Guid itemId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var item = await items.Get(tenantId, itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.SALES_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                "itemId",
                itemId.ToString());
        }

        try
        {
            var settings = await items.GetCompanySettings(tenantId, itemId, legalEntityId, cancellationToken);

            if (!settings.Sellable)
            {
                throw new Rejection(
                    RejectionCodes.SALES_ITEM_NOT_SELLABLE,
                    $"The item {item.Code} is not sellable for the legal entity.",
                    "itemId",
                    itemId.ToString());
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
                    ["legalEntityId"] = legalEntityId.ToString()
                });
        }

        return item;
    }
}
