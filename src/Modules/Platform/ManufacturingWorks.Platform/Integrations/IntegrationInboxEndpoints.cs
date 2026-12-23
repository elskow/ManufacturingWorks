using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.Platform.Tenancy;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Platform.Integrations;

internal static class IntegrationInboxEndpoints
{
    internal static async Task<IResult> Receive(
        IntegrationInboxRequest request,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        IInboundIntegrationInbox inbox,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (session, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var payload = IntegrationValidation.PayloadFromJsonElement(request.Payload);
        var receipt = await inbox.ReceiveAsync(
            new InboundIntegrationRequest(
                tenantId,
                request.Source ?? "",
                request.ExternalId,
                request.IdempotencyKey,
                payload),
            cancellationToken);

        if (!receipt.Duplicate)
        {
            await TenancySupport.AuditAsync(
                database,
                http,
                tenantId,
                null,
                session.UserId,
                "tenant",
                tenantId,
                "integration.inbox.received",
                nameof(IntegrationInboxMessage),
                receipt.Id,
                null,
                new
                {
                    receipt.Source,
                    receipt.ExternalId,
                    receipt.IdempotencyKey,
                    receipt.PayloadHash,
                    receipt.Status,
                },
                cancellationToken);
        }

        http.SetVersionHeader(receipt.Version);
        var view = IntegrationInboxReceiptView.From(receipt);

        return receipt.Duplicate
            ? Results.Ok(view)
            : Results.Created($"/api/v1/integration/inbox/{receipt.Id}", view);
    }

    internal static async Task<IResult> List(
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var limit = request.Limit();
        var status = IntegrationValidation.QueryString(request, "status")?.ToLowerInvariant();

        if (status is not null && !IntegrationInboxStatuses.IsKnown(status))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_INTEGRATION_INBOX_INVALID,
                "The inbox status is received, processed, or failed.",
                new Dictionary<string, string> { ["status"] = "received, processed, or failed." });
        }

        var from = IntegrationValidation.QueryDate(request, "from");
        var to = IntegrationValidation.QueryDate(request, "to");
        IntegrationValidation.ValidateDateRange(from, to);

        var query = database.IntegrationInboxMessages
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (IntegrationValidation.QueryString(request, "source") is { } source)
        {
            var lower = source.ToLowerInvariant();
            query = query.Where(x => x.Source.ToLower() == lower);
        }

        if (status is not null)
        {
            query = query.Where(x => x.Status == status);
        }

        if (IntegrationValidation.QueryString(request, "externalId") is { } externalId)
        {
            query = query.Where(x => x.ExternalId == externalId);
        }

        if (IntegrationValidation.QueryString(request, "idempotencyKey") is { } idempotencyKey)
        {
            query = query.Where(x => x.IdempotencyKey == idempotencyKey);
        }

        if (from is { } start)
        {
            query = query.Where(x => x.ReceivedAt >= start);
        }

        if (to is { } end)
        {
            query = query.Where(x => x.ReceivedAt <= end);
        }

        if (IntegrationValidation.QueryString(request, "cursor") is { } cursorRaw)
        {
            var (afterAt, afterId) = IntegrationCursor.Decode(cursorRaw);
            query = query.Where(x => x.ReceivedAt < afterAt
                || (x.ReceivedAt == afterAt && x.Id.CompareTo(afterId) < 0));
        }

        var rows = await query
            .OrderByDescending(x => x.ReceivedAt)
            .ThenByDescending(x => x.Id)
            .Take(limit + 1)
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > limit;

        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var nextCursor = hasMore && rows.Count > 0
            ? IntegrationCursor.Encode(rows[^1].ReceivedAt, rows[^1].Id)
            : null;

        return Results.Ok(new PageView<IntegrationInboxMessageView>(
            rows.Select(IntegrationInboxMessageView.From).ToList(),
            new PageMetaView(nextCursor, hasMore)));
    }

    internal static async Task<IResult> Get(
        Guid messageId,
        ClaimsPrincipal principal,
        PlatformDbContext database,
        IScopeAuthorizer authorizer,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = await AuthorizeAsync(principal, authorizer, cancellationToken);
        var message = await database.IntegrationInboxMessages
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == messageId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_INTEGRATION_INBOX_NOT_FOUND, "The inbox message does not exist.");

        http.SetVersionHeader(message.Version);

        return Results.Ok(IntegrationInboxMessageView.From(message));
    }

    private static async Task<(SessionIdentity Session, Guid TenantId)> AuthorizeAsync(
        ClaimsPrincipal principal,
        IScopeAuthorizer authorizer,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(IntegrationValidation.Manage);
        var tenantId = session.RequiredTenantId;
        await authorizer.DemandScope(IntegrationValidation.Manage, ScopeType.Tenant, tenantId, cancellationToken);
        return (session, tenantId);
    }
}
