using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Manufacturing;

internal static class ManufacturingPermissions
{
    internal const string Read = "manufacturing.read";
    internal const string DefinitionManage = "manufacturing.definition.manage";
    internal const string OrderManage = "manufacturing.order.manage";
    internal const string OrderApprove = "manufacturing.order.approve";
}

internal static class ProductionOrderStatuses
{
    internal const string Draft = "draft";
    internal const string Planned = "planned";
    internal const string Released = "released";
    internal const string InProgress = "in_progress";
    internal const string OnHold = "on_hold";
    internal const string Completed = "completed";
    internal const string Closed = "closed";
    internal const string Cancelled = "cancelled";
}

internal static class DefinitionStatuses
{
    internal const string Active = "active";
    internal const string Inactive = "inactive";
}

internal static class RevisionStatuses
{
    internal const string Draft = "draft";
    internal const string Active = "active";
    internal const string Inactive = "inactive";
}

internal static class ProductionModels
{
    internal const string Process = "process";
    internal const string Discrete = "discrete";
}

internal static class DefinitionLineTypes
{
    internal const string Input = "input";
    internal const string Output = "output";
}

internal static class OutputTypes
{
    internal const string Main = "main";
    internal const string CoProduct = "co_product";
    internal const string ByProduct = "by_product";
}

internal static class IssuePolicies
{
    internal const string Manual = "manual";
    internal const string Backflush = "backflush";
}

internal static class ProductionReportTypes
{
    internal const string MaterialIssue = "material_issue";
    internal const string Production = "production";
}

internal static class OperationStatuses
{
    internal const string Pending = "pending";
    internal const string InProgress = "in_progress";
    internal const string Completed = "completed";
}

internal static class ScrapKinds
{
    internal const string Scrap = "scrap";
    internal const string Loss = "loss";
}

internal static class MaterialPlanActions
{
    internal const string Produce = "produce";
    internal const string Purchase = "purchase";
    internal const string None = "none";
}

internal static class ManufacturingRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The manufacturing module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static string CorrelationId(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class ManufacturingRequest
{
    internal static string IdempotencyKey(HttpRequest request)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();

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

internal static class ManufacturingFormat
{
    internal static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    internal static decimal RoundMoney(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    internal static decimal RoundRate(decimal value) =>
        Math.Round(value, 8, MidpointRounding.AwayFromZero);

    internal static decimal RoundPercent(decimal value) =>
        Math.Round(value, 4, MidpointRounding.AwayFromZero);

    internal static QuantityView Quantity(decimal value, string uom) =>
        new(value.ToString("0.000000", CultureInfo.InvariantCulture), uom);

    internal static MoneyView Money(decimal value, string currency) =>
        new(value.ToString("0.0000", CultureInfo.InvariantCulture), currency);

    internal static (decimal Value, string Uom) ParseQuantity(QuantityPayload? payload, string field)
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
                "MANUFACTURING_QUANTITY_INVALID",
                "A quantity must be greater than zero.",
                new Dictionary<string, string> { [$"{field}.value"] = "Greater than zero." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (RoundQuantity(value), uom);
    }

    internal static decimal ParseNonNegativeQuantity(QuantityPayload? payload, string field, string expectedUom)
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

        if (value < 0)
        {
            throw new Rejection(
                "MANUFACTURING_QUANTITY_INVALID",
                "A reported quantity may not be negative.",
                new Dictionary<string, string> { [$"{field}.value"] = "Not negative." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (!string.Equals(uom, expectedUom, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "MANUFACTURING_UOM_CONVERSION_MISSING",
                $"The reported quantity is expressed in {uom} but the order is in {expectedUom}.",
                new Dictionary<string, string> { [$"{field}.uom"] = expectedUom });
        }

        return RoundQuantity(value);
    }

    internal static (decimal Amount, string Currency) ParseMoney(MoneyPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A money amount is required.",
                new Dictionary<string, string> { [$"{field}.amount"] = "A decimal amount is required." });
        }

        var currency = payload.Currency?.Trim().ToUpperInvariant() ?? "";

        if (currency.Length != 3)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A three-letter currency code is required.",
                new Dictionary<string, string> { [$"{field}.currency"] = "An ISO 4217 code." });
        }

        if (amount < 0)
        {
            throw new Rejection(
                "MANUFACTURING_RATE_INVALID",
                "A rate may not be negative.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Not negative." });
        }

        return (RoundRate(amount), currency);
    }

    internal static decimal ParsePercentage(string? value, string field, decimal minimum, decimal maximum)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A percentage is required.",
                new Dictionary<string, string> { [field] = "A decimal percentage is required." });
        }

        if (parsed < minimum || parsed > maximum)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"The percentage must lie between {minimum} and {maximum}.",
                new Dictionary<string, string> { [field] = $"{minimum:0.####} to {maximum:0.####}." });
        }

        return RoundPercent(parsed);
    }

    internal static decimal? OptionalPercentage(string? value, string field, decimal minimum, decimal maximum) =>
        string.IsNullOrWhiteSpace(value) ? null : ParsePercentage(value, field, minimum, maximum);

    internal static decimal ParseRunTime(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A run time per unit is required.",
                new Dictionary<string, string> { [field] = "A decimal minute value is required." });
        }

        if (parsed < 0)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A run time may not be negative.",
                new Dictionary<string, string> { [field] = "Not negative." });
        }

        return Math.Round(parsed, 4, MidpointRounding.AwayFromZero);
    }

    internal static void EnsureCurrency(string currency, string expectedCurrency, string field)
    {
        if (!string.Equals(currency, expectedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "ACCOUNTING_CURRENCY_UNSUPPORTED",
                $"The amount is in {currency} but the legal entity posts in {expectedCurrency}.",
                new Dictionary<string, string> { [field] = expectedCurrency });
        }
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection("MANUFACTURING_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }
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

    internal static DateOnly EnsureDate(DateOnly? value, string field)
    {
        if (value is not { } date || date == default)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        return date;
    }

    internal static DateOnly BusinessDate(string timeZone, DateTimeOffset instant) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime)
            : DateOnly.FromDateTime(instant.UtcDateTime);
}

internal static class ManufacturingItems
{
    internal static async Task<ItemSnapshot> EnsureItemAsync(
        IItemCatalog items,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var item = await items.Get(itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                "MANUFACTURING_ITEM_INACTIVE",
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        return item;
    }

    internal static async Task<decimal> BaseQuantityAsync(
        IUomConverter? converter,
        ItemSnapshot item,
        decimal quantity,
        string? uom,
        CancellationToken cancellationToken)
    {
        var requested = string.IsNullOrWhiteSpace(uom) ? item.BaseUom : uom.Trim();

        if (string.Equals(requested, item.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            return ManufacturingFormat.RoundQuantity(quantity);
        }

        if (converter is null)
        {
            throw new Rejection(
                "MANUFACTURING_UOM_CONVERSION_MISSING",
                $"The quantity is expressed in {requested} but the item base unit is {item.BaseUom}.",
                new Dictionary<string, string> { ["uom"] = requested });
        }

        return ManufacturingFormat.RoundQuantity(
            await converter.Convert(quantity, requested, item.BaseUom, item.ItemId, cancellationToken));
    }
}

internal static class ManufacturingAudit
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

internal static class ManufacturingErrors
{
    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };
}

internal static class ManufacturingPaging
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

internal static class ManufacturingSettings
{
    internal const string OverConsumptionTolerancePercentKey = "Manufacturing:OverConsumptionTolerancePercent";

    internal static decimal OverConsumptionTolerancePercent(IConfiguration configuration)
    {
        var percent = configuration.GetValue<decimal?>(OverConsumptionTolerancePercentKey) ?? 0m;
        return percent < 0 ? 0 : percent;
    }
}
