using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Quality;

internal static class CorrectiveActionViews
{
    internal static Task<CorrectiveAction?> FindAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid correctiveActionId,
        CancellationToken cancellationToken) =>
        database.CorrectiveActions
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == correctiveActionId, cancellationToken);

    internal static async Task<CorrectiveAction?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid correctiveActionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.corrective_actions
            WHERE tenant_id = {tenantId} AND id = {correctiveActionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.CorrectiveActions
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == correctiveActionId, cancellationToken);
    }

    internal static async Task<Dictionary<Guid, List<Guid>>> LinksAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> correctiveActionIds,
        CancellationToken cancellationToken)
    {
        if (correctiveActionIds.Count == 0)
        {
            return [];
        }

        var links = await database.CorrectiveActionNonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && correctiveActionIds.Contains(x.CorrectiveActionId))
            .OrderBy(x => x.NonconformanceId)
            .ToListAsync(cancellationToken);

        return links
            .GroupBy(x => x.CorrectiveActionId)
            .ToDictionary(
                x => x.Key,
                x => x.Select(link => link.NonconformanceId).ToList());
    }

    internal static CorrectiveActionView View(
        CorrectiveAction action,
        IReadOnlyList<Guid> nonconformanceIds) => new(
        action.Id,
        action.ActionNumber,
        action.LegalEntityId,
        action.OwnerId,
        action.DueDate,
        action.Status,
        action.RootCause,
        action.ActionTaken,
        action.VerificationNote,
        nonconformanceIds,
        action.ClosedAt,
        action.Version);
}

internal static class CorrectiveActionEndpoints
{
    internal static async Task<IResult> Create(
        CreateCorrectiveActionRequest body,
        QualityDbContext database,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.PlanManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>());
        var now = DateTimeOffset.UtcNow;

        QualityFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        if (body.OwnerId == Guid.Empty || body.DueDate == default)
        {
            throw new Rejection(
                "QUALITY_CAPA_OWNER_REQUIRED",
                "A corrective action requires an owner and a due date.",
                new Dictionary<string, string>
                {
                    ["ownerId"] = body.OwnerId == Guid.Empty ? "Required." : "Present.",
                    ["dueDate"] = body.DueDate == default ? "Required." : "Present.",
                });
        }

        if (body.NonconformanceIds is not { Count: > 0 })
        {
            throw new Rejection(
                "PLATFORM_SETTING_VALUE_INVALID",
                "A corrective action requires at least one nonconformance.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "At least one identifier is required." });
        }

        var nonconformanceIds = body.NonconformanceIds.Distinct().ToList();
        var existing = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && nonconformanceIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        if (existing.Count != nonconformanceIds.Count
            || existing.Any(x => x.LegalEntityId != body.LegalEntityId))
        {
            throw new Rejection(
                "PLATFORM_RESOURCE_NOT_FOUND",
                "One or more nonconformances do not exist for this legal entity.",
                new Dictionary<string, string> { ["nonconformanceIds"] = string.Join(",", nonconformanceIds) });
        }

        var rootCause = QualityFormat.Text(body.RootCause, "rootCause", 1024, false, "PLATFORM_SETTING_VALUE_INVALID");
        var actionTaken = QualityFormat.Text(body.ActionTaken, "actionTaken", 1024, false, "PLATFORM_SETTING_VALUE_INVALID");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var number = (await numbering.Allocate(
            new DocumentNumberRequest(QualityNumbers.Module, QualityNumbers.CorrectiveAction, body.LegalEntityId),
            cancellationToken)).Value;

        var correctiveAction = new CorrectiveAction
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            ActionNumber = number,
            OwnerId = body.OwnerId,
            DueDate = body.DueDate,
            Status = QualityStatuses.CorrectiveActionOpen,
            RootCause = rootCause.Length == 0 ? null : rootCause,
            ActionTaken = actionTaken.Length == 0 ? null : actionTaken,
            VerificationNote = null,
            CreatedAt = now,
            ClosedAt = null,
            Version = 1,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
        };

        var links = nonconformanceIds.Select(nonconformanceId => new CorrectiveActionNonconformance
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            CorrectiveActionId = correctiveAction.Id,
            NonconformanceId = nonconformanceId,
        }).ToList();

        database.CorrectiveActions.Add(correctiveAction);
        database.CorrectiveActionNonconformances.AddRange(links);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CorrectiveActionOpened",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    correctiveActionId = correctiveAction.Id,
                    correctiveAction.ActionNumber,
                    correctiveAction.LegalEntityId,
                    correctiveAction.OwnerId,
                    correctiveAction.DueDate,
                    nonconformanceIds,
                    correctiveAction.Status,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                "opened",
                "CorrectiveAction",
                correctiveAction.Id,
                correctiveAction.LegalEntityId,
                null,
                new
                {
                    correctiveAction.ActionNumber,
                    correctiveAction.OwnerId,
                    correctiveAction.DueDate,
                    nonconformanceIds,
                }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{correctiveAction.Version}\"";
        return Results.Created(
            $"/api/v1/corrective-actions/{correctiveAction.Id}",
            CorrectiveActionViews.View(correctiveAction, nonconformanceIds));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? ownerId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = QualityRequest.Limit(request);
        var cursor = QualityRequest.Cursor(request);

        var query = database.CorrectiveActions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (ownerId is { } owner)
        {
            query = query.Where(x => x.OwnerId == owner);
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalized = status.Trim().ToLowerInvariant();

            if (normalized is not (QualityStatuses.CorrectiveActionOpen or QualityStatuses.CorrectiveActionClosed))
            {
                throw new Rejection(
                    "PLATFORM_SETTING_VALUE_INVALID",
                    "status must be open or closed.",
                    new Dictionary<string, string> { ["status"] = "open or closed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await QualityPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var links = await CorrectiveActionViews.LinksAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? QualityRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<CorrectiveActionView>(
            rows.Select(x => CorrectiveActionViews.View(x, links.GetValueOrDefault(x.Id) ?? [])).ToList(),
            page));
    }

    internal static async Task<IResult> Close(
        Guid correctiveActionId,
        CreateCorrectiveActionClosureRequest body,
        QualityDbContext database,
        IServiceProvider services,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.PlanManage);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>());
        var now = DateTimeOffset.UtcNow;
        var verificationNote = QualityFormat.Text(
            body.VerificationNote,
            "verificationNote",
            1024,
            true,
            "QUALITY_CAPA_VERIFICATION_REQUIRED");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var action = await CorrectiveActionViews.LockAsync(database, tenantId, correctiveActionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No corrective action matches the identifier.");

        QualityRequest.RequireVersion(request, action.Version);

        if (action.OwnerId == Guid.Empty || action.DueDate == default)
        {
            throw new Rejection(
                "QUALITY_CAPA_OWNER_REQUIRED",
                "A corrective action requires an owner and a due date before closure.",
                new Dictionary<string, string> { ["ownerId"] = "Required.", ["dueDate"] = "Required." });
        }

        if (action.Status != QualityStatuses.CorrectiveActionOpen)
        {
            throw new Rejection(
                "QUALITY_CAPA_ALREADY_CLOSED",
                "The corrective action is already closed.",
                new Dictionary<string, string> { ["status"] = action.Status });
        }

        var links = await database.CorrectiveActionNonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CorrectiveActionId == action.Id)
            .OrderBy(x => x.NonconformanceId)
            .Select(x => x.NonconformanceId)
            .ToListAsync(cancellationToken);

        var priorStatus = action.Status;
        var priorNote = action.VerificationNote;

        var updated = action with
        {
            Status = QualityStatuses.CorrectiveActionClosed,
            VerificationNote = verificationNote,
            ClosedAt = now,
            Version = action.Version + 1,
        };

        database.Entry(action).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CorrectiveActionClosed",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    correctiveActionId = action.Id,
                    action.ActionNumber,
                    action.LegalEntityId,
                    action.OwnerId,
                    action.DueDate,
                    nonconformanceIds = links,
                    verificationNote,
                    closedBy = actorUserId,
                    closedAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                "closed",
                "CorrectiveAction",
                action.Id,
                action.LegalEntityId,
                new { status = priorStatus, verificationNote = priorNote },
                new { status = updated.Status, verificationNote, closedAt = now }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updated.Version}\"";
        return Results.Ok(CorrectiveActionViews.View(updated, links));
    }
}
