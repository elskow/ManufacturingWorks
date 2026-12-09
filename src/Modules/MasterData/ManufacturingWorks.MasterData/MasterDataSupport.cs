using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.MasterData;

internal static class MasterDataPermissions
{
    internal const string ItemRead = "masterdata.item.read";
    internal const string ItemManage = "masterdata.item.manage";
    internal const string UomManage = "masterdata.uom.manage";
    internal const string CategoryManage = "masterdata.category.manage";
}

internal static class ItemTypes
{
    internal const string RawMaterial = "raw_material";
    internal const string Packaging = "packaging";
    internal const string Component = "component";
    internal const string SemiFinished = "semi_finished";
    internal const string FinishedGood = "finished_good";
    internal const string Consumable = "consumable";
    internal const string Service = "service";
    internal const string NonStock = "non_stock";

    internal static IReadOnlySet<string> All { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        RawMaterial,
        Packaging,
        Component,
        SemiFinished,
        FinishedGood,
        Consumable,
        Service,
        NonStock,
    };
}

internal static class TrackingPolicies
{
    internal const string None = "none";
    internal const string Lot = "lot";
    internal const string Serial = "serial";
}

internal sealed record PageMetadata(string? NextCursor, bool HasMore);

internal sealed record TrackingPayload(bool Lot, bool Serial, bool Expiry);

internal sealed record ItemSnapshotPayload(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    TrackingPayload Tracking,
    bool Active);

internal sealed record ItemEventPayload(
    Guid EventId,
    Guid TenantId,
    Guid Id,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    TrackingPayload Tracking,
    bool Active,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ItemSnapshotPayload? Before);

internal sealed record UomConversionEventPayload(
    Guid EventId,
    Guid TenantId,
    Guid Id,
    Guid ItemId,
    string ItemCode,
    string BaseUom,
    string AlternateUom,
    decimal Factor,
    bool Deleted);

internal sealed record ItemResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    string? Description,
    string ItemType,
    string BaseUom,
    Guid? CategoryId,
    string TrackingPolicy,
    bool ExpiryRequired,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record ItemPageResponse(IReadOnlyList<ItemResponse> Items, PageMetadata Page);

internal sealed record ItemCompanySettingsResponse(
    Guid ItemId,
    Guid LegalEntityId,
    bool Purchasable,
    bool Sellable,
    bool StockManaged,
    string? DefaultTaxCode,
    int Version);

internal sealed record ItemReadResponse(ItemResponse Item, ItemCompanySettingsResponse? Settings);

internal sealed record ItemCategoryResponse(
    Guid Id,
    int Version,
    string Code,
    string Name,
    Guid? ParentCategoryId,
    bool IsActive);

internal sealed record ItemCategoryPageResponse(IReadOnlyList<ItemCategoryResponse> Items, PageMetadata Page);

internal sealed record UomResponse(Guid Id, int Version, string Code, string Name, bool IsActive);

internal sealed record UomPageResponse(IReadOnlyList<UomResponse> Items, PageMetadata Page);

internal sealed record UomConversionResponse(
    Guid Id,
    Guid ItemId,
    string FromUom,
    string ToUom,
    string Factor,
    int Version);

internal sealed record UomConversionPageResponse(IReadOnlyList<UomConversionResponse> Items, PageMetadata Page);

internal sealed record CurrencyResponse(string Code, int MinorUnits, bool IsActive);

internal sealed record CurrencyPageResponse(IReadOnlyList<CurrencyResponse> Items, PageMetadata Page);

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
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "A tenant session is required.");
        return context.User.Session().RequiredTenantId;
    }

    internal static string Code(string? value, string field = "code")
    {
        var code = value?.Trim().ToUpperInvariant() ?? "";

        if (code.Length is 0 or > 32 || code.Any(character =>
                !char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-')))
        {
            throw new Rejection(
                "MASTERDATA_CODE_INVALID",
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
                "MASTERDATA_VALUE_INVALID",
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
                "MASTERDATA_VALUE_INVALID",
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

    internal static string ItemType(string? value)
    {
        var itemType = value?.Trim().ToLowerInvariant() ?? "";

        if (!ItemTypes.All.Contains(itemType))
        {
            throw new Rejection(
                "MASTERDATA_ITEM_TYPE_UNKNOWN",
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
                "MASTERDATA_TRACKING_POLICY_INVALID",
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
                "MASTERDATA_CONVERSION_FACTOR_INVALID",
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
                "MASTERDATA_CONVERSION_FACTOR_INVALID",
                "The conversion factor is too large to invert.",
                new Dictionary<string, string> { ["factor"] = "Too large to invert." });
        }

        return inverted;
    }

    internal static string FactorText(decimal factor) =>
        factor.ToString("0.00000000", CultureInfo.InvariantCulture);

    internal static int Limit(HttpRequest request)
    {
        var raw = request.Query["limit"].ToString();

        if (string.IsNullOrWhiteSpace(raw))
        {
            return 50;
        }

        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit is < 1 or > 200)
        {
            throw new Rejection("PLATFORM_PAGE_SIZE_EXCEEDED", "The page size must be between 1 and 200.");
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

    internal static int RequiredVersion(HttpRequest request, int currentVersion)
    {
        var value = IfMatch(request);

        if (value is null)
        {
            throw new Rejection("PLATFORM_PRECONDITION_REQUIRED", "If-Match is required and must carry the current version.");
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
                "PLATFORM_CONCURRENCY_CONFLICT",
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

    internal static async Task<Item> RequireItem(
        MasterDataDbContext database,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        return await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The item does not exist.");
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
                "MASTERDATA_UOM_UNKNOWN",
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
                "MASTERDATA_CATEGORY_NOT_FOUND",
                "The item category does not exist in the tenant catalog.",
                new Dictionary<string, string> { ["categoryId"] = categoryId.ToString() });
        }
    }

    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };

    internal static async Task<(List<T> Rows, bool HasMore)> PageAsync<T>(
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
