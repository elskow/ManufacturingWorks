using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Procurement;

internal static class ProcurementPermissions
{
    internal const string Read = "procurement.read";
    internal const string RequisitionManage = "procurement.requisition.manage";
    internal const string RequisitionApprove = "procurement.requisition.approve";
    internal const string OrderManage = "procurement.order.manage";
    internal const string OrderApprove = "procurement.order.approve";
    internal const string OrderWaive = "procurement.po.waive";
    internal const string OrderAmend = "procurement.po.amend";
    internal const string ReceiptPost = "procurement.receipt.post";
    internal const string ReturnManage = "procurement.return.manage";
    internal const string MatchOverride = "procurement.match.override";

    internal const string OrdersPrefix = "procurement.order.";
    internal const string ReceiptsPrefix = "procurement.receipt.";
}

internal static class ProcurementRejections
{
    internal const string MatchOverrideForbidden = "PROCUREMENT_MATCH_OVERRIDE_FORBIDDEN";
    internal const string MatchOverrideReasonRequired = "PROCUREMENT_MATCH_OVERRIDE_REASON_REQUIRED";
    internal const string ReceiptNotPosted = "PROCUREMENT_RECEIPT_NOT_POSTED";
    internal const string QuotationRejected = "PROCUREMENT_QUOTATION_REJECTED";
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
    internal const string Rejected = "rejected";
    internal const string Cancelled = "cancelled";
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

internal static class GoodsReceiptStatuses
{
    internal const string Open = "open";
    internal const string Posted = "posted";
    internal const string Reversed = "reversed";
}

internal static class ProcurementSources
{
    internal const string Manual = "manual";
    internal const string PlanningSuggestion = "planning_suggestion";
    internal const string Replenishment = "replenishment";
    internal const string PurchaseRequisition = "purchase_requisition";
    internal const string SupplierQuotation = "supplier_quotation";
}

internal static class ProcurementPriceSources
{
    internal const string Supplier = "supplier";
    internal const string ItemDefault = "item_default";
    internal const string Manual = "manual";
}

internal static class ProcurementRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The procurement module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static string CorrelationId(HttpContext? context) =>
        context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");

    internal static SessionIdentity Session(ClaimsPrincipal principal) => principal.Session();
}

internal static class ProcurementRequest
{
    private static readonly JsonSerializerOptions FingerprintOptions = new(JsonSerializerDefaults.Web);

    internal static Guid DeterministicId(Guid tenantId, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}:{key}")).AsSpan(0, 16));

    internal static string RequestFingerprint(object payload) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, FingerprintOptions))))
            .ToLowerInvariant();

    internal static string? OptionalIdempotencyKey(HttpRequest request)
    {
        var key = request.Headers["Idempotency-Key"].ToString().Trim();

        if (key.Length == 0)
        {
            return null;
        }

        if (key.Length > Limits.IdempotencyKeyMaxLength)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"Idempotency-Key may not exceed {Limits.IdempotencyKeyMaxLength} characters.",
                new Dictionary<string, string> { ["Idempotency-Key"] = $"At most {Limits.IdempotencyKeyMaxLength} characters." });
        }

        return key;
    }

    internal static async Task<IdempotencyKey?> FindIdempotencyAsync(
        ProcurementDbContext database,
        Guid tenantId,
        string operation,
        string key,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var existing = await database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == operation && x.Key == key,
                cancellationToken);

        if (existing is null)
        {
            return null;
        }

        EnsureIdempotencyFingerprint(existing, fingerprint);
        return existing;
    }

    internal static void EnsureIdempotencyFingerprint(IdempotencyKey existing, string fingerprint)
    {
        var stored = existing.RequestFingerprint ?? "";

        if (stored.Length > 0 && !string.Equals(stored, fingerprint, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_IDEMPOTENCY_KEY_REUSED,
                "The Idempotency-Key was already used with a different request payload.",
                new Dictionary<string, string> { ["Idempotency-Key"] = "Already used." });
        }
    }

    internal static void AddIdempotencyKey(
        ProcurementDbContext database,
        Guid tenantId,
        string operation,
        string key,
        string fingerprint,
        Guid resourceId,
        DateTimeOffset now) =>
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = operation,
            Key = key,
            RequestFingerprint = fingerprint,
            ResourceId = resourceId,
            CreatedAt = now
        });
}

internal static class ProcurementScope
{
    internal static async Task<WarehouseSnapshot> EnsureWarehouseAsync(
        IWarehouseDirectory warehouses,
        Guid tenantId,
        Guid legalEntityId,
        Guid warehouseId,
        Guid? storageLocationId,
        CancellationToken cancellationToken)
    {
        var warehouse = await warehouses.Find(warehouseId, cancellationToken);

        if (warehouse is null || warehouse.TenantId != tenantId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No warehouse matches the identifier.",
                new Dictionary<string, string> { ["warehouseId"] = warehouseId.ToString() });
        }

        if (warehouse.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_WAREHOUSE_ENTITY_MISMATCH,
                "The warehouse belongs to another legal entity.",
                new Dictionary<string, string>
                {
                    ["warehouseId"] = warehouseId.ToString(),
                    ["legalEntityId"] = legalEntityId.ToString()
                });
        }

        if (!warehouse.IsActive)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The warehouse is inactive.",
                new Dictionary<string, string> { ["warehouseId"] = "Must be active." });
        }

        if (storageLocationId is { } locationId)
        {
            await EnsureLocationAsync(warehouses, warehouseId, locationId, cancellationToken);
        }

        return warehouse;
    }

    internal static async Task EnsureLocationAsync(
        IWarehouseDirectory warehouses,
        Guid warehouseId,
        Guid storageLocationId,
        CancellationToken cancellationToken)
    {
        var location = await warehouses.FindLocation(storageLocationId, cancellationToken);

        if (location is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No storage location matches the identifier.",
                new Dictionary<string, string> { ["storageLocationId"] = storageLocationId.ToString() });
        }

        if (location.WarehouseId != warehouseId)
        {
            throw new Rejection(
                RejectionCodes.INVENTORY_LOCATION_WAREHOUSE_MISMATCH,
                "The storage location belongs to another warehouse.",
                new Dictionary<string, string>
                {
                    ["storageLocationId"] = storageLocationId.ToString(),
                    ["warehouseId"] = warehouseId.ToString()
                });
        }

        if (!location.IsActive)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The storage location is inactive.",
                new Dictionary<string, string> { ["storageLocationId"] = "Must be active." });
        }
    }
}

internal static class ProcurementFormat
{

    internal static (decimal Value, string Uom) ParseQuantity(QuantityPayload? payload, string field)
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
                RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                "A quantity must be greater than zero.",
                new Dictionary<string, string> { [$"{field}.value"] = "Greater than zero." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (Amounts.RoundQuantity(value), uom);
    }

    internal static (decimal Value, string Uom) ParseNonNegativeQuantity(QuantityPayload? payload, string field)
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

        if (value < 0)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_QUANTITY_INVALID,
                "A rejected quantity must not be negative.",
                new Dictionary<string, string> { [$"{field}.value"] = "Not negative." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        return (Amounts.RoundQuantity(value), uom);
    }

    internal static (decimal Amount, string Currency) ParseMoney(MoneyPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Amount)
            || !decimal.TryParse(payload.Amount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A money amount is required.",
                new Dictionary<string, string> { [$"{field}.amount"] = "A decimal amount is required." });
        }

        var currency = payload.Currency?.Trim().ToUpperInvariant() ?? "";

        if (currency.Length != 3)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A three-letter currency code is required.",
                new Dictionary<string, string> { [$"{field}.currency"] = "An ISO 4217 code." });
        }

        if (amount < 0)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_PRICE_INVALID,
                "A money amount may not be negative.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Not negative." });
        }

        return (Amounts.RoundMoney(amount), currency);
    }

    internal static void EnsureCurrency(decimal amount, string currency, string expectedCurrency, string field)
    {
        if (!string.Equals(currency, expectedCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"The amount in {currency} cannot be used in a document whose currency is {expectedCurrency}.",
                new Dictionary<string, string> { [field] = expectedCurrency });
        }
    }

    internal static decimal ConvertedUnitPrice(decimal sourceQuantity, decimal targetQuantity, decimal unitPrice) =>
        sourceQuantity == targetQuantity
            ? Amounts.RoundMoney(unitPrice)
            : Amounts.RoundMoney(unitPrice * sourceQuantity / targetQuantity);

    internal static void EnsureBaseCurrency(string currency, LegalEntitySnapshot entity)
    {
        if (!string.Equals(currency, entity.BaseCurrency, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"The legal entity posts in {entity.BaseCurrency}.",
                new Dictionary<string, string> { ["currency"] = entity.BaseCurrency });
        }
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.PROCUREMENT_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }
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

    internal static void EnsureIntercompanyLink(
        BusinessPartnerSnapshot supplier,
        Guid counterpartLegalEntityId,
        Guid legalEntityId)
    {
        if (counterpartLegalEntityId == legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "An intercompany counterpart is another legal entity.",
                new Dictionary<string, string> { ["counterpartLegalEntityId"] = "Must differ from the order legal entity." });
        }

        if (supplier.LegalEntityId != counterpartLegalEntityId)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The supplier is not linked to the counterpart legal entity.",
                new Dictionary<string, string> { ["counterpartLegalEntityId"] = "The supplier partner must represent this legal entity." });
        }
    }

    internal static async Task<BusinessPartnerSnapshot> EnsureSupplierAsync(
        IBusinessPartnerDirectory partners,
        Guid tenantId,
        Guid supplierId,
        CancellationToken cancellationToken)
    {
        var partner = await partners.Get(tenantId, supplierId, cancellationToken);

        if (!partner.IsSupplier || !partner.IsActive)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_SUPPLIER_REQUIRED,
                $"The business partner {partner.Code} is not an active supplier.",
                new Dictionary<string, string> { ["supplierId"] = supplierId.ToString() });
        }

        return partner;
    }

    internal static async Task<PurchasableCatalog> LoadPurchasableAsync(
        IItemCatalog items,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<Guid> itemIds,
        CancellationToken cancellationToken)
    {
        var ids = itemIds.Distinct().ToArray();
        IReadOnlyList<ItemCompanySettings> settings;

        try
        {
            settings = await items.GetCompanySettingsMany(tenantId, ids, legalEntityId, cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_ITEM_SETTINGS_MISSING,
                rejection.Message,
                rejection.Fields);
        }

        var snapshots = await items.GetMany(tenantId, ids, cancellationToken);

        return new PurchasableCatalog(
            tenantId,
            snapshots.ToDictionary(x => x.ItemId),
            settings.ToDictionary(x => x.ItemId));
    }

    internal sealed class PurchasableCatalog(
        Guid tenantId,
        IReadOnlyDictionary<Guid, ItemSnapshot> items,
        IReadOnlyDictionary<Guid, ItemCompanySettings> settings)
    {
        internal (ItemSnapshot Item, ItemCompanySettings Settings) Ensure(Guid itemId)
        {
            if (!items.TryGetValue(itemId, out var item))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_ITEM_SETTINGS_MISSING,
                    "The item does not exist in the procurement catalog.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }

            if (!settings.TryGetValue(itemId, out var companySettings))
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_ITEM_SETTINGS_MISSING,
                    $"The item {item.Code} has no company settings for the legal entity.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }

            if (!item.IsActive)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_ITEM_INACTIVE,
                    $"The item {item.Code} is inactive.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }

            if (!companySettings.Purchasable)
            {
                throw new Rejection(
                    RejectionCodes.PROCUREMENT_ITEM_NOT_PURCHASABLE,
                    $"The item {item.Code} is not purchasable for the legal entity.",
                    new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
            }

            return (item, companySettings);
        }

        internal async Task<(ItemSnapshot Item, ItemCompanySettings Settings, SerialQuantity Quantity)> EnsureAsync(
            IUomConverter? converter,
            Guid itemId,
            decimal quantity,
            string uom,
            CancellationToken cancellationToken)
        {
            var (item, companySettings) = Ensure(itemId);
            var value = await BaseQuantityAsync(converter, tenantId, item, quantity, uom, cancellationToken);
            return (item, companySettings, new SerialQuantity(value, item.BaseUom));
        }
    }

    internal static Task<decimal> BaseQuantityAsync(
        IUomConverter? converter,
        Guid tenantId,
        ItemSnapshot item,
        decimal quantity,
        string? uom,
        CancellationToken cancellationToken) =>
        QuantityConversion.ToBaseAsync(
            tenantId,
            converter,
            item,
            quantity,
            uom,
            RejectionCodes.PROCUREMENT_UOM_MISMATCH,
            cancellationToken);

    internal static async Task<decimal> FromBaseAsync(
        IUomConverter? converter,
        Guid tenantId,
        ItemSnapshot item,
        decimal baseQuantity,
        string targetUom,
        CancellationToken cancellationToken)
    {
        var target = targetUom.Trim();

        if (string.Equals(target, item.BaseUom, StringComparison.OrdinalIgnoreCase))
        {
            return Amounts.RoundQuantity(baseQuantity);
        }

        if (converter is null)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_UOM_MISMATCH,
                $"The quantity is expressed in {item.BaseUom} but the target unit is {target}.",
                new Dictionary<string, string> { ["uom"] = target });
        }

        return Amounts.RoundQuantity(await converter.Convert(
            tenantId,
            baseQuantity,
            item.BaseUom,
            target,
            item.ItemId,
            cancellationToken));
    }
}

internal static class ProcurementPricing
{
    internal static async Task<ResolvedPrice> ResolvePurchaseAsync(
        IPriceResolver resolver,
        PriceQuery query,
        CancellationToken cancellationToken)
    {
        try
        {
            return await resolver.ResolvePurchase(query, cancellationToken);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.MASTERDATA_ITEM_SETTINGS_MISSING)
        {
            throw new Rejection(
                RejectionCodes.PROCUREMENT_ITEM_SETTINGS_MISSING,
                rejection.Message,
                rejection.Fields);
        }
    }
}

internal readonly record struct SerialQuantity(decimal Value, string Uom);

internal static class ProcurementTolerances
{
    internal static decimal EnsurePriceTolerance(decimal value)
    {
        if (value < 0 || Amounts.RoundMoney(value) != value)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The price tolerance must be a non-negative amount with at most four decimal places.",
                new Dictionary<string, string> { ["priceTolerance"] = value.ToString(CultureInfo.InvariantCulture) });
        }

        return Amounts.RoundMoney(value);
    }

    internal static decimal EnsureQuantityTolerance(decimal value)
    {
        if (value < 0 || Amounts.RoundQuantity(value) != value)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The quantity tolerance must be a non-negative quantity with at most six decimal places.",
                new Dictionary<string, string> { ["quantityTolerance"] = value.ToString(CultureInfo.InvariantCulture) });
        }

        return Amounts.RoundQuantity(value);
    }

    internal static decimal EnsureOverReceiptTolerancePercent(decimal value)
    {
        if (value < 0 || value > 100 || Amounts.RoundMoney(value) != value)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "The over-receipt tolerance must be a percentage from 0 to 100 with at most four decimal places.",
                new Dictionary<string, string> { ["overReceiptTolerancePercent"] = value.ToString(CultureInfo.InvariantCulture) });
        }

        return Amounts.RoundMoney(value);
    }

    internal static decimal OverReceiptAllowance(decimal orderedQuantity, decimal tolerancePercent) =>
        Amounts.RoundQuantity(Amounts.RoundQuantity(orderedQuantity) * Amounts.RoundMoney(tolerancePercent) / 100m);
}
