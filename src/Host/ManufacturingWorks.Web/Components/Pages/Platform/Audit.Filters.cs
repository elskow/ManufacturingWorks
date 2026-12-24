using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Platform;

public partial class Audit
{
    private bool HasAppliedFilters =>
        _appliedEntityType.Length > 0
        || _appliedActorUserId is not null
        || _appliedEntityId is not null
        || _appliedCorrelationId.Length > 0
        || _appliedFrom is not null
        || _appliedTo is not null;

    private async Task ApplyFiltersAsync()
    {
        _filterProblem = null;

        if (!ValidateDraft(out var actorUserId, out var entityId, out var from, out var to, out var tenantId, out var problem))
        {
            _filterProblem = problem;
            return;
        }

        SetApplied(
            _entityType.Trim(),
            actorUserId,
            entityId,
            _correlationId.Trim(),
            from,
            to);
        _appliedTenantId = Session.IsPlatformOperator ? tenantId : null;
        ApplyTenantZone(_appliedTenantId ?? Session.TenantId);
        SyncDraftFromApplied();

        var query = FilterUrlQuery();
        _loadedKey = AppliedQueryKey();
        _selectedRecord = null;
        Nav.NavigateTo(query.Length == 0 ? "/audit" : $"/audit?{query}", replace: true);
        _problem = null;
        await _page.LoadAsync();
    }

    private async Task ClearFiltersAsync()
    {
        _filterProblem = null;
        SetApplied("", null, null, "", null, null);

        if (Session.IsPlatformOperator && _appliedTenantId is null && _tenants.Count > 0)
        {
            _appliedTenantId = _tenants[0].Id;
            _tenantId = _tenants[0].Id.ToString("D");
        }

        ApplyTenantZone(_appliedTenantId ?? Session.TenantId);
        SyncDraftFromApplied();
        var query = FilterUrlQuery();
        _loadedKey = AppliedQueryKey();
        _selectedRecord = null;
        Nav.NavigateTo(query.Length == 0 ? "/audit" : $"/audit?{query}", replace: true);
        _problem = null;
        await _page.LoadAsync();
    }

    private void SetToday()
    {
        var today = TodayInTenantZone();
        _from = FormatDate(today);
        _to = FormatDate(today);
    }

    private void SetLast7Days()
    {
        var today = TodayInTenantZone();
        _from = FormatDate(today.AddDays(-6));
        _to = FormatDate(today);
    }

    private void SetThisMonth()
    {
        var today = TodayInTenantZone();
        _from = FormatDate(new DateOnly(today.Year, today.Month, 1));
        _to = FormatDate(today);
    }

    private void ClearDates()
    {
        _from = "";
        _to = "";
    }

    private DateOnly TodayInTenantZone() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, _zone).DateTime);

    private static string FormatDate(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private string BrowsePath(string? cursor)
    {
        var query = FilterQuery();
        query.Add($"limit={_pageSize}");

        if (!string.IsNullOrWhiteSpace(cursor))
        {
            query.Add($"cursor={Uri.EscapeDataString(cursor)}");
        }

        return $"audit-records?{string.Join('&', query)}";
    }

    private string ExportPath()
    {
        var query = FilterQuery();
        return query.Count == 0 ? "/downloads/audit" : $"/downloads/audit?{string.Join('&', query)}";
    }

    private List<string> FilterQuery()
    {
        var query = new List<string>();

        if (_appliedTenantId is { } tenantId)
        {
            query.Add($"tenantId={tenantId:D}");
        }

        if (_appliedEntityType.Length > 0)
        {
            query.Add($"entityType={Uri.EscapeDataString(_appliedEntityType)}");
        }

        if (_appliedActorUserId is { } actorUserId)
        {
            query.Add($"actorUserId={actorUserId:D}");
        }

        if (_appliedEntityId is { } entityId)
        {
            query.Add($"entityId={entityId:D}");
        }

        if (_appliedCorrelationId.Length > 0)
        {
            query.Add($"correlationId={Uri.EscapeDataString(_appliedCorrelationId)}");
        }

        if (_appliedFrom is { } from)
        {
            var start = StartOfDayUtc(from, _zone);
            query.Add($"from={Uri.EscapeDataString(start.ToString("O", CultureInfo.InvariantCulture))}");
        }

        if (_appliedTo is { } to)
        {
            var end = EndOfDayUtc(to, _zone);
            query.Add($"to={Uri.EscapeDataString(end.ToString("O", CultureInfo.InvariantCulture))}");
        }

        return query;
    }

    private string FilterUrlQuery()
    {
        var query = new List<string>();

        if (_appliedTenantId is { } tenantId)
        {
            query.Add($"tenantId={tenantId:D}");
        }

        if (_appliedEntityType.Length > 0)
        {
            query.Add($"entityType={Uri.EscapeDataString(_appliedEntityType)}");
        }

        if (_appliedActorUserId is { } actorUserId)
        {
            query.Add($"actorUserId={actorUserId:D}");
        }

        if (_appliedEntityId is { } entityId)
        {
            query.Add($"entityId={entityId:D}");
        }

        if (_appliedCorrelationId.Length > 0)
        {
            query.Add($"correlationId={Uri.EscapeDataString(_appliedCorrelationId)}");
        }

        if (_appliedFrom is { } from)
        {
            query.Add($"from={FormatDate(from)}");
        }

        if (_appliedTo is { } to)
        {
            query.Add($"to={FormatDate(to)}");
        }

        return string.Join('&', query);
    }

    private string CurrentParametersKey() => QueryKey(
        TenantIdQuery?.Trim(),
        EntityTypeQuery?.Trim(),
        ActorUserIdQuery?.Trim(),
        EntityIdQuery?.Trim(),
        CorrelationIdQuery?.Trim(),
        FromQuery?.Trim(),
        ToQuery?.Trim());

    private string AppliedQueryKey() => QueryKey(
        _appliedTenantId?.ToString("D") ?? "",
        _appliedEntityType,
        _appliedActorUserId?.ToString("D") ?? "",
        _appliedEntityId?.ToString("D") ?? "",
        _appliedCorrelationId,
        _appliedFrom is { } from ? FormatDate(from) : "",
        _appliedTo is { } to ? FormatDate(to) : "");

    private static string QueryKey(string? tenantId, string? entityType, string? actorUserId, string? entityId, string? correlationId, string? from, string? to) =>
        string.Join(QueryKeySeparator, new[]
        {
            tenantId ?? "",
            entityType ?? "",
            actorUserId ?? "",
            entityId ?? "",
            correlationId ?? "",
            from ?? "",
            to ?? "",
        });

    private bool TryReadQueryFilters(out ApiProblem? problem)
    {
        _entityType = EntityTypeQuery?.Trim() ?? "";
        _actorUserId = ActorUserIdQuery?.Trim() ?? "";
        _entityId = EntityIdQuery?.Trim() ?? "";
        _correlationId = CorrelationIdQuery?.Trim() ?? "";
        _from = FromQuery?.Trim() ?? "";
        _to = ToQuery?.Trim() ?? "";

        if (Session.IsPlatformOperator && !string.IsNullOrWhiteSpace(TenantIdQuery))
        {
            _tenantId = TenantIdQuery.Trim();
        }

        if (!ValidateDraft(out var actorUserId, out var entityId, out var from, out var to, out var tenantId, out problem))
        {
            _appliedTenantId = null;
            SetApplied("", null, null, "", null, null);
            return false;
        }

        _appliedTenantId = Session.IsPlatformOperator ? tenantId : null;
        if (Session.IsPlatformOperator && _appliedTenantId is { } selectedTenantId)
        {
            _tenantId = selectedTenantId.ToString("D");
        }

        ApplyTenantZone(_appliedTenantId ?? Session.TenantId);
        SetApplied(_entityType, actorUserId, entityId, _correlationId, from, to);
        SyncDraftFromApplied();
        problem = null;
        return true;
    }

    private bool ValidateDraft(
        out Guid? actorUserId,
        out Guid? entityId,
        out DateOnly? from,
        out DateOnly? to,
        out Guid? tenantId,
        out ApiProblem? problem)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        actorUserId = null;
        entityId = null;
        from = null;
        to = null;
        tenantId = null;

        if (Session.IsPlatformOperator)
        {
            var tenantRaw = _tenantId.Trim();

            if (tenantRaw.Length == 0)
            {
                fields[UiText.T("Tenant")] = UiText.T("Choose a tenant to view audit records.");
            }
            else if (!Guid.TryParse(tenantRaw, out var parsedTenant) || !_tenants.Any(candidate => candidate.Id == parsedTenant))
            {
                fields[UiText.T("Tenant")] = UiText.T("Choose a tenant from the list.");
            }
            else
            {
                tenantId = parsedTenant;
            }
        }

        var actorRaw = _actorUserId.Trim();

        if (actorRaw.Length > 0)
        {
            if (Guid.TryParse(actorRaw, out var parsedActor))
            {
                actorUserId = parsedActor;
            }
            else
            {
                fields[UiText.T("User ID")] = UiText.T("Enter a valid user identifier (GUID) or choose a user from the list.");
            }
        }

        var entityRaw = _entityId.Trim();

        if (entityRaw.Length > 0)
        {
            if (Guid.TryParse(entityRaw, out var parsedEntity))
            {
                entityId = parsedEntity;
            }
            else
            {
                fields[UiText.T("Record ID")] = UiText.T("Enter a valid record identifier (GUID).");
            }
        }

        var fromRaw = _from.Trim();

        if (fromRaw.Length > 0)
        {
            if (TryDate(fromRaw, out var parsedFrom))
            {
                from = parsedFrom;
            }
            else
            {
                fields[UiText.T("From")] = UiText.T("Enter a valid date in YYYY-MM-DD format.");
            }
        }

        var toRaw = _to.Trim();

        if (toRaw.Length > 0)
        {
            if (TryDate(toRaw, out var parsedTo))
            {
                to = parsedTo;
            }
            else
            {
                fields[UiText.T("To")] = UiText.T("Enter a valid date in YYYY-MM-DD format.");
            }
        }

        if (from is { } start && to is { } end && start > end)
        {
            fields[UiText.T("Date range")] = UiText.T("From must be on or before To.");
        }

        if (fields.Count == 0)
        {
            problem = null;
            return true;
        }

        problem = new ApiProblem("WEB_VALIDATION_FAILED", "", 0, fields);
        return false;
    }

    private void SetApplied(
        string entityType,
        Guid? actorUserId,
        Guid? entityId,
        string correlationId,
        DateOnly? from,
        DateOnly? to)
    {
        _appliedEntityType = entityType;
        _appliedActorUserId = actorUserId;
        _appliedEntityId = entityId;
        _appliedCorrelationId = correlationId;
        _appliedFrom = from;
        _appliedTo = to;
    }

    private void SyncDraftFromApplied()
    {
        _entityType = _appliedEntityType;
        _actorUserId = _appliedActorUserId?.ToString("D") ?? "";
        _entityId = _appliedEntityId?.ToString("D") ?? "";
        _correlationId = _appliedCorrelationId;
        _from = _appliedFrom is { } from ? FormatDate(from) : "";
        _to = _appliedTo is { } to ? FormatDate(to) : "";
    }

    private void ApplyTenantZone(Guid? tenantId)
    {
        var tenant = tenantId is { } id
            ? _tenants.FirstOrDefault(candidate => candidate.Id == id)
            : null;

        if (tenant is not null
            && !string.IsNullOrWhiteSpace(tenant.TimeZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(tenant.TimeZone, out var zone))
        {
            _timeZoneId = tenant.TimeZone;
            _zone = zone;
            return;
        }

        _timeZoneId = "UTC";
        _zone = TimeZoneInfo.Utc;
    }

    private static bool TryDate(string raw, out DateOnly value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = default;
            return false;
        }

        return DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
    }

    private static DateTimeOffset StartOfDayUtc(DateOnly date, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(1);
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);

        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static DateTimeOffset EndOfDayUtc(DateOnly date, TimeZoneInfo zone) =>
        date == DateOnly.MaxValue
            ? DateTimeOffset.MaxValue
            : StartOfDayUtc(date.AddDays(1), zone).AddTicks(-1);

}
