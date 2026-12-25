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

internal sealed record ScopedEntity(LegalEntitySnapshot? Entity, bool Forbidden, Guid RequestedEntityId);

internal sealed record ScopedEntities(
    IReadOnlyList<LegalEntitySnapshot> Entities,
    bool Forbidden,
    IReadOnlyList<Guid> RequestedEntityIds);

internal static class ReportScope
{
    internal const string Permission = "reporting.view";
    internal const string Freshness = "live";
    internal static readonly DateOnly RetainedFrom = new(2021, 1, 1);

    internal static SessionIdentity Demand(ClaimsPrincipal principal)
    {
        var session = principal.Session();
        session.Demand(Permission);
        _ = session.RequiredTenantId;
        return session;
    }

    internal static Rejection InvalidFilter(string field, string message) =>
        new(
            RejectionCodes.REPORTING_FILTER_INVALID,
            message,
            new Dictionary<string, string> { [field] = message });

    internal static async Task<ScopedEntity> Entity(
        ILegalEntityDirectory directory,
        IPermissionEvaluator permissions,
        Guid? legalEntityId,
        CancellationToken cancellationToken)
    {
        if (legalEntityId is null || legalEntityId.Value == Guid.Empty)
        {
            throw InvalidFilter("legalEntityId", "legalEntityId is required.");
        }

        var requested = legalEntityId.Value;

        if (!await Covered(permissions, [requested], cancellationToken))
        {
            return new ScopedEntity(null, true, requested);
        }

        try
        {
            var entity = await directory.Get(requested, cancellationToken);
            return new ScopedEntity(entity, false, requested);
        }
        catch (Rejection rejection) when (rejection.Code == RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND)
        {
            return new ScopedEntity(null, true, requested);
        }
    }

    internal static async Task<ScopedEntities> Entities(
        ILegalEntityDirectory directory,
        IPermissionEvaluator permissions,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var requested = EntityIds(request);
        IReadOnlyList<Guid> allowed;

        if (await Covered(permissions, requested, cancellationToken))
        {
            allowed = requested;
        }
        else
        {
            var permitted = new List<Guid>(requested.Count);

            foreach (var id in requested)
            {
                if (await Covered(permissions, [id], cancellationToken))
                {
                    permitted.Add(id);
                }
            }

            allowed = permitted;
        }

        var forbidden = allowed.Count != requested.Count;
        var entities = new List<LegalEntitySnapshot>(allowed.Count);

        if (allowed.Count > 0)
        {
            try
            {
                var loaded = await directory.GetMany(allowed, cancellationToken);
                entities.AddRange(loaded.Values);
            }
            catch (Rejection rejection) when (rejection.Code == RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND)
            {
                forbidden = true;

                foreach (var id in allowed)
                {
                    try
                    {
                        entities.Add(await directory.Get(id, cancellationToken));
                    }
                    catch (Rejection missing) when (missing.Code == RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND)
                    {
                        forbidden = true;
                    }
                }
            }
        }

        var ordered = entities
            .OrderBy(x => x.LegalEntityId)
            .ToList();

        return new ScopedEntities(ordered, forbidden, requested);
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
                    throw InvalidFilter("legalEntityIds", "legalEntityIds must carry legal entity identifiers.");
                }

                if (!ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
        }

        if (ids.Count == 0)
        {
            throw InvalidFilter("legalEntityIds", "legalEntityIds is required.");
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
            throw InvalidFilter("from", "from is required.");
        }

        if (to is null)
        {
            throw InvalidFilter("to", "to is required.");
        }

        if (from.Value > to.Value)
        {
            throw new Rejection(
                RejectionCodes.REPORTING_FILTER_INVALID,
                "from must not be after to.",
                new Dictionary<string, string>
                {
                    ["from"] = "Must not be after to.",
                    ["to"] = "Must not be before from."
                });
        }

        EnsureRetained(from.Value, "from");
        EnsureRetained(to.Value, "to");

        return (from.Value, to.Value);
    }

    internal static string? Ownership(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();

        if (normalized is "owned" or "consignment")
        {
            return normalized;
        }

        throw InvalidFilter("ownership", "ownership must be owned or consignment.");
    }

    internal static string? StockStatusFilter(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var normalized = value.Trim().ToLowerInvariant();

        if (normalized is "available" or "quality_hold" or "blocked" or "in_transit" or "scrap")
        {
            return normalized;
        }

        throw InvalidFilter("stockStatus", "stockStatus must be available, quality_hold, blocked, in_transit, or scrap.");
    }

    internal static async Task ValidateFiltersAsync(
        ReportingDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> legalEntityIds,
        Guid? warehouseId,
        Guid? itemId,
        Guid? lotId,
        Guid? serialId,
        Guid? supplierId,
        Guid? customerId,
        CancellationToken cancellationToken)
    {
        if (legalEntityIds.Count == 0)
        {
            return;
        }

        var entityIds = legalEntityIds.Distinct().ToArray();
        var fields = new Dictionary<string, string>();

        if (warehouseId is { } requestedWarehouse)
        {
            var valid = requestedWarehouse != Guid.Empty && await ReportingQuery.ExistsAsync(
                database,
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM platform.warehouses w
                    WHERE w.tenant_id = @tenantId
                      AND w.id = @id
                      AND w.legal_entity_id = ANY(@legalEntityIds)
                )
                """,
                [
                    new ReportParameter("@tenantId", tenantId),
                    new ReportParameter("@id", requestedWarehouse),
                    new ReportParameter("@legalEntityIds", entityIds)
                ],
                cancellationToken);

            if (!valid)
            {
                fields["warehouseId"] = "Must reference a warehouse belonging to the report's legal entities.";
            }
        }

        if (itemId is { } requestedItem)
        {
            var valid = requestedItem != Guid.Empty && await ReportingQuery.ExistsAsync(
                database,
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM masterdata.items i
                    JOIN masterdata.item_company_settings s
                      ON s.item_id = i.id AND s.tenant_id = i.tenant_id
                    WHERE i.tenant_id = @tenantId
                      AND i.id = @id
                      AND s.legal_entity_id = ANY(@legalEntityIds)
                )
                """,
                [
                    new ReportParameter("@tenantId", tenantId),
                    new ReportParameter("@id", requestedItem),
                    new ReportParameter("@legalEntityIds", entityIds)
                ],
                cancellationToken);

            if (!valid)
            {
                fields["itemId"] = "Must reference an item configured for the report's legal entities.";
            }
        }

        if (lotId is { } requestedLot)
        {
            var valid = requestedLot != Guid.Empty && await ReportingQuery.ExistsAsync(
                database,
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM inventory.lots l
                    WHERE l.tenant_id = @tenantId
                      AND l.id = @id
                      AND (
                          EXISTS (
                              SELECT 1
                              FROM masterdata.item_company_settings s
                              WHERE s.tenant_id = l.tenant_id
                                AND s.item_id = l.item_id
                                AND s.legal_entity_id = ANY(@legalEntityIds))
                          OR EXISTS (
                              SELECT 1
                              FROM inventory.stock_ledger_entries e
                              WHERE e.tenant_id = l.tenant_id
                                AND e.lot_id = l.id
                                AND e.legal_entity_id = ANY(@legalEntityIds))
                          OR EXISTS (
                              SELECT 1
                              FROM inventory.lot_genealogy g
                              WHERE g.tenant_id = l.tenant_id
                                AND (g.input_lot_id = l.id OR g.output_lot_id = l.id)
                                AND g.legal_entity_id = ANY(@legalEntityIds)))
                )
                """,
                [
                    new ReportParameter("@tenantId", tenantId),
                    new ReportParameter("@id", requestedLot),
                    new ReportParameter("@legalEntityIds", entityIds)
                ],
                cancellationToken);

            if (!valid)
            {
                fields["lotId"] = "Must reference a lot belonging to the report's legal entities.";
            }
        }

        if (serialId is { } requestedSerial)
        {
            var valid = requestedSerial != Guid.Empty && await ReportingQuery.ExistsAsync(
                database,
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM inventory.serial_numbers sn
                    WHERE sn.tenant_id = @tenantId
                      AND sn.id = @id
                      AND (
                          EXISTS (
                              SELECT 1
                              FROM masterdata.item_company_settings s
                              WHERE s.tenant_id = sn.tenant_id
                                AND s.item_id = sn.item_id
                                AND s.legal_entity_id = ANY(@legalEntityIds))
                          OR EXISTS (
                              SELECT 1
                              FROM inventory.stock_ledger_entries e
                              WHERE e.tenant_id = sn.tenant_id
                                AND e.serial_id = sn.id
                                AND e.legal_entity_id = ANY(@legalEntityIds)))
                )
                """,
                [
                    new ReportParameter("@tenantId", tenantId),
                    new ReportParameter("@id", requestedSerial),
                    new ReportParameter("@legalEntityIds", entityIds)
                ],
                cancellationToken);

            if (!valid)
            {
                fields["serialId"] = "Must reference a serial number belonging to the report's legal entities.";
            }
        }

        if (supplierId is { } requestedSupplier)
        {
            var valid = requestedSupplier != Guid.Empty && await ReportingQuery.ExistsAsync(
                database,
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM masterdata.business_partners bp
                    WHERE bp.tenant_id = @tenantId
                      AND bp.id = @id
                      AND bp.is_supplier
                      AND (bp.legal_entity_id IS NULL OR bp.legal_entity_id = ANY(@legalEntityIds))
                )
                """,
                [
                    new ReportParameter("@tenantId", tenantId),
                    new ReportParameter("@id", requestedSupplier),
                    new ReportParameter("@legalEntityIds", entityIds)
                ],
                cancellationToken);

            if (!valid)
            {
                fields["supplierId"] = "Must reference a supplier belonging to the report's legal entities.";
            }
        }

        if (customerId is { } requestedCustomer)
        {
            var valid = requestedCustomer != Guid.Empty && await ReportingQuery.ExistsAsync(
                database,
                """
                SELECT EXISTS (
                    SELECT 1
                    FROM masterdata.business_partners bp
                    WHERE bp.tenant_id = @tenantId
                      AND bp.id = @id
                      AND bp.is_customer
                      AND (bp.legal_entity_id IS NULL OR bp.legal_entity_id = ANY(@legalEntityIds))
                )
                """,
                [
                    new ReportParameter("@tenantId", tenantId),
                    new ReportParameter("@id", requestedCustomer),
                    new ReportParameter("@legalEntityIds", entityIds)
                ],
                cancellationToken);

            if (!valid)
            {
                fields["customerId"] = "Must reference a customer belonging to the report's legal entities.";
            }
        }

        if (fields.Count != 0)
        {
            throw new Rejection(
                RejectionCodes.REPORTING_FILTER_INVALID,
                "One or more report filters are invalid.",
                fields);
        }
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
                ["retainedFrom"] = RetainedFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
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
