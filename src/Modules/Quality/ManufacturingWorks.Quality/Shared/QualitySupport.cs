using ManufacturingWorks.Contracts;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ManufacturingWorks.Quality;

internal static class QualityPermissions
{
    internal const string Read = "quality.read";
    internal const string PlanManage = "quality.plan.manage";
    internal const string InspectionRecord = "quality.inspection.record";
    internal const string NonconformanceRecord = "quality.nonconformance.record";
    internal const string DispositionDecide = "quality.disposition.decide";
    internal const string CapaManage = "quality.capa.manage";
    internal const string HistoryRead = "quality.history.read";
    internal const string EquipmentManage = "quality.equipment.manage";
    internal const string CertificateIssue = "quality.certificate.issue";
}

internal static class QualitySourceTypes
{
    internal const string GoodsReceipt = "goods_receipt";
    internal const string ProductionOutput = "production_output";
    internal const string SalesReturn = "sales_return";

    internal static readonly string[] All =
    [
        GoodsReceipt,
        ProductionOutput,
        SalesReturn,
    ];

    internal static string EnsureKnown(string? sourceType, string code)
    {
        var normalized = (sourceType ?? "").Trim().ToLowerInvariant();

        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                code,
                "The source type must be goods_receipt, production_output, or sales_return.",
                new Dictionary<string, string> { ["sourceType"] = normalized });
        }

        return normalized;
    }

    internal static string FromContract(InspectionSourceType sourceType) => sourceType switch
    {
        InspectionSourceType.GoodsReceipt => GoodsReceipt,
        InspectionSourceType.ProductionOutput => ProductionOutput,
        InspectionSourceType.SalesReturn => SalesReturn,
        _ => throw new Rejection(RejectionCodes.QUALITY_SOURCE_INVALID, "The source type is not supported."),
    };

    internal static InspectionSourceType ToContract(string sourceType) => sourceType switch
    {
        GoodsReceipt => InspectionSourceType.GoodsReceipt,
        ProductionOutput => InspectionSourceType.ProductionOutput,
        SalesReturn => InspectionSourceType.SalesReturn,
        _ => throw new Rejection(RejectionCodes.QUALITY_SOURCE_INVALID, "The source type is not supported."),
    };
}

internal static class QualityCharacteristicTypes
{
    internal const string Numeric = "numeric";
    internal const string Attribute = "attribute";
    internal const string Visual = "visual";

    internal static bool IsNumeric(string characteristicType) =>
        string.Equals(characteristicType, Numeric, StringComparison.OrdinalIgnoreCase);

    internal static string Ensure(string? value, string field)
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (normalized.Length == 0)
        {
            return Numeric;
        }

        if (normalized is not (Numeric or Attribute or Visual))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                "A characteristic type must be numeric, attribute, or visual.",
                new Dictionary<string, string> { [$"{field}.characteristicType"] = "numeric, attribute, or visual." });
        }

        return normalized;
    }
}

internal static class QualityStatuses
{
    internal const string PlanActive = "active";
    internal const string PlanInactive = "inactive";
    internal const string InspectionPending = "pending";
    internal const string InspectionInProgress = "in_progress";
    internal const string InspectionPassed = "passed";
    internal const string InspectionFailed = "failed";
    internal const string NonconformanceOpen = "open";
    internal const string NonconformanceClosed = "closed";
    internal const string CorrectiveActionOpen = "open";
    internal const string CorrectiveActionClosed = "closed";
}

internal static class QualityNonconformanceSeverities
{
    internal const string Minor = "minor";
    internal const string Major = "major";
    internal const string Critical = "critical";

    internal static readonly string[] All =
    [
        Minor,
        Major,
        Critical,
    ];

    internal static string Ensure(string? value, string field = "severity")
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (normalized.Length == 0)
        {
            return Major;
        }

        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Severity must be minor, major, or critical.",
                new Dictionary<string, string> { [field] = "minor, major, or critical." });
        }

        return normalized;
    }
}

internal static class QualityNonconformanceSourceTypes
{
    internal const string Incoming = "incoming";
    internal const string InProcess = "in_process";
    internal const string Final = "final";
    internal const string Customer = "customer";
    internal const string Audit = "audit";
    internal const string Other = "other";

    internal static readonly string[] All =
    [
        Incoming,
        InProcess,
        Final,
        Customer,
        Audit,
        Other,
    ];

    internal static string Ensure(string? value, string field = "sourceType")
    {
        var normalized = (value ?? "").Trim().ToLowerInvariant();

        if (normalized.Length == 0)
        {
            return Other;
        }

        if (!All.Contains(normalized, StringComparer.Ordinal))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Source type must be incoming, in_process, final, customer, audit, or other.",
                new Dictionary<string, string> { [field] = "incoming, in_process, final, customer, audit, or other." });
        }

        return normalized;
    }
}

internal static class QualityDecisions
{
    internal const string Accept = "accept";
    internal const string Reject = "reject";
    internal const string Rework = "rework";
    internal const string ReturnToSupplier = "return_to_supplier";
    internal const string Scrap = "scrap";
    internal const string ReverseRelease = "reverse_release";

    internal static readonly string[] All =
    [
        Accept,
        Reject,
        Rework,
        ReturnToSupplier,
        Scrap,
    ];
}

internal static class QualityNumbers
{
    internal const string Module = "Quality";
    internal const string InspectionPlan = "inspection_plan";
    internal const string Inspection = "inspection";
    internal const string Nonconformance = "nonconformance";
    internal const string CorrectiveAction = "corrective_action";
    internal const string CertificateOfAnalysis = "certificate_of_analysis";
}

internal static class QualityRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection(RejectionCodes.PLATFORM_TENANT_CONTEXT_MISSING, "The quality module requires an active request.");

        return context.User.Session();
    }

    internal static string CorrelationId(HttpContext? context) =>
        context?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class QualityRequest
{
    private static readonly JsonSerializerOptions FingerprintOptions = new(JsonSerializerDefaults.Web);

    internal static string DeterministicKey(Guid tenantId, Guid nonconformanceId, string idempotencyKey)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey));
        return $"quality:disposition:{tenantId:N}:{nonconformanceId:N}:{Convert.ToHexString(digest.AsSpan(0, 12))}";
    }

    internal static string Fingerprint(object? payload)
    {
        var json = JsonSerializer.Serialize(payload, FingerprintOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    internal static int ReadVersion(HttpRequest request)
    {
        var raw = request.Headers.IfMatch.ToString().Trim().Trim('"');

        if (!int.TryParse(raw, out var version))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_PRECONDITION_REQUIRED,
                "If-Match is required and must carry the current version.");
        }

        return version;
    }
}

internal static class QualityFormat
{

    internal static string Plain(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    internal static (decimal Value, string Uom) ParsePositiveQuantity(QuantityPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Value)
            || !decimal.TryParse(payload.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            || value <= 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "A positive quantity is required.",
                new Dictionary<string, string> { [$"{field}.value"] = "A positive decimal quantity is required." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        var rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);

        if (rounded <= 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "A quantity must be at least 0.000001.",
                new Dictionary<string, string> { [$"{field}.value"] = "At least 0.000001." });
        }

        return (rounded, uom);
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection(RejectionCodes.QUALITY_LEGAL_ENTITY_INACTIVE, "The legal entity is inactive.");
        }
    }
}

internal sealed record PreparedCharacteristic(
    int LineNumber,
    string Code,
    string Uom,
    string CharacteristicType,
    decimal? LowerLimit,
    decimal? UpperLimit,
    int Precision);

internal static class QualityQuantity
{
    internal static async Task<decimal> ConvertAsync(
        IUomConverter? converter,
        Guid tenantId,
        Guid itemId,
        decimal value,
        string fromUom,
        string toUom,
        CancellationToken cancellationToken)
    {
        if (string.Equals(fromUom, toUom, StringComparison.OrdinalIgnoreCase))
        {
            return Math.Round(value, 6, MidpointRounding.AwayFromZero);
        }

        if (converter is null)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                $"The quantity is expressed in {fromUom} but {toUom} is required.",
                new Dictionary<string, string> { ["quantity.uom"] = toUom });
        }

        var converted = await converter.Convert(tenantId, value, fromUom, toUom, itemId, cancellationToken);
        return Math.Round(converted, 6, MidpointRounding.AwayFromZero);
    }
}

internal static class QualityLots
{
    internal static async Task EnsureOwnedAsync(
        IStockAvailabilityReader availability,
        Guid legalEntityId,
        Guid itemId,
        Guid lotId,
        string field,
        CancellationToken cancellationToken)
    {
        var rows = await availability.Get(
            new StockAvailabilityQuery(legalEntityId, itemId, LotId: lotId),
            cancellationToken);

        if (rows.Count == 0 || rows.Any(x => x.LotId != lotId))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "The lot is not recorded for this item and legal entity.",
                new Dictionary<string, string> { [field] = lotId.ToString() });
        }
    }

    internal static async Task EnsureStockQuantityAsync(
        ILotContextReader lotContexts,
        IUomConverter? converter,
        Guid tenantId,
        Guid legalEntityId,
        Guid itemId,
        Guid lotId,
        decimal quantity,
        string uom,
        string field,
        CancellationToken cancellationToken)
    {
        var context = await lotContexts.GetLotContext(lotId, legalEntityId, cancellationToken);

        if (context is null
            || context.ItemId != itemId
            || context.LegalEntityId != legalEntityId)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "The lot is not recorded for this item and legal entity.",
                new Dictionary<string, string> { [field] = lotId.ToString() });
        }

        var baseQuantity = await QualityQuantity.ConvertAsync(
            converter,
            tenantId,
            itemId,
            quantity,
            uom,
            context.Uom,
            cancellationToken);

        var onHand = Math.Round(context.OnHand, 6, MidpointRounding.AwayFromZero);

        if (baseQuantity > onHand)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_SOURCE_INVALID,
                "The lot does not hold enough stock for the inspected quantity.",
                new Dictionary<string, string>
                {
                    [field] = lotId.ToString(),
                    ["quantity"] = $"{QualityFormat.Plain(onHand)} {context.Uom}",
                });
        }
    }
}

internal sealed record PreparedRevision(
    string SamplingRule,
    int? SampleSize,
    IReadOnlyList<PreparedCharacteristic> Characteristics);

internal static class InspectionPlanRules
{
    internal static PreparedRevision Prepare(
        string? samplingRule,
        int? sampleSize,
        IReadOnlyList<CreateInspectionCharacteristic>? characteristics)
    {
        var sampling = Format.Text(samplingRule, "samplingRule", 128, true, "QUALITY_PLAN_SAMPLING_REQUIRED");

        if (sampleSize is < 1 or > 10000)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_SAMPLE_SIZE_INVALID,
                "Sample size must be between 1 and 10000 when supplied.",
                new Dictionary<string, string> { ["sampleSize"] = "1 to 10000." });
        }

        if (characteristics is null || characteristics.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                "An inspection plan requires at least one characteristic.",
                new Dictionary<string, string> { ["characteristics"] = "At least one characteristic is required." });
        }

        var prepared = new List<PreparedCharacteristic>(characteristics.Count);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < characteristics.Count; index++)
        {
            var payload = characteristics[index];
            var field = $"characteristics[{index}]";
            var code = Format.Text(payload.Code, $"{field}.code", 32, true, "QUALITY_PLAN_CHARACTERISTIC_REQUIRED").ToUpperInvariant();
            var characteristicType = QualityCharacteristicTypes.Ensure(payload.CharacteristicType, field);

            if (!codes.Add(code))
            {
                throw new Rejection(
                    RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                    "Characteristic codes must be unique within a revision.",
                    new Dictionary<string, string> { [$"{field}.code"] = "Duplicate code." });
            }

            string uom;
            decimal? lower = null;
            decimal? upper = null;
            var precision = payload.Precision;

            if (!QualityCharacteristicTypes.IsNumeric(characteristicType))
            {
                uom = (payload.Uom ?? "").Trim();

                if (uom.Length > 16)
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                        "A unit of measure may not exceed 16 characters.",
                        new Dictionary<string, string> { [$"{field}.uom"] = "At most 16 characters." });
                }

                if (!string.IsNullOrWhiteSpace(payload.LowerLimit) || !string.IsNullOrWhiteSpace(payload.UpperLimit))
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                        "A visual or attribute characteristic does not take numeric limits.",
                        new Dictionary<string, string>
                        {
                            [$"{field}.lowerLimit"] = "Omit for visual or attribute characteristics.",
                            [$"{field}.upperLimit"] = "Omit for visual or attribute characteristics.",
                        });
                }

                precision = 0;
            }
            else
            {
                uom = Format.Text(payload.Uom, $"{field}.uom", 16, true, "QUALITY_PLAN_CHARACTERISTIC_REQUIRED");

                if (!decimal.TryParse(payload.LowerLimit, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedLower)
                    || !decimal.TryParse(payload.UpperLimit, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedUpper))
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                        "A numeric characteristic requires numeric lower and upper limits.",
                        new Dictionary<string, string> { [$"{field}.lowerLimit"] = "Numeric.", [$"{field}.upperLimit"] = "Numeric." });
                }

                if (parsedLower > parsedUpper)
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                        "The lower limit may not exceed the upper limit.",
                        new Dictionary<string, string> { [$"{field}.lowerLimit"] = "At most the upper limit." });
                }

                if (payload.Precision is < 0 or > 6)
                {
                    throw new Rejection(
                        RejectionCodes.QUALITY_MEASUREMENT_INVALID,
                        "Characteristic precision must be between 0 and 6 decimal places.",
                        new Dictionary<string, string> { [$"{field}.precision"] = "0 to 6." });
                }

                lower = Math.Round(parsedLower, 6, MidpointRounding.AwayFromZero);
                upper = Math.Round(parsedUpper, 6, MidpointRounding.AwayFromZero);
            }

            prepared.Add(new PreparedCharacteristic(
                index + 1,
                code,
                uom,
                characteristicType,
                lower,
                upper,
                precision));
        }

        return new PreparedRevision(sampling, sampleSize, prepared);
    }
}

internal static class QualityMeasurement
{
    internal static int DecimalPlaces(string raw)
    {
        var text = raw.Trim();
        var separator = text.IndexOf('.');

        if (separator < 0)
        {
            return 0;
        }

        var end = text.Length;

        while (end > separator + 1 && text[end - 1] == '0')
        {
            end--;
        }

        return end - separator - 1;
    }

    internal static bool Passes(decimal value, decimal lower, decimal upper) => value >= lower && value <= upper;
}

internal static class QualityStockTransitions
{
    internal const string QualityHold = "quality_hold";
    internal const string Available = "available";
    internal const string Blocked = "blocked";
    internal const string Scrap = "scrap";

    internal static string TargetFor(string decision) => decision switch
    {
        QualityDecisions.Accept => Available,
        QualityDecisions.Reject => Blocked,
        QualityDecisions.Rework => Blocked,
        QualityDecisions.ReturnToSupplier => Blocked,
        QualityDecisions.Scrap => Scrap,
        _ => throw new Rejection(
            RejectionCodes.QUALITY_DISPOSITION_INVALID,
            "A disposition is accept, reject, rework, return_to_supplier, or scrap.",
            new Dictionary<string, string> { ["decision"] = decision }),
    };

    internal static string EnsureTarget(string? targetStatus)
    {
        var normalized = (targetStatus ?? "").Trim().ToLowerInvariant();

        if (normalized is not (Available or Blocked or Scrap))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_INVALID,
                "The target stock status must be available, blocked, or scrap.",
                new Dictionary<string, string> { ["appliesToStockStatus"] = normalized });
        }

        EnsureAllowed(QualityHold, normalized);
        return normalized;
    }

    internal static void EnsureAllowed(string from, string to)
    {
        var allowed = (from, to) switch
        {
            (QualityHold, Available) => true,
            (QualityHold, Blocked) => true,
            (QualityHold, Scrap) => true,
            _ => false,
        };

        if (!allowed)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_DISPOSITION_TRANSITION_INVALID,
                $"The transition from {from} to {to} is not permitted.",
                new Dictionary<string, string> { ["from"] = from, ["to"] = to });
        }
    }
}

