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

namespace ManufacturingWorks.Procurement;

internal static class ProcurementPermissions
{
    internal const string Read = "procurement.read";
    internal const string RequisitionManage = "procurement.requisition.manage";
    internal const string OrderManage = "procurement.order.manage";
    internal const string OrderApprove = "procurement.order.approve";
    internal const string ReceiptPost = "procurement.receipt.post";
    internal const string ReturnManage = "procurement.return.manage";

    internal const string OrdersPrefix = "procurement.order.";
    internal const string ReceiptsPrefix = "procurement.receipt.";
}

internal static class PurchaseOrderStatuses
{
    internal const string Draft = "draft";
    internal const string Submitted = "submitted";
    internal const string PendingApproval = "pending_approval";
    internal const string Approved = "approved";
    internal const string Issued = "issued";
    internal const string PartiallyReceived = "partially_received";
    internal const string FullyReceived = "fully_received";
    internal const string Closed = "closed";
    internal const string Rejected = "rejected";
    internal const string Cancelled = "cancelled";
}

internal static class PurchaseRequisitionStatuses
{
    internal const string Draft = "draft";
    internal const string Submitted = "submitted";
    internal const string Approved = "approved";
}

internal static class RfqStatuses
{
    internal const string Issued = "issued";
    internal const string Closed = "closed";
}

internal static class PurchaseReturnStatuses
{
    internal const string Draft = "draft";
    internal const string Completed = "completed";
}

internal static class ProcurementSources
{
    internal const string Manual = "manual";
    internal const string PlanningSuggestion = "planning_suggestion";
    internal const string PurchaseRequisition = "purchase_requisition";
    internal const string SupplierQuotation = "supplier_quotation";
}

internal static class ProcurementRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The procurement module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static string CorrelationId(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");

    internal static SessionIdentity Session(ClaimsPrincipal principal) => principal.Session();
}

internal static class ProcurementRequest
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

internal static class ProcurementFormat
{
    internal static decimal RoundQuantity(decimal value) =>
        Math.Round(value, 6, MidpointRounding.AwayFromZero);

    internal static decimal RoundMoney(decimal value) =>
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
                "PROCUREMENT_QUANTITY_INVALID",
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
                "PROCUREMENT_PRICE_INVALID",
                "A money amount may not be negative.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Not negative." });
        }

        return (RoundMoney(amount), currency);
    }

    internal static void EnsureCurrency(decimal amount, string currency, string expectedCurrency, string field)
    {
        if (!string.Equals(currency, expectedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "ACCOUNTING_CURRENCY_UNSUPPORTED",
                $"The amount in {currency} cannot be used in a document whose currency is {expectedCurrency}.",
                new Dictionary<string, string> { [field] = expectedCurrency });
        }
    }

    internal static void EnsureBaseCurrency(string currency, LegalEntitySnapshot entity)
    {
        if (!string.Equals(currency, entity.BaseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                "ACCOUNTING_CURRENCY_UNSUPPORTED",
                $"The legal entity posts in {entity.BaseCurrency}.",
                new Dictionary<string, string> { ["currency"] = entity.BaseCurrency });
        }
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection("PROCUREMENT_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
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

    internal static DateTimeOffset ToUtc(DateTimeOffset value) =>
        value.ToUniversalTime();

    internal static int BusinessYear(string timeZone, DateTimeOffset instant) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? TimeZoneInfo.ConvertTime(instant, zone).Year
            : instant.UtcDateTime.Year;

    internal static DateOnly BusinessDate(string timeZone, DateTimeOffset instant) =>
        TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime)
            : DateOnly.FromDateTime(instant.UtcDateTime);
}

internal static class ProcurementItems
{
    internal static async Task<BusinessPartnerSnapshot> EnsureSupplierAsync(
        IBusinessPartnerDirectory partners,
        Guid supplierId,
        CancellationToken cancellationToken)
    {
        var partner = await partners.Get(supplierId, cancellationToken);

        if (!partner.IsSupplier || !partner.IsActive)
        {
            throw new Rejection(
                "PROCUREMENT_SUPPLIER_REQUIRED",
                $"The business partner {partner.Code} is not an active supplier.",
                new Dictionary<string, string> { ["supplierId"] = supplierId.ToString() });
        }

        return partner;
    }

    internal static async Task<(ItemSnapshot Item, ItemCompanySettings Settings, SerialQuantity Quantity)> EnsurePurchasableAsync(
        IItemCatalog items,
        IUomConverter? converter,
        Guid itemId,
        Guid legalEntityId,
        decimal quantity,
        string uom,
        CancellationToken cancellationToken)
    {
        var settings = await items.GetCompanySettings(itemId, legalEntityId, cancellationToken);
        var item = await items.Get(itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                "PROCUREMENT_ITEM_INACTIVE",
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        if (!settings.Purchasable)
        {
            throw new Rejection(
                "PROCUREMENT_ITEM_NOT_PURCHASABLE",
                $"The item {item.Code} is not purchasable for the legal entity.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        var value = await BaseQuantityAsync(converter, item, quantity, uom, cancellationToken);
        return (item, settings, new SerialQuantity(value, item.BaseUom));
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
            return ProcurementFormat.RoundQuantity(quantity);
        }

        if (converter is null)
        {
            throw new Rejection(
                "PROCUREMENT_UOM_MISMATCH",
                $"The quantity is expressed in {requested} but the item base unit is {item.BaseUom}.",
                new Dictionary<string, string> { ["uom"] = requested });
        }

        return ProcurementFormat.RoundQuantity(
            await converter.Convert(quantity, requested, item.BaseUom, item.ItemId, cancellationToken));
    }
}

internal readonly record struct SerialQuantity(decimal Value, string Uom);

internal static class ProcurementAudit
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

internal static class ProcurementErrors
{
    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };
}

internal static class ProcurementPaging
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

internal static class ProcurementSettings
{
    internal const string MatchTolerancePercentKey = "Procurement:MatchTolerancePercent";

    internal static decimal MatchTolerancePercent(IConfiguration configuration)
    {
        var percent = configuration.GetValue<decimal?>(MatchTolerancePercentKey) ?? 0m;
        return percent < 0 ? 0 : percent;
    }
}
