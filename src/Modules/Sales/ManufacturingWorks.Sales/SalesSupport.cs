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
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Sales;

internal static class SalesPermissions
{
    internal const string Read = "sales.read";
    internal const string OrderManage = "sales.order.manage";
    internal const string OrderApprove = "sales.order.approve";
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

internal static class SalesRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The sales module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static string CorrelationId(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class SalesRequest
{
    internal static string IdempotencyKey(HttpRequest request, bool required)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();

        if (key.Length == 0 && !required)
        {
            return "";
        }

        if (key.Length is 0 or > 200)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "Idempotency-Key is required and may not exceed 200 characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Required, at most 200 characters." });
        }

        return key;
    }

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

        var bytes = Decode(raw);

        if (bytes.Length != 16)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }

        return new Guid(bytes);
    }

    internal static string EncodeCursor(Guid id) => Encode(id.ToByteArray());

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
                new Dictionary<string, string> { ["version"] = currentVersion.ToString(CultureInfo.InvariantCulture) });
        }

        return currentVersion;
    }

    internal static void SetVersionHeader(HttpContext context, int version) =>
        context.Response.Headers.ETag = $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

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
                "PLATFORM_SETTING_VALUE_INVALID",
                "The request body is not valid JSON.",
                new Dictionary<string, string> { ["body"] = "Invalid JSON." });
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static byte[] Decode(string raw)
    {
        var normalized = raw.Replace('-', '+').Replace('_', '/');
        normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');

        try
        {
            return Convert.FromBase64String(normalized);
        }
        catch (FormatException)
        {
            throw new Rejection("PLATFORM_CURSOR_INVALID", "The cursor is not valid for this collection.");
        }
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

internal static class SalesFormat
{
    internal static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    internal static decimal RoundMoney(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    internal static decimal RoundPercent(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    internal static QuantityView Quantity(decimal value, string uom) =>
        new(value.ToString("0.000000", CultureInfo.InvariantCulture), uom);

    internal static MoneyView Money(decimal value, string currency) =>
        new(value.ToString("0.0000", CultureInfo.InvariantCulture), currency);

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
                "PLATFORM_SETTING_VALUE_INVALID",
                "A quantity value is required.",
                new Dictionary<string, string> { [$"{field}.value"] = "A decimal quantity is required." });
        }

        if (value <= 0)
        {
            throw new Rejection(
                "SALES_QUANTITY_INVALID",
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
                "PLATFORM_SETTING_VALUE_INVALID",
                "The quantity unit and the line unit disagree.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Must match the line unit." });
        }

        if (string.IsNullOrWhiteSpace(uom) || uom.Length > 16)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (RoundQuantity(value), uom);
    }

    internal static (decimal Amount, string Currency) ParsePrice(
        MoneyPayload? payload,
        string baseCurrency,
        string field)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.Amount))
        {
            throw new Rejection(
                "SALES_PRICE_NOT_FOUND",
                "Every line requires an explicit unit price.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Required." });
        }

        if (!decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "The unit price is not a decimal amount.",
                new Dictionary<string, string> { [$"{field}.amount"] = "A decimal amount." });
        }

        if (amount < 0)
        {
            throw new Rejection(
                "SALES_PRICE_INVALID",
                "A unit price may not be negative.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Not negative." });
        }

        var currency = payload.Currency?.Trim().ToUpperInvariant() ?? "";

        if (currency.Length == 0)
        {
            currency = baseCurrency;
        }

        if (currency.Length != 3)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A three-letter currency code is required.",
                new Dictionary<string, string> { [$"{field}.currency"] = "An ISO 4217 code." });
        }

        if (!string.Equals(currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "ACCOUNTING_CURRENCY_UNSUPPORTED",
                $"The legal entity posts in {baseCurrency}.",
                new Dictionary<string, string> { [$"{field}.currency"] = baseCurrency });
        }

        return (RoundMoney(amount), currency);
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
                "SALES_DISCOUNT_INVALID",
                "A discount percentage must be between 0 and 100.",
                new Dictionary<string, string> { [field] = "Between 0 and 100." });
        }

        return RoundPercent(discount);
    }

    internal static string Text(string? value, string field, int maxLength, bool required)
    {
        var text = value?.Trim() ?? "";

        if (required && text.Length == 0)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        if (text.Length > maxLength)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return text;
    }

    internal static DateOnly EnsureDate(DateOnly value, string field)
    {
        if (value == default)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        return value;
    }

    internal static DateOnly BusinessDate(string timeZone, DateTimeOffset instant) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime)
            : DateOnly.FromDateTime(instant.UtcDateTime);

    internal static decimal LineAmount(decimal quantity, decimal unitPrice, decimal discountPercent) =>
        RoundMoney(quantity * unitPrice * (1 - discountPercent / 100));

    internal static decimal NetUnitPrice(decimal unitPrice, decimal discountPercent) =>
        unitPrice * (1 - discountPercent / 100);
}

internal static class SalesSettings
{
    internal const string MaxDiscountPercentKey = "Sales:MaxDiscountPercent";
    internal const string QuotationValidityDaysKey = "Sales:QuotationValidityDays";
    internal const string ReservationExpiryDaysKey = "Sales:ReservationExpiryDays";

    internal static decimal MaxDiscountPercent(IConfiguration configuration)
    {
        var percent = configuration.GetValue<decimal?>(MaxDiscountPercentKey) ?? 0m;
        return percent < 0 ? 0 : percent > 100 ? 100 : SalesFormat.RoundPercent(percent);
    }

    internal static int QuotationValidityDays(IConfiguration configuration)
    {
        var days = configuration.GetValue<int?>(QuotationValidityDaysKey) ?? 30;
        return days < 0 ? 0 : days;
    }

    internal static int ReservationExpiryDays(IConfiguration configuration)
    {
        var days = configuration.GetValue<int?>(ReservationExpiryDaysKey) ?? 7;
        return days < 1 ? 1 : days;
    }
}

internal static class SalesAudit
{
    internal static async Task AppendAsync(
        IServiceProvider services,
        AuditEntry entry,
        CancellationToken cancellationToken)
    {
        if (services.GetService<IAuditTrail>() is { } trail)
        {
            await trail.Append(entry, cancellationToken);
        }
    }
}

internal static class SalesErrors
{
    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };
}

internal static class SalesPaging
{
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
}

internal static class SalesPartners
{
    internal static async Task EnsureCustomerAsync(
        IBusinessPartnerDirectory partners,
        Guid customerId,
        CancellationToken cancellationToken)
    {
        var partner = await partners.Get(customerId, cancellationToken);

        if (!partner.IsCustomer || !partner.IsActive)
        {
            throw new Rejection(
                "SALES_CUSTOMER_INELIGIBLE",
                $"The business partner {partner.Code} is not an active customer.",
                new Dictionary<string, string> { ["customerId"] = customerId.ToString() });
        }
    }
}

internal static class SalesItems
{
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
                "SALES_ITEM_INACTIVE",
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        try
        {
            var settings = await items.GetCompanySettings(itemId, legalEntityId, cancellationToken);

            if (!settings.Sellable)
            {
                throw new Rejection(
                    "SALES_ITEM_NOT_SELLABLE",
                    $"The item {item.Code} is not sellable for the legal entity.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }
        }
        catch (Rejection rejection) when (rejection.Code == "MASTERDATA_ITEM_SETTINGS_MISSING")
        {
            throw new Rejection(
                "SALES_CUSTOMER_INELIGIBLE",
                $"The item {item.Code} has no company settings for the legal entity.",
                new Dictionary<string, string>
                {
                    ["itemId"] = itemId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString(),
                });
        }
    }
}
