using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal static class IntegrationLogsEndpoint
{
    private const string ApiKeyRequestType = "api-key-request";
    private const string InboxMessageType = "inbox-message";
    private const string WebhookDeliveryType = "webhook-delivery";

    private static readonly HashSet<string> KnownStatuses = new(StringComparer.Ordinal)
    {
        "succeeded",
        "failed",
        "pending",
        "received",
        "processed",
    };

    internal static async Task<IResult> List(
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(IntegrationValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(IntegrationValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);

        var limit = request.Limit();
        var source = IntegrationValidation.QueryString(request, "source")?.ToLowerInvariant();
        var status = IntegrationValidation.QueryString(request, "status")?.ToLowerInvariant();

        if (status is not null && !KnownStatuses.Contains(status))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "status must be succeeded, failed, pending, received, or processed.",
                new Dictionary<string, string> { ["status"] = "succeeded, failed, pending, received, or processed." });
        }

        var from = IntegrationValidation.QueryDate(request, "from");
        var to = IntegrationValidation.QueryDate(request, "to");
        IntegrationValidation.ValidateDateRange(from, to);

        (DateTimeOffset OccurredAt, Guid Id)? cursor = null;

        if (IntegrationValidation.QueryString(request, "cursor") is { } cursorRaw)
        {
            cursor = IntegrationCursor.Decode(cursorRaw);
        }

        var rows = new List<LogRow>();
        rows.AddRange(await LoadRequestLogsAsync(
            database,
            tenantId,
            source,
            status,
            from,
            to,
            cursor,
            limit,
            cancellationToken));
        rows.AddRange(await LoadInboxMessagesAsync(
            database,
            tenantId,
            source,
            status,
            from,
            to,
            cursor,
            limit,
            cancellationToken));
        rows.AddRange(await LoadWebhookDeliveriesAsync(
            database,
            tenantId,
            source,
            status,
            from,
            to,
            cursor,
            limit,
            cancellationToken));

        var merged = rows
            .OrderByDescending(x => x.OccurredAt)
            .ThenByDescending(x => x.Id)
            .ToList();
        var hasMore = merged.Count > limit;

        if (hasMore)
        {
            merged.RemoveRange(limit, merged.Count - limit);
        }

        var nextCursor = hasMore && merged.Count > 0
            ? IntegrationCursor.Encode(merged[^1].OccurredAt, merged[^1].Id)
            : null;

        return Results.Ok(new PageView<IntegrationLogEntry>(
            merged.Select(x => x.Entry).ToList(),
            new PageMetaView(nextCursor, hasMore)));
    }

    private static async Task<List<LogRow>> LoadRequestLogsAsync(
        PlatformDbContext database,
        Guid tenantId,
        string? source,
        string? status,
        DateTimeOffset? from,
        DateTimeOffset? to,
        (DateTimeOffset OccurredAt, Guid Id)? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        if (status is not null && status is not ("succeeded" or "failed"))
        {
            return [];
        }

        var query =
            from log in database.IntegrationRequestLogs.AsNoTracking()
            join account in database.ServiceAccounts.AsNoTracking() on log.ServiceAccountId equals account.Id
            join key in database.ApiKeys.AsNoTracking() on log.ApiKeyId equals key.Id
            where log.TenantId == tenantId
            select new { Log = log, AccountName = account.Name, KeyPrefix = key.KeyPrefix };

        if (FiltersBySource(source, ApiKeyRequestType, "api-key"))
        {
            var lower = source!;

            if (Guid.TryParse(lower, out var accountId))
            {
                query = query.Where(x => x.Log.ServiceAccountId == accountId || x.AccountName.ToLower() == lower);
            }
            else
            {
                query = query.Where(x => x.AccountName.ToLower() == lower);
            }
        }

        if (status == "succeeded")
        {
            query = query.Where(x => x.Log.StatusCode < 400);
        }
        else if (status == "failed")
        {
            query = query.Where(x => x.Log.StatusCode >= 400);
        }

        if (from is { } start)
        {
            query = query.Where(x => x.Log.OccurredAt >= start);
        }

        if (to is { } end)
        {
            query = query.Where(x => x.Log.OccurredAt <= end);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Log.OccurredAt < after.OccurredAt
                || (x.Log.OccurredAt == after.OccurredAt && x.Log.Id.CompareTo(after.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(x => x.Log.OccurredAt)
            .ThenByDescending(x => x.Log.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        return rows
            .Select(x => new LogRow(
                x.Log.Id,
                x.Log.OccurredAt,
                new IntegrationLogEntry(
                    ApiKeyRequestType,
                    x.AccountName,
                    x.Log.StatusCode < 400 ? "succeeded" : "failed",
                    x.Log.Method,
                    x.Log.Path,
                    x.Log.StatusCode,
                    null,
                    x.Log.OccurredAt,
                    IntegrationValidation.TruncateOrNull($"API key {x.KeyPrefix}", IntegrationValidation.MaxDetailLength))))
            .ToList();
    }

    private static async Task<List<LogRow>> LoadInboxMessagesAsync(
        PlatformDbContext database,
        Guid tenantId,
        string? source,
        string? status,
        DateTimeOffset? from,
        DateTimeOffset? to,
        (DateTimeOffset OccurredAt, Guid Id)? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = database.IntegrationInboxMessages
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (FiltersBySource(source, InboxMessageType, "inbox"))
        {
            var lower = source!;
            query = query.Where(x => x.Source.ToLower() == lower);
        }

        if (status is not null)
        {
            query = query.Where(x => x.Status == status);
        }

        if (from is { } start)
        {
            query = query.Where(x => x.ReceivedAt >= start);
        }

        if (to is { } end)
        {
            query = query.Where(x => x.ReceivedAt <= end);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.ReceivedAt < after.OccurredAt
                || (x.ReceivedAt == after.OccurredAt && x.Id.CompareTo(after.Id) < 0));
        }

        var messages = await query
            .OrderByDescending(x => x.ReceivedAt)
            .ThenByDescending(x => x.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        return messages
            .Select(message => new LogRow(
                message.Id,
                message.ReceivedAt,
                new IntegrationLogEntry(
                    InboxMessageType,
                    message.Source,
                    message.Status,
                    null,
                    null,
                    null,
                    message.ExternalId,
                    message.ReceivedAt,
                    IntegrationValidation.TruncateOrNull(
                        message.Error ?? message.ResponseJson,
                        IntegrationValidation.MaxDetailLength))))
            .ToList();
    }

    private static async Task<List<LogRow>> LoadWebhookDeliveriesAsync(
        PlatformDbContext database,
        Guid tenantId,
        string? source,
        string? status,
        DateTimeOffset? from,
        DateTimeOffset? to,
        (DateTimeOffset OccurredAt, Guid Id)? cursor,
        int limit,
        CancellationToken cancellationToken)
    {
        var query =
            from delivery in database.WebhookDeliveries.AsNoTracking()
            join subscription in database.WebhookSubscriptions.AsNoTracking()
                on delivery.SubscriptionId equals subscription.Id
            where delivery.TenantId == tenantId
            select new
            {
                Delivery = delivery,
                SubscriptionName = subscription.Name,
                SubscriptionUrl = subscription.Url,
            };

        if (FiltersBySource(source, WebhookDeliveryType, "webhook"))
        {
            var lower = source!;
            query = query.Where(x => x.Delivery.Module.ToLower() == lower);
        }

        if (status is not null)
        {
            query = query.Where(x => x.Delivery.Status == status);
        }

        if (from is { } start)
        {
            query = query.Where(x => x.Delivery.CreatedAt >= start);
        }

        if (to is { } end)
        {
            query = query.Where(x => x.Delivery.CreatedAt <= end);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Delivery.CreatedAt < after.OccurredAt
                || (x.Delivery.CreatedAt == after.OccurredAt && x.Delivery.Id.CompareTo(after.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(x => x.Delivery.CreatedAt)
            .ThenByDescending(x => x.Delivery.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);

        return rows
            .Select(x =>
            {
                var delivery = x.Delivery;
                var detail = $"{(delivery.Sandbox ? "[sandbox] " : delivery.ReplayOfDeliveryId is null ? "" : "[replay] ")}{delivery.EventType} -> {x.SubscriptionName}";

                if (!string.IsNullOrEmpty(delivery.LastError))
                {
                    detail = $"{detail}: {delivery.LastError}";
                }

                return new LogRow(
                    delivery.Id,
                    delivery.CreatedAt,
                    new IntegrationLogEntry(
                        WebhookDeliveryType,
                        delivery.Module,
                        delivery.Status,
                        "POST",
                        x.SubscriptionUrl,
                        delivery.ResponseStatus,
                        null,
                        delivery.CreatedAt,
                        IntegrationValidation.TruncateOrNull(detail, IntegrationValidation.MaxDetailLength)));
            })
            .ToList();
    }

    private static bool FiltersBySource(string? source, params string[] aliases) =>
        source is not null && !aliases.Contains(source, StringComparer.Ordinal);

    private sealed record LogRow(
        Guid Id,
        DateTimeOffset OccurredAt,
        IntegrationLogEntry Entry);
}
