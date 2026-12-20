using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal sealed record ReportEnvelope(
    Guid TenantId,
    IReadOnlyList<Guid> LegalEntityIds,
    string? Currency,
    DateOnly AsOf,
    string Source,
    int RowCount,
    string Freshness,
    DateOnly RetainedFrom);

internal sealed record ScopedEntity(LegalEntitySnapshot Entity, bool Forbidden);

internal sealed record ScopedEntities(IReadOnlyList<LegalEntitySnapshot> Entities, bool Forbidden);

internal static class ReportScope
{
    internal const string Permission = "reporting.view";
    internal const string Freshness = "live";
    internal static readonly DateOnly RetainedFrom = new(2021, 1, 1);

    internal static SessionIdentity Demand(ClaimsPrincipal principal)
    {
        var session = principal.Session();
        session.Demand(Permission);
        return session;
    }

    internal static async Task<ScopedEntity> Entity(
        ILegalEntityDirectory directory,
        IPermissionEvaluator permissions,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is null || legalEntityId.Value == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var entity = await directory.Get(legalEntityId.Value, cancellationToken);
        var forbidden = !await Covered(permissions, [entity.LegalEntityId], cancellationToken);
        return new ScopedEntity(entity, forbidden);
    }

    internal static async Task<ScopedEntities> Entities(
        ILegalEntityDirectory directory,
        IPermissionEvaluator permissions,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var entities = new List<LegalEntitySnapshot>();

        foreach (var id in EntityIds(request))
        {
            entities.Add(await directory.Get(id, cancellationToken));
        }

        var ordered = entities
            .OrderBy(x => x.LegalEntityId)
            .ToList();
        var forbidden = !await Covered(
            permissions,
            ordered.Select(entity => entity.LegalEntityId).Distinct().ToList(),
            cancellationToken);

        return new ScopedEntities(ordered, forbidden);
    }

    private static async Task<bool> Covered(
        IPermissionEvaluator permissions,
        IReadOnlyCollection<Guid> legalEntityIds,
        CancellationToken cancellationToken)
    {
        var decision = await permissions.EvaluateCovering(Permission, legalEntityIds, cancellationToken);
        return decision.Permitted;
    }

    internal static IReadOnlyList<Guid> EntityIds(HttpRequest request)
    {
        var ids = new List<Guid>();

        foreach (var value in request.Query["legalEntityIds"])
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Guid.TryParse(token, out var id) || id == Guid.Empty)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                        "legalEntityIds must carry legal entity identifiers.",
                        new Dictionary<string, string> { ["legalEntityIds"] = "One or more UUID values." });
                }

                if (!ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityIds is required.",
                new Dictionary<string, string> { ["legalEntityIds"] = "Required." });
        }

        return ids;
    }

    internal static DateOnly AsOf(DateOnly? value, string timeZone)
    {
        var date = value ?? ReportTime.Today(timeZone);
        EnsureRetained(date, "asOf");
        return date;
    }

    internal static (DateOnly From, DateOnly To) Period(DateOnly? from, DateOnly? to)
    {
        if (from is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "from is required.",
                new Dictionary<string, string> { ["from"] = "Required." });
        }

        if (to is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "to is required.",
                new Dictionary<string, string> { ["to"] = "Required." });
        }

        if (from.Value > to.Value)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "from must not be after to.",
                new Dictionary<string, string> { ["from"] = "Must not be after to." });
        }

        EnsureRetained(from.Value, "from");
        EnsureRetained(to.Value, "to");

        return (from.Value, to.Value);
    }

    internal static (DateOnly From, DateOnly To) PeriodOrFallback(DateOnly? from, DateOnly? to)
    {
        var start = from is { } requestedFrom && requestedFrom >= RetainedFrom ? requestedFrom : RetainedFrom;
        var end = to is { } requestedTo && requestedTo >= start ? requestedTo : start;
        return (start, end);
    }

    internal static DateOnly AsOfOrFallback(DateOnly? value) =>
        value is { } requested && requested >= RetainedFrom ? requested : RetainedFrom;

    internal static void EnsureRetained(DateOnly value, string field)
    {
        if (value >= RetainedFrom)
        {
            return;
        }

        throw new Rejection(
            RejectionCodes.REPORTING_DATA_UNAVAILABLE,
            $"Reporting retains data from {RetainedFrom:yyyy-MM-dd}; {field} precedes the retained history.",
            new Dictionary<string, string>
            {
                [field] = $"On or after {RetainedFrom:yyyy-MM-dd}.",
                ["retainedFrom"] = RetainedFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            });
    }

    internal static ReportEnvelope Envelope(
        Guid tenantId,
        IReadOnlyList<LegalEntitySnapshot> entities,
        string source,
        DateOnly asOf,
        int rowCount)
    {
        var currencies = entities
            .Select(x => x.BaseCurrency)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return new ReportEnvelope(
            tenantId,
            entities.Select(x => x.LegalEntityId).ToList(),
            currencies.Count == 1 ? currencies[0] : null,
            asOf,
            source,
            rowCount,
            Freshness,
            RetainedFrom);
    }
}

internal static class ReportTime
{
    internal static DateOnly Today(string timeZone)
    {
        var zone = Zone(timeZone);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime);
    }

    internal static (DateTimeOffset Start, DateTimeOffset EndExclusive) UtcRange(
        DateOnly from,
        DateOnly to,
        string timeZone)
    {
        var zone = Zone(timeZone);
        return (ToUtc(from, zone), ToUtc(to.AddDays(1), zone));
    }

    internal static (DateTimeOffset Start, DateTimeOffset EndExclusive) UtcDay(
        DateOnly date,
        string timeZone) =>
        UtcRange(date, date, timeZone);

    internal static DateTimeOffset ToUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

        if (zone.IsInvalidTime(local))
        {
            local = local.AddHours(1);
        }

        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    internal static TimeZoneInfo Zone(string timeZone) =>
        !string.IsNullOrWhiteSpace(timeZone) && TimeZoneInfo.TryFindSystemTimeZoneById(timeZone, out var zone)
            ? zone
            : TimeZoneInfo.Utc;

    internal static DateOnly LocalDate(DateTimeOffset timestamp, string timeZone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timestamp, Zone(timeZone)).DateTime);
}

internal static class ReportFormat
{
    internal static QuantityValue Quantity(decimal value, string uom) =>
        new(value.ToString("0.000000", CultureInfo.InvariantCulture), uom);

    internal static MoneyValue Money(decimal value, string currency) =>
        new(value.ToString("0.0000", CultureInfo.InvariantCulture), currency);

    internal static decimal RoundPercent(decimal value) =>
        Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
