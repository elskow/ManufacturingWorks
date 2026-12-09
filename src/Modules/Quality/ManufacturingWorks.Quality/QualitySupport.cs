using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Quality;

internal static class QualityPermissions
{
    internal const string Read = "quality.read";
    internal const string PlanManage = "quality.plan.manage";
    internal const string Inspect = "quality.inspect";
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
        _ => throw new Rejection("QUALITY_SOURCE_INVALID", "The source type is not supported."),
    };
}

internal static class QualityStatuses
{
    internal const string PlanActive = "active";
    internal const string InspectionPending = "pending";
    internal const string InspectionInProgress = "in_progress";
    internal const string InspectionPassed = "passed";
    internal const string InspectionFailed = "failed";
    internal const string NonconformanceOpen = "open";
    internal const string NonconformanceClosed = "closed";
    internal const string CorrectiveActionOpen = "open";
    internal const string CorrectiveActionClosed = "closed";
}

internal static class QualityDecisions
{
    internal const string Accept = "accept";
    internal const string Reject = "reject";
    internal const string Rework = "rework";
    internal const string ReturnToSupplier = "return_to_supplier";
    internal const string Scrap = "scrap";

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
}

internal static class QualityRequestContext
{
    internal static SessionIdentity Session(IHttpContextAccessor accessor)
    {
        var context = accessor.HttpContext
            ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "The quality module requires an active request.");

        return context.User.Session();
    }

    internal static string CorrelationId(IHttpContextAccessor accessor) =>
        accessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}

internal static class QualityRequest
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

    internal static string DeterministicKey(Guid tenantId, Guid nonconformanceId, string idempotencyKey)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey));
        return $"quality:disposition:{tenantId:N}:{nonconformanceId:N}:{Convert.ToHexString(digest.AsSpan(0, 12))}";
    }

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

internal static class QualityFormat
{
    internal static QuantityView Quantity(decimal value, string uom) =>
        new(value.ToString("0.000000", CultureInfo.InvariantCulture), uom);

    internal static string Plain(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    internal static void EnsureIdentifier(Guid value, string field)
    {
        if (value == Guid.Empty)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }
    }

    internal static string Text(string? value, string field, int maxLength, bool required, string code)
    {
        var normalized = (value ?? "").Trim();

        if (normalized.Length == 0 && required)
        {
            throw new Rejection(
                code,
                $"{field} is required.",
                new Dictionary<string, string> { [field] = "Required." });
        }

        if (normalized.Length > maxLength)
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                $"{field} may not exceed {maxLength} characters.",
                new Dictionary<string, string> { [field] = $"At most {maxLength} characters." });
        }

        return normalized;
    }

    internal static (decimal Value, string Uom) ParsePositiveQuantity(QuantityPayload? payload, string field)
    {
        if (payload is null
            || string.IsNullOrWhiteSpace(payload.Value)
            || !decimal.TryParse(payload.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            || value <= 0)
        {
            throw new Rejection(
                "QUALITY_QUANTITY_INVALID",
                "A positive quantity is required.",
                new Dictionary<string, string> { [$"{field}.value"] = "A positive decimal quantity is required." });
        }

        var uom = payload.Uom?.Trim() ?? "";

        if (uom.Length is 0 or > 16)
        {
            throw new Rejection(
                "QUALITY_QUANTITY_INVALID",
                "A unit of measure is required and may not exceed 16 characters.",
                new Dictionary<string, string> { [$"{field}.uom"] = "Required, at most 16 characters." });
        }

        var rounded = Math.Round(value, 6, MidpointRounding.AwayFromZero);

        if (rounded <= 0)
        {
            throw new Rejection(
                "QUALITY_QUANTITY_INVALID",
                "A quantity must be at least 0.000001.",
                new Dictionary<string, string> { [$"{field}.value"] = "At least 0.000001." });
        }

        return (rounded, uom);
    }

    internal static (decimal? Value, string Uom) ParseOptionalQuantity(QuantityPayload? payload, string baseUom, string field)
    {
        if (payload is null || string.IsNullOrWhiteSpace(payload.Value))
        {
            return (null, baseUom);
        }

        return ParsePositiveQuantity(payload, field);
    }

    internal static void EnsureActive(LegalEntitySnapshot entity)
    {
        if (!entity.IsActive)
        {
            throw new Rejection("QUALITY_LEGAL_ENTITY_INACTIVE", "The legal entity is inactive.");
        }
    }
}

internal sealed record PreparedCharacteristic(
    int LineNumber,
    string Code,
    string Uom,
    decimal LowerLimit,
    decimal UpperLimit,
    int Precision);

internal sealed record PreparedRevision(string SamplingRule, IReadOnlyList<PreparedCharacteristic> Characteristics);

internal static class InspectionPlanRules
{
    internal static PreparedRevision Prepare(string? samplingRule, IReadOnlyList<CreateInspectionCharacteristic>? characteristics)
    {
        var sampling = QualityFormat.Text(samplingRule, "samplingRule", 128, true, "QUALITY_PLAN_SAMPLING_REQUIRED");

        if (characteristics is null || characteristics.Count == 0)
        {
            throw new Rejection(
                "QUALITY_PLAN_CHARACTERISTIC_REQUIRED",
                "An inspection plan requires at least one characteristic.",
                new Dictionary<string, string> { ["characteristics"] = "At least one characteristic is required." });
        }

        var prepared = new List<PreparedCharacteristic>(characteristics.Count);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < characteristics.Count; index++)
        {
            var payload = characteristics[index];
            var field = $"characteristics[{index}]";
            var code = QualityFormat.Text(payload.Code, $"{field}.code", 32, true, "QUALITY_PLAN_CHARACTERISTIC_REQUIRED").ToUpperInvariant();
            var uom = QualityFormat.Text(payload.Uom, $"{field}.uom", 16, true, "QUALITY_PLAN_CHARACTERISTIC_REQUIRED");

            if (!codes.Add(code))
            {
                throw new Rejection(
                    "QUALITY_PLAN_CHARACTERISTIC_REQUIRED",
                    "Characteristic codes must be unique within a revision.",
                    new Dictionary<string, string> { [$"{field}.code"] = "Duplicate code." });
            }

            if (!decimal.TryParse(payload.LowerLimit, NumberStyles.Number, CultureInfo.InvariantCulture, out var lower)
                || !decimal.TryParse(payload.UpperLimit, NumberStyles.Number, CultureInfo.InvariantCulture, out var upper))
            {
                throw new Rejection(
                    "QUALITY_PLAN_CHARACTERISTIC_REQUIRED",
                    "A characteristic requires numeric lower and upper limits.",
                    new Dictionary<string, string> { [$"{field}.lowerLimit"] = "Numeric.", [$"{field}.upperLimit"] = "Numeric." });
            }

            if (lower > upper)
            {
                throw new Rejection(
                    "QUALITY_PLAN_CHARACTERISTIC_REQUIRED",
                    "The lower limit may not exceed the upper limit.",
                    new Dictionary<string, string> { [$"{field}.lowerLimit"] = "At most the upper limit." });
            }

            if (payload.Precision is < 0 or > 6)
            {
                throw new Rejection(
                    "QUALITY_MEASUREMENT_INVALID",
                    "Characteristic precision must be between 0 and 6 decimal places.",
                    new Dictionary<string, string> { [$"{field}.precision"] = "0 to 6." });
            }

            prepared.Add(new PreparedCharacteristic(
                index + 1,
                code,
                uom,
                Math.Round(lower, 6, MidpointRounding.AwayFromZero),
                Math.Round(upper, 6, MidpointRounding.AwayFromZero),
                payload.Precision));
        }

        return new PreparedRevision(sampling, prepared);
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
            "QUALITY_DISPOSITION_INVALID",
            "A disposition is accept, reject, rework, return_to_supplier, or scrap.",
            new Dictionary<string, string> { ["decision"] = decision }),
    };

    internal static string EnsureTarget(string? targetStatus)
    {
        var normalized = (targetStatus ?? "").Trim().ToLowerInvariant();

        if (normalized is not (Available or Blocked or Scrap))
        {
            throw new Rejection(
                "QUALITY_DISPOSITION_INVALID",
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
                "QUALITY_DISPOSITION_TRANSITION_INVALID",
                $"The transition from {from} to {to} is not permitted.",
                new Dictionary<string, string> { ["from"] = from, ["to"] = to });
        }
    }
}

internal static class QualityAudit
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

internal static class QualityErrors
{
    internal static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: "23505" };
}

internal static class QualityPaging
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
