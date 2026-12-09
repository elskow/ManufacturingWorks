using System.Globalization;
using System.Text;
using System.Text.Json;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Control;

public sealed record AuditRecordQuery(
    Guid? ActorUserId,
    string? EntityType,
    Guid? EntityId,
    string? CorrelationId,
    DateTimeOffset? From,
    DateTimeOffset? To,
    string? Cursor,
    int? Limit,
    Guid? TenantId);

public sealed record AuditRecordResponse(
    Guid Id,
    Guid? TenantId,
    Guid? LegalEntityId,
    Guid? ActorUserId,
    string ScopeType,
    Guid? ScopeId,
    string Action,
    string EntityType,
    Guid EntityId,
    JsonElement? Before,
    JsonElement? After,
    string CorrelationId,
    DateTimeOffset OccurredAt);

public sealed record AuditRecordPage(IReadOnlyList<AuditRecordResponse> Items, PageMetadata Page);

public sealed record PageMetadata(string? NextCursor, bool HasMore);

public static class AuditRecordQueryEndpoint
{
    public static async Task<IResult> Handle(
        [AsParameters] AuditRecordQuery query,
        PlatformDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        session.Demand("platform.audit.read");

        var limit = query.Limit ?? 50;

        if (limit is < 1 or > 200)
        {
            throw new Rejection("PLATFORM_PAGE_SIZE_EXCEEDED", "The page size must be between 1 and 200.");
        }

        if (query.From is { } from && query.To is { } to && from > to)
        {
            throw new Rejection("PLATFORM_AUDIT_RANGE_INVALID", "The start of the range is after its end.");
        }

        var records = database.AuditRecords.AsNoTracking();

        if (session.IsPlatformOperator)
        {
            var scopedTenant = query.TenantId
                ?? throw new Rejection("PLATFORM_TENANT_CONTEXT_MISSING", "A platform audit query names its tenant.");
            records = records.Where(x => x.TenantId == scopedTenant);
        }
        else
        {
            var tenantId = session.RequiredTenantId;
            records = records.Where(x => x.TenantId == tenantId);
        }

        if (query.ActorUserId is { } actorUserId)
        {
            records = records.Where(x => x.ActorUserId == actorUserId);
        }

        if (!string.IsNullOrWhiteSpace(query.EntityType))
        {
            var entityType = query.EntityType.Trim();
            records = records.Where(x => x.EntityType == entityType);
        }

        if (query.EntityId is { } entityId)
        {
            records = records.Where(x => x.EntityId == entityId);
        }

        if (!string.IsNullOrWhiteSpace(query.CorrelationId))
        {
            var correlationId = query.CorrelationId.Trim();
            records = records.Where(x => x.CorrelationId == correlationId);
        }

        if (query.From is { } rangeStart)
        {
            records = records.Where(x => x.OccurredAt >= rangeStart);
        }

        if (query.To is { } rangeEnd)
        {
            records = records.Where(x => x.OccurredAt <= rangeEnd);
        }

        if (!string.IsNullOrEmpty(query.Cursor))
        {
            var cursor = DecodeCursor(query.Cursor);
            records = records.Where(x =>
                x.OccurredAt < cursor.OccurredAt
                || (x.OccurredAt == cursor.OccurredAt && x.Id.CompareTo(cursor.Id) < 0));
        }

        var rows = await records
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var items = rows.Select(ToResponse).ToList();
        var nextCursor = hasMore && items.Count > 0 ? EncodeCursor(rows[^1]) : null;

        return Results.Ok(new AuditRecordPage(items, new PageMetadata(nextCursor, hasMore)));
    }

    private static AuditRecordResponse ToResponse(AuditRecord record) => new(
        record.Id,
        record.TenantId,
        record.LegalEntityId,
        record.ActorUserId,
        record.ScopeType,
        record.ScopeId,
        record.Action,
        record.EntityType,
        record.EntityId,
        Deserialize(record.BeforeJson),
        Deserialize(record.AfterJson),
        record.CorrelationId,
        record.OccurredAt);

    private static JsonElement? Deserialize(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);

    private static string EncodeCursor(AuditRecord record)
    {
        var payload = FormattableString.Invariant($"{record.OccurredAt.UtcTicks}:{record.Id:N}");
        return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
    }

    private static (DateTimeOffset OccurredAt, Guid Id) DecodeCursor(string cursor)
    {
        try
        {
            var payload = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(cursor));
            var separator = payload.IndexOf(':');

            if (separator > 0
                && long.TryParse(payload.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                && ticks >= DateTimeOffset.MinValue.UtcTicks
                && ticks <= DateTimeOffset.MaxValue.UtcTicks
                && Guid.TryParse(payload.AsSpan(separator + 1), out var id))
            {
                return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
            }
        }
        catch (FormatException)
        {
        }

        throw new Rejection("PLATFORM_SETTING_VALUE_INVALID", "The cursor is not valid.");
    }
}
