using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Manufacturing;

internal static class ManufacturingPermissions
{
    internal const string Read = "manufacturing.read";
    internal const string BomManage = "manufacturing.bom.manage";
    internal const string FormulaManage = "manufacturing.formula.manage";
    internal const string RoutingManage = "manufacturing.routing.manage";

    internal static string DefinitionPermissionFor(string productionModel) =>
        string.Equals(productionModel, ProductionModels.Process, StringComparison.Ordinal)
            ? FormulaManage
            : BomManage;

    internal const string OrderManage = "manufacturing.order.manage";
    internal const string OrderCreate = "manufacturing.order.create";
    internal const string OrderRelease = "manufacturing.order.release";
    internal const string OrderApprove = "manufacturing.order.approve";
    internal const string OrderComplete = "manufacturing.order.complete";
    internal const string OrderClose = "manufacturing.order.close";
    internal const string OrderCancel = "manufacturing.order.cancel";
    internal const string PlanningRun = "manufacturing.planning.run";
    internal const string MaterialRequest = "manufacturing.material.request";

    internal const string ConsumptionRecord = "manufacturing.consumption.record";
    internal const string ConsumptionOverride = "manufacturing.consumption.override";
    internal const string OperationOverride = "manufacturing.operation.override";
    internal const string ProgressRecord = "manufacturing.progress.record";
}

internal static class ManufacturingRejectionCodes
{
    internal const string RevisionNotEffective = "MANUFACTURING_REVISION_NOT_EFFECTIVE";
    internal const string OperationSequenceInvalid = "MANUFACTURING_OPERATION_SEQUENCE_INVALID";
    internal const string OperationsIncomplete = "MANUFACTURING_OPERATIONS_INCOMPLETE";
}

internal static class RevisionEffectivity
{
    internal static bool IsEffective(ProductionDefinitionRevision revision, DateOnly date) =>
        revision.EffectiveFrom <= date
        && (revision.EffectiveTo is null || revision.EffectiveTo >= date);

    internal static void AddFailure(
        IDictionary<string, string> fields,
        string field,
        ProductionDefinitionRevision revision,
        DateOnly date)
    {
        if (IsEffective(revision, date))
        {
            return;
        }

        var from = revision.EffectiveFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = revision.EffectiveTo is { } end
            ? end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : "open";
        fields[field] = $"Revision {revision.RevisionCode} is effective {from} to {to}, not on {date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.";
    }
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

internal static class ProductionAllocations
{
    internal static decimal Effective(decimal? allocationPercentage, string? outputType) =>
        allocationPercentage
        ?? (string.Equals(outputType, OutputTypes.CoProduct, StringComparison.Ordinal)
            || string.Equals(outputType, OutputTypes.ByProduct, StringComparison.Ordinal)
                ? 0m
                : 100m);

    internal static string Format(decimal value) =>
        value.ToString("0.000000", CultureInfo.InvariantCulture);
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

internal readonly record struct ProductionCost(decimal Labor, decimal Machine, decimal Overhead)
{
    internal decimal Total => Labor + Machine + Overhead;
}

internal static class ProductionCosts
{
    internal static ProductionCost Of(
        decimal? laborMinutes,
        decimal? laborRatePerHour,
        decimal? machineMinutes,
        decimal? machineRatePerHour,
        decimal? overheadPercentage)
    {
        var labor = (laborMinutes ?? 0m) / 60m * (laborRatePerHour ?? 0m);
        var machine = (machineMinutes ?? 0m) / 60m * (machineRatePerHour ?? 0m);
        var overhead = (overheadPercentage ?? 0m) / 100m * (labor + machine);

        return new ProductionCost(labor, machine, overhead);
    }

    internal static ProductionCost Of(ProductionReport report) =>
        Of(
            report.LaborMinutes,
            report.LaborRatePerHour,
            report.MachineMinutes,
            report.MachineRatePerHour,
            report.OverheadPercentage);

    internal static async Task<PostingResult?> PostWipAbsorptionAsync(
        IAccountingPosting accounting,
        ProductionOrder order,
        ProductionReport report,
        Guid actorUserId,
        string correlationId,
        DateOnly effectiveDate,
        CancellationToken cancellationToken)
    {
        var amount = Amounts.RoundMoney(Of(report).Total);

        if (amount <= 0m)
        {
            return null;
        }

        return await accounting.Post(
            new PostingRequest(
                $"manufacturing:wip-absorption:{report.Id}",
                order.TenantId,
                actorUserId,
                order.LegalEntityId,
                new DocumentReference("Manufacturing", "production_report", report.Id)
                {
                    DocumentNumber = report.ReportNumber ?? order.OrderNumber,
                    Version = 1
                },
                "manufacturing.wip_absorption",
                effectiveDate,
                order.Currency,
                [new PostingAmount("productionOrderId", amount)],
                CorrelationId: correlationId),
            cancellationToken);
    }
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

internal static class PlannedOrderStatuses
{
    internal const string Planned = "planned";
    internal const string Confirmed = "confirmed";
    internal const string Ignored = "ignored";
}

internal static class PurchaseSuggestionStatuses
{
    internal const string Pending = "pending";
    internal const string Completed = "completed";
    internal const string Failed = "failed";
    internal const string UnavailableCode = "PROCUREMENT_SUGGESTION_FAILED";
}

internal static class ManufacturingRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The manufacturing module requires an active request.");

        return context.User.Session();
    }

    internal static Guid TenantId(IHttpContextAccessor accessor) => Session(accessor).RequiredTenantId;

    internal static string CorrelationId(HttpContext? context) =>
        context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class ManufacturingRequest
{
    internal static Guid DeterministicId(Guid tenantId, string key) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes($"{tenantId:N}:{key}")).AsSpan(0, 16));
}

internal static class ManufacturingIdempotency
{
    private static readonly JsonSerializerOptions FingerprintJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    internal static string Fingerprint(object payload) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload, FingerprintJson)))
            .ToLowerInvariant();

    internal static Task<IdempotencyKey?> FindAsync(
        ManufacturingDbContext database,
        Guid tenantId,
        string operation,
        string key,
        CancellationToken cancellationToken) =>
        database.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Operation == operation && x.Key == key,
                cancellationToken);

    internal static void EnsureMatch(IdempotencyKey existing, string fingerprint)
    {
        if (!string.IsNullOrEmpty(existing.RequestFingerprint)
            && !string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_IDEMPOTENCY_KEY_REUSED,
                "The idempotency key is already bound to a different request.",
                "Idempotency-Key",
                "Reused with a different request.");
        }
    }

    internal static void Record(
        ManufacturingDbContext database,
        Guid tenantId,
        string operation,
        string key,
        Guid resourceId,
        DateTimeOffset now,
        string? fingerprint = null) =>
        database.IdempotencyKeys.Add(new IdempotencyKey
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            Operation = operation,
            Key = key,
            ResourceId = resourceId,
            RequestFingerprint = fingerprint ?? "",
            CreatedAt = now
        });
}

internal static class ManufacturingOutbox
{
    internal static Guid Publish(
        ManufacturingDbContext database,
        Guid tenantId,
        string eventType,
        Func<Guid, object> payload,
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
                payload(eventId),
                now,
                correlationId));

        return eventId;
    }
}

internal static class ManufacturingFormat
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
                RejectionCodes.MANUFACTURING_QUANTITY_INVALID,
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

    internal static decimal ParseNonNegativeQuantity(QuantityPayload? payload, string field, string expectedUom)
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
                RejectionCodes.MANUFACTURING_QUANTITY_INVALID,
                "A reported quantity may not be negative.",
                new Dictionary<string, string> { [$"{field}.value"] = "Not negative." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (!string.Equals(uom, expectedUom, StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_UOM_CONVERSION_MISSING,
                $"The reported quantity is expressed in {uom} but the order is in {expectedUom}.",
                new Dictionary<string, string> { [$"{field}.uom"] = expectedUom });
        }

        return Amounts.RoundQuantity(value);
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
                RejectionCodes.MANUFACTURING_RATE_INVALID,
                "A rate may not be negative.",
                new Dictionary<string, string> { [$"{field}.amount"] = "Not negative." });
        }

        return (Amounts.RoundRate(amount), currency);
    }

    internal static decimal ParsePercentage(string? value, string field, decimal minimum, decimal maximum)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A percentage is required.",
                new Dictionary<string, string> { [field] = "A decimal percentage is required." });
        }

        if (parsed < minimum || parsed > maximum)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                $"The percentage must lie between {minimum} and {maximum}.",
                new Dictionary<string, string> { [field] = $"{minimum:0.####} to {maximum:0.####}." });
        }

        return Amounts.RoundPercent(parsed);
    }

    internal static decimal? OptionalPercentage(string? value, string field, decimal minimum, decimal maximum) =>
        string.IsNullOrWhiteSpace(value) ? null : ParsePercentage(value, field, minimum, maximum);

    internal static decimal ParseRunTime(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A run time per unit is required.",
                new Dictionary<string, string> { [field] = "A decimal minute value is required." });
        }

        if (parsed < 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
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
                RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                $"The amount is in {currency} but the legal entity posts in {expectedCurrency}.",
                new Dictionary<string, string> { [field] = expectedCurrency });
        }
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.MANUFACTURING_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }
    }

}

internal static class ManufacturingItems
{
    internal static bool IsProductionItem(ItemSnapshot item) =>
        item.ItemType is "semi_finished" or "finished_good";

    internal static async Task<ItemSnapshot> EnsureItemAsync(
        IItemCatalog items,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var item = await items.Get(tenantId, itemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.MANUFACTURING_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = itemId.ToString() });
        }

        return item;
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
            RejectionCodes.MANUFACTURING_UOM_CONVERSION_MISSING,
            cancellationToken);
}


