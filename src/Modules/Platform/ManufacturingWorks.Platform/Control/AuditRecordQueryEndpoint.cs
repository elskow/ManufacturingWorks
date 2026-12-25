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
    DateTimeOffset OccurredAt,
    string? ActorEmail,
    string? LegalEntityCode,
    string? LegalEntityName,
    string? Actor);

public sealed record AuditRecordPage(IReadOnlyList<AuditRecordResponse> Items, PageMetaView Page);

public static class AuditRecordQueryEndpoint
{
    public static async Task<IResult> Handle(
        [AsParameters] AuditRecordQuery query,
        PlatformDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var session = httpContext.User.Session();
        session.Demand(PlatformPermissions.AuditRead);

        var limit = query.Limit ?? 50;

        if (limit is < 1 or > 200)
        {
            throw new Rejection(RejectionCodes.PLATFORM_PAGE_SIZE_EXCEEDED, "The page size must be between 1 and 200.");
        }

        if (query.From is { } from && query.To is { } to && from > to)
        {
            throw new Rejection(RejectionCodes.PLATFORM_AUDIT_RANGE_INVALID, "The start of the range is after its end.");
        }

        var records = await AuditRecords.ScopedAsync(database, query, session, cancellationToken);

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

        var items = await ToResponsesAsync(database, rows, cancellationToken);
        var nextCursor = hasMore && items.Count > 0 ? EncodeCursor(rows[^1]) : null;

        return Results.Ok(new AuditRecordPage(items, new PageMetaView(nextCursor, hasMore)));
    }

    private static async Task<List<AuditRecordResponse>> ToResponsesAsync(
        PlatformDbContext database,
        List<AuditRecord> rows,
        CancellationToken cancellationToken)
    {
        var actorIds = rows
            .Where(x => x.ActorUserId is not null)
            .Select(x => x.ActorUserId!.Value)
            .Distinct()
            .ToArray();

        var legalEntityIds = rows
            .Where(x => x.LegalEntityId is not null)
            .Select(x => x.LegalEntityId!.Value)
            .Distinct()
            .ToArray();

        var tenantIds = rows
            .Where(x => x.TenantId is not null)
            .Select(x => x.TenantId!.Value)
            .Distinct()
            .ToArray();

        var actorEmails = actorIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await database.Users
                .AsNoTracking()
                .Where(x => actorIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Email, cancellationToken);

        var legalEntities = new Dictionary<Guid, LegalEntity>();

        if (legalEntityIds.Length > 0)
        {
            var legalEntityQuery = database.LegalEntities
                .AsNoTracking()
                .Where(x => legalEntityIds.Contains(x.Id));

            if (tenantIds.Length > 0)
            {
                legalEntityQuery = legalEntityQuery.Where(x => tenantIds.Contains(x.TenantId));
            }

            legalEntities = await legalEntityQuery.ToDictionaryAsync(x => x.Id, cancellationToken);
        }

        return rows
            .Select(record =>
            {
                string? actorEmail = null;

                if (record.ActorUserId is { } actorId && actorEmails.TryGetValue(actorId, out var email))
                {
                    actorEmail = email;
                }

                if (record.LegalEntityId is { } legalEntityId
                    && legalEntities.TryGetValue(legalEntityId, out var legalEntity))
                {
                    return ToResponse(
                        record,
                        actorEmail,
                        legalEntity.Code,
                        legalEntity.Name);
                }

                return ToResponse(record, actorEmail, null, null);
            })
            .ToList();
    }

    private static AuditRecordResponse ToResponse(
        AuditRecord record,
        string? actorEmail,
        string? legalEntityCode,
        string? legalEntityName) => new(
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
        record.OccurredAt,
        actorEmail,
        legalEntityCode,
        legalEntityName,
        record.Actor);

    private static JsonElement? Deserialize(string? json) =>
        json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);

    private static string EncodeCursor(AuditRecord record)
    {
        var payload = FormattableString.Invariant($"{record.OccurredAt.UtcTicks}:{record.Id:N}");
        return WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
    }

    private static (DateTimeOffset OccurredAt, Guid Id) DecodeCursor(string cursor) =>
        TryDecodeCursor(cursor)
        ?? throw new Rejection(RejectionCodes.PLATFORM_CURSOR_INVALID, "The cursor is not valid.");

    private static (DateTimeOffset OccurredAt, Guid Id)? TryDecodeCursor(string cursor)
    {
        byte[] bytes;

        try
        {
            bytes = WebEncoders.Base64UrlDecode(cursor);
        }
        catch (FormatException)
        {
            return null;
        }

        var payload = Encoding.UTF8.GetString(bytes);
        var separator = payload.IndexOf(':');

        if (separator <= 0
            || !long.TryParse(payload.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTimeOffset.MinValue.UtcTicks
            || ticks > DateTimeOffset.MaxValue.UtcTicks
            || !Guid.TryParse(payload.AsSpan(separator + 1), out var id))
        {
            return null;
        }

        return (new DateTimeOffset(ticks, TimeSpan.Zero), id);
    }
}
