using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static class CorrectiveActionEndpoints
{
    internal static async Task<IResult> Create(
        CreateCorrectiveActionRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        IMembershipDirectory memberships,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.Demand(QualityPermissions.CapaManage, body.LegalEntityId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        if (body.OwnerId == Guid.Empty || body.DueDate == default)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_OWNER_REQUIRED,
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
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A corrective action requires at least one nonconformance.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "At least one identifier is required." });
        }

        await EnsureOwnerMemberAsync(memberships, tenantId, body.OwnerId, cancellationToken);

        var nonconformanceIds = body.NonconformanceIds.Distinct().ToList();
        var existing = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && nonconformanceIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        if (existing.Count != nonconformanceIds.Count
            || existing.Any(x => x.LegalEntityId != body.LegalEntityId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "One or more nonconformances do not exist for this legal entity.",
                new Dictionary<string, string> { ["nonconformanceIds"] = string.Join(",", nonconformanceIds) });
        }

        if (existing.Any(x => x.Status != QualityStatuses.NonconformanceOpen
            || x.VoidedAt is not null
            || x.VoidReason is not null))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Only open nonconformances can be linked to a corrective action.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "Only open nonconformances are valid." });
        }

        var rootCause = Format.Text(body.RootCause, "rootCause", 1024, false, "PLATFORM_SETTING_VALUE_INVALID");
        var actionTaken = Format.Text(body.ActionTaken, "actionTaken", 1024, false, "PLATFORM_SETTING_VALUE_INVALID");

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

        await auditTrail.Append(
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

        context.SetVersionHeader(correctiveAction.Version);
        return Results.Created(
            $"/api/v1/corrective-actions/{correctiveAction.Id}",
            CorrectiveActionViews.View(correctiveAction, nonconformanceIds));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? ownerId,
        string? status,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        if (legalEntityId is { } scopedLegalEntity)
        {
            await scopeAuthorizer.Demand(QualityPermissions.Read, scopedLegalEntity, cancellationToken);
        }
        else
        {
            session.Demand(QualityPermissions.Read);
        }
        var tenantId = session.RequiredTenantId;
        var limit = request.Limit();
        var cursor = request.Cursor();

        var query = database.CorrectiveActions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }
        else
        {
            var candidateIds = await query.Select(x => x.LegalEntityId).Distinct().ToListAsync(cancellationToken);
            var allowedIds = (await scopeAuthorizer.AllowedLegalEntityIds(
                QualityPermissions.Read,
                candidateIds,
                cancellationToken)).ToHashSet();
            query = query.Where(x => allowedIds.Contains(x.LegalEntityId));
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
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "status must be open or closed.",
                    new Dictionary<string, string> { ["status"] = "open or closed." });
            }

            query = query.Where(x => x.Status == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await Paging.PageAsync(query.OrderBy(x => x.Id),
        limit,
        cancellationToken);

        var links = await CorrectiveActionViews.LinksAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? CursorCodec.Encode(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<CorrectiveActionView>(
            rows.Select(x => CorrectiveActionViews.View(x, links.GetValueOrDefault(x.Id) ?? [])).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid correctiveActionId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var action = await CorrectiveActionViews.FindAsync(database, tenantId, correctiveActionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No corrective action matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, action.LegalEntityId, cancellationToken);

        var links = await CorrectiveActionViews.LinksAsync(database, tenantId, [action.Id], cancellationToken);
        context.SetVersionHeader(action.Version);
        return Results.Ok(CorrectiveActionViews.View(action, links.GetValueOrDefault(action.Id, [])));
    }

    internal static async Task<IResult> Update(
        Guid correctiveActionId,
        UpdateCorrectiveActionRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IMembershipDirectory memberships,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var action = await CorrectiveActionViews.LockAsync(database, tenantId, correctiveActionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No corrective action matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.CapaManage, action.LegalEntityId, cancellationToken);
        request.RequireVersion(action.Version);

        if (action.Status != QualityStatuses.CorrectiveActionOpen)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_ALREADY_CLOSED,
                "A closed corrective action cannot be updated.",
                new Dictionary<string, string> { ["status"] = action.Status });
        }

        var ownerId = body.OwnerId ?? action.OwnerId;
        var dueDate = body.DueDate ?? action.DueDate;

        if (ownerId == Guid.Empty || dueDate == default(DateOnly))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_OWNER_REQUIRED,
                "A corrective action requires an owner and a due date.",
                new Dictionary<string, string>
                {
                    ["ownerId"] = ownerId == Guid.Empty ? "Required." : "Present.",
                    ["dueDate"] = dueDate == default(DateOnly) ? "Required." : "Present.",
                });
        }

        await EnsureOwnerMemberAsync(memberships, tenantId, ownerId, cancellationToken);
        var rootCause = body.RootCause is null
            ? action.RootCause
            : NullIfEmpty(Format.Text(body.RootCause, "rootCause", 1024, false, "PLATFORM_SETTING_VALUE_INVALID"));
        var actionTaken = body.ActionTaken is null
            ? action.ActionTaken
            : NullIfEmpty(Format.Text(body.ActionTaken, "actionTaken", 1024, false, "PLATFORM_SETTING_VALUE_INVALID"));
        var verificationNote = body.VerificationNote is null
            ? action.VerificationNote
            : NullIfEmpty(Format.Text(body.VerificationNote, "verificationNote", 1024, false, "PLATFORM_SETTING_VALUE_INVALID"));

        var links = await database.CorrectiveActionNonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CorrectiveActionId == action.Id)
            .OrderBy(x => x.NonconformanceId)
            .Select(x => x.NonconformanceId)
            .ToListAsync(cancellationToken);

        if (ownerId == action.OwnerId
            && dueDate == action.DueDate
            && rootCause == action.RootCause
            && actionTaken == action.ActionTaken
            && verificationNote == action.VerificationNote)
        {
            await transaction.RollbackAsync(cancellationToken);
            context.SetVersionHeader(action.Version);
            return Results.Ok(CorrectiveActionViews.View(action, links));
        }

        var updated = action with
        {
            OwnerId = ownerId,
            DueDate = dueDate,
            RootCause = rootCause,
            ActionTaken = actionTaken,
            VerificationNote = verificationNote,
            Version = action.Version + 1,
        };

        database.Entry(action).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CorrectiveActionUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    correctiveActionId = action.Id,
                    action.ActionNumber,
                    action.LegalEntityId,
                    updated.OwnerId,
                    updated.DueDate,
                    updated.RootCause,
                    updated.ActionTaken,
                    updated.VerificationNote,
                    nonconformanceIds = links,
                    updatedBy = actorUserId,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "updated",
                "CorrectiveAction",
                action.Id,
                action.LegalEntityId,
                new
                {
                    action.OwnerId,
                    action.DueDate,
                    action.RootCause,
                    action.ActionTaken,
                    action.VerificationNote,
                },
                new
                {
                    updated.OwnerId,
                    updated.DueDate,
                    updated.RootCause,
                    updated.ActionTaken,
                    updated.VerificationNote,
                    updated.Version,
                }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(CorrectiveActionViews.View(updated, links));
    }

    internal static Task<IResult> LinkNonconformance(
        Guid correctiveActionId,
        [FromBody] CorrectiveActionNonconformanceRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        ChangeNonconformanceLinksAsync(
            correctiveActionId,
            body,
            adding: true,
            database,
            scopeAuthorizer,
            auditTrail,
            principal,
            request,
            context,
            cancellationToken);

    internal static Task<IResult> UnlinkNonconformance(
        Guid correctiveActionId,
        [FromBody] CorrectiveActionNonconformanceRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken) =>
        ChangeNonconformanceLinksAsync(
            correctiveActionId,
            body,
            adding: false,
            database,
            scopeAuthorizer,
            auditTrail,
            principal,
            request,
            context,
            cancellationToken);

    private static async Task<IResult> ChangeNonconformanceLinksAsync(
        Guid correctiveActionId,
        CorrectiveActionNonconformanceRequest body,
        bool adding,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;
        var requestedIds = NormalizeNonconformanceIds(body);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var action = await CorrectiveActionViews.LockAsync(database, tenantId, correctiveActionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No corrective action matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.CapaManage, action.LegalEntityId, cancellationToken);
        request.RequireVersion(action.Version);

        if (action.Status != QualityStatuses.CorrectiveActionOpen)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_ALREADY_CLOSED,
                "A closed corrective action cannot change its nonconformance links.",
                new Dictionary<string, string> { ["status"] = action.Status });
        }

        var nonconformances = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && requestedIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        if (nonconformances.Count != requestedIds.Count
            || nonconformances.Any(x => x.LegalEntityId != action.LegalEntityId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "One or more nonconformances do not exist for this legal entity.",
                new Dictionary<string, string> { ["nonconformanceIds"] = string.Join(",", requestedIds) });
        }

        if (nonconformances.Any(x => x.Status != QualityStatuses.NonconformanceOpen))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Only open nonconformances can be linked to or removed from a corrective action.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "Only open nonconformances are valid." });
        }

        var links = await database.CorrectiveActionNonconformances
            .Where(x => x.TenantId == tenantId && x.CorrectiveActionId == action.Id)
            .ToListAsync(cancellationToken);
        var linkedIds = links.Select(x => x.NonconformanceId).ToHashSet();
        var currentIds = linkedIds.OrderBy(x => x).ToList();
        List<Guid> changedIds;
        List<Guid> updatedIds;

        if (adding)
        {
            changedIds = requestedIds.Where(id => !linkedIds.Contains(id)).ToList();

            if (changedIds.Count == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                context.SetVersionHeader(action.Version);
                return Results.Ok(CorrectiveActionViews.View(action, currentIds));
            }

            database.CorrectiveActionNonconformances.AddRange(changedIds.Select(nonconformanceId => new CorrectiveActionNonconformance
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                CorrectiveActionId = action.Id,
                NonconformanceId = nonconformanceId,
            }));
            updatedIds = currentIds.Concat(changedIds).OrderBy(x => x).ToList();
        }
        else
        {
            var removedLinks = links.Where(x => requestedIds.Contains(x.NonconformanceId)).ToList();

            if (removedLinks.Count == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                context.SetVersionHeader(action.Version);
                return Results.Ok(CorrectiveActionViews.View(action, currentIds));
            }

            database.CorrectiveActionNonconformances.RemoveRange(removedLinks);
            changedIds = removedLinks.Select(x => x.NonconformanceId).ToList();
            updatedIds = currentIds.Except(changedIds).OrderBy(x => x).ToList();
        }

        var priorVersion = action.Version;
        var updated = action with { Version = action.Version + 1 };
        database.Entry(action).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "CorrectiveActionUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    correctiveActionId = updated.Id,
                    updated.ActionNumber,
                    updated.LegalEntityId,
                    updated.OwnerId,
                    updated.DueDate,
                    updated.RootCause,
                    updated.ActionTaken,
                    updated.VerificationNote,
                    nonconformanceIds = updatedIds,
                    updatedBy = actorUserId,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                adding ? "nonconformance-linked" : "nonconformance-unlinked",
                "CorrectiveAction",
                updated.Id,
                updated.LegalEntityId,
                new { nonconformanceIds = currentIds, version = priorVersion },
                new { nonconformanceIds = updatedIds, version = updated.Version }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(CorrectiveActionViews.View(updated, updatedIds));
    }

    private static List<Guid> NormalizeNonconformanceIds(CorrectiveActionNonconformanceRequest body)
    {
        var ids = (body.NonconformanceIds ?? [])
            .Concat(body.NonconformanceId is { } single && single != Guid.Empty ? [single] : [])
            .Distinct()
            .ToList();

        if (ids.Count == 0 || ids.Any(id => id == Guid.Empty))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "At least one nonconformance identifier is required.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "At least one identifier is required." });
        }

        return ids;
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    internal static async Task<IResult> Close(
        Guid correctiveActionId,
        CreateCorrectiveActionClosureRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IMembershipDirectory memberships,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpRequest request,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;
        var verificationNote = Format.Text(
            body.VerificationNote,
            "verificationNote",
            1024,
            true,
            "QUALITY_CAPA_VERIFICATION_REQUIRED");

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var action = await CorrectiveActionViews.LockAsync(database, tenantId, correctiveActionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No corrective action matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.CapaManage, action.LegalEntityId, cancellationToken);
        request.RequireVersion(action.Version);

        if (action.Status != QualityStatuses.CorrectiveActionOpen)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_ALREADY_CLOSED,
                "The corrective action is already closed.",
                new Dictionary<string, string> { ["status"] = action.Status });
        }

        if (action.OwnerId == Guid.Empty || action.DueDate == default)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_OWNER_REQUIRED,
                "A corrective action requires an owner and a due date before closure.",
                new Dictionary<string, string> { ["ownerId"] = "Required.", ["dueDate"] = "Required." });
        }

        await EnsureOwnerMemberAsync(memberships, tenantId, action.OwnerId, cancellationToken);

        var links = await database.CorrectiveActionNonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.CorrectiveActionId == action.Id)
            .OrderBy(x => x.NonconformanceId)
            .Select(x => x.NonconformanceId)
            .ToListAsync(cancellationToken);

        if (links.Count == 0)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "A corrective action requires at least one open nonconformance before closure.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "At least one open nonconformance is required." });
        }

        var linkedNonconformances = await database.Nonconformances
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && links.Contains(x.Id))
            .ToListAsync(cancellationToken);

        if (linkedNonconformances.Count != links.Count
            || linkedNonconformances.Any(x => x.LegalEntityId != action.LegalEntityId))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "One or more linked nonconformances do not exist for this legal entity.",
                new Dictionary<string, string> { ["nonconformanceIds"] = string.Join(",", links) });
        }

        if (linkedNonconformances.Any(x => x.Status != QualityStatuses.NonconformanceOpen
            || x.VoidedAt is not null
            || x.VoidReason is not null))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "Every linked nonconformance must be open before the corrective action closes.",
                new Dictionary<string, string> { ["nonconformanceIds"] = "Only open nonconformances are valid." });
        }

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
                    verificationNoteRef = verificationNote,
                    closedBy = actorUserId,
                    closedAt = now,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "closed",
                "CorrectiveAction",
                action.Id,
                action.LegalEntityId,
                new { status = priorStatus, verificationNote = priorNote },
                new { status = updated.Status, verificationNote, closedAt = now }),
            cancellationToken);

        context.SetVersionHeader(updated.Version);
        return Results.Ok(CorrectiveActionViews.View(updated, links));
    }

    private static async Task EnsureOwnerMemberAsync(
        IMembershipDirectory memberships,
        Guid tenantId,
        Guid ownerId,
        CancellationToken cancellationToken)
    {
        if (ownerId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_CAPA_OWNER_REQUIRED,
                "A corrective action requires an owner.",
                new Dictionary<string, string> { ["ownerId"] = "Required." });
        }

        if (await memberships.FindActiveMembershipIdAsync(tenantId, ownerId, cancellationToken) is null)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                "No active tenant member matches the corrective action owner.",
                new Dictionary<string, string> { ["ownerId"] = ownerId.ToString() });
        }
    }
}
