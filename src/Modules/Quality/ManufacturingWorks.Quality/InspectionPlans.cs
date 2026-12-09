using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Quality;

internal static class InspectionPlanEndpoints
{
    internal static async Task<IResult> Create(
        CreateInspectionPlanRequest body,
        QualityDbContext database,
        IItemCatalog items,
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
        var now = DateTimeOffset.UtcNow;

        QualityFormat.EnsureIdentifier(body.ItemId, "itemId");
        QualityFormat.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var item = await items.Get(body.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                "QUALITY_ITEM_INACTIVE",
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        await items.GetCompanySettings(body.ItemId, body.LegalEntityId, cancellationToken);

        var sourceType = QualitySourceTypes.EnsureKnown(body.SourceType, "QUALITY_PLAN_SOURCE_INVALID");
        var prepared = InspectionPlanRules.Prepare(body.SamplingRule, body.Characteristics);

        var existing = await QualityPlans.FindActiveAsync(
            database,
            tenantId,
            body.ItemId,
            sourceType,
            body.LegalEntityId,
            cancellationToken);

        if (existing is not null)
        {
            throw new Rejection(
                "QUALITY_PLAN_CONFLICT",
                "An active inspection plan already covers this item, source type, and legal entity.",
                new Dictionary<string, string> { ["inspectionPlanId"] = existing.Id.ToString() });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var planNumber = (await numbering.Allocate(
            new DocumentNumberRequest(QualityNumbers.Module, QualityNumbers.InspectionPlan, body.LegalEntityId),
            cancellationToken)).Value;

        var plan = new InspectionPlan
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = body.LegalEntityId,
            ItemId = body.ItemId,
            PlanNumber = planNumber,
            SourceType = sourceType,
            Status = QualityStatuses.PlanActive,
            CurrentRevisionId = Guid.NewGuid(),
            Version = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var revision = new InspectionPlanRevision
        {
            Id = plan.CurrentRevisionId,
            TenantId = tenantId,
            InspectionPlanId = plan.Id,
            RevisionNumber = 1,
            SamplingRule = prepared.SamplingRule,
            Version = 1,
            ActivatedAt = now,
            CreatedAt = now,
        };

        var characteristics = Characteristics(tenantId, revision.Id, prepared.Characteristics);

        database.InspectionPlans.Add(plan);
        database.InspectionPlanRevisions.Add(revision);
        database.InspectionCharacteristics.AddRange(characteristics);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionPlanCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionPlanId = plan.Id,
                    plan.PlanNumber,
                    plan.ItemId,
                    plan.LegalEntityId,
                    plan.SourceType,
                    revisionId = revision.Id,
                    revision.RevisionNumber,
                    characteristicCount = characteristics.Count,
                },
                now,
                QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (QualityErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "QUALITY_PLAN_CONFLICT",
                "An active inspection plan already covers this item, source type, and legal entity.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                "created",
                "InspectionPlan",
                plan.Id,
                plan.LegalEntityId,
                null,
                new
                {
                    plan.PlanNumber,
                    plan.ItemId,
                    plan.SourceType,
                    revisionId = revision.Id,
                    characteristicCount = characteristics.Count,
                }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{plan.Version}\"";
        return Results.Created(
            $"/api/v1/inspection-plans/{plan.Id}",
            QualityPlans.View(plan, [revision], characteristics));
    }

    internal static async Task<IResult> List(
        QualityDbContext database,
        ClaimsPrincipal principal,
        HttpRequest request,
        Guid? legalEntityId,
        Guid? itemId,
        string? sourceType,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Read);
        var tenantId = session.RequiredTenantId;
        var limit = QualityRequest.Limit(request);
        var cursor = QualityRequest.Cursor(request);

        var query = database.InspectionPlans
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (legalEntityId is { } entity)
        {
            query = query.Where(x => x.LegalEntityId == entity);
        }

        if (itemId is { } item)
        {
            query = query.Where(x => x.ItemId == item);
        }

        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            var normalized = QualitySourceTypes.EnsureKnown(sourceType, "QUALITY_PLAN_SOURCE_INVALID");
            query = query.Where(x => x.SourceType == normalized);
        }

        if (cursor is { } after)
        {
            query = query.Where(x => x.Id > after);
        }

        var (rows, hasMore) = await QualityPaging.PageAsync(
            query.OrderBy(x => x.Id),
            limit,
            cancellationToken);

        var revisions = await QualityPlans.RevisionsAsync(
            database,
            tenantId,
            rows.Select(x => x.Id).ToList(),
            cancellationToken);
        var characteristics = await QualityPlans.CharacteristicsAsync(
            database,
            tenantId,
            revisions.Select(x => x.Id).ToList(),
            cancellationToken);

        var page = new PageMetaView(
            hasMore && rows.Count > 0 ? QualityRequest.EncodeCursor(rows[^1].Id) : null,
            hasMore);

        return Results.Ok(new PageView<InspectionPlanView>(
            rows.Select(x => QualityPlans.View(x, revisions, characteristics)).ToList(),
            page));
    }

    internal static async Task<IResult> Get(
        Guid inspectionPlanId,
        QualityDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var plan = await database.InspectionPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == inspectionPlanId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection plan matches the identifier.");

        var revisions = await QualityPlans.RevisionsAsync(database, tenantId, [plan.Id], cancellationToken);
        var characteristics = await QualityPlans.CharacteristicsAsync(
            database,
            tenantId,
            revisions.Select(x => x.Id).ToList(),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{plan.Version}\"";
        return Results.Ok(QualityPlans.View(plan, revisions, characteristics));
    }

    internal static async Task<IResult> CreateRevision(
        Guid inspectionPlanId,
        CreateInspectionPlanRevisionRequest body,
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
        var now = DateTimeOffset.UtcNow;
        var prepared = InspectionPlanRules.Prepare(body.SamplingRule, body.Characteristics);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var plan = await QualityPlans.LockAsync(database, tenantId, inspectionPlanId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection plan matches the identifier.");

        QualityRequest.RequireVersion(request, plan.Version);

        var existingRevisions = await database.InspectionPlanRevisions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.InspectionPlanId == plan.Id)
            .ToListAsync(cancellationToken);

        var revision = new InspectionPlanRevision
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            InspectionPlanId = plan.Id,
            RevisionNumber = QualityPlans.NextRevisionNumber(existingRevisions),
            SamplingRule = prepared.SamplingRule,
            Version = 1,
            ActivatedAt = now,
            CreatedAt = now,
        };

        var characteristics = Characteristics(tenantId, revision.Id, prepared.Characteristics);
        var updatedPlan = plan with
        {
            CurrentRevisionId = revision.Id,
            Version = plan.Version + 1,
            UpdatedAt = now,
        };

        var priorRevisionId = plan.CurrentRevisionId;
        var priorVersion = plan.Version;

        database.Entry(plan).CurrentValues.SetValues(updatedPlan);
        database.InspectionPlanRevisions.Add(revision);
        database.InspectionCharacteristics.AddRange(characteristics);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionPlanRevisionCreated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionPlanId = plan.Id,
                    revisionId = revision.Id,
                    revision.RevisionNumber,
                    revision.SamplingRule,
                    characteristicCount = characteristics.Count,
                },
                now,
                QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (QualityErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                "QUALITY_PLAN_CONFLICT",
                "The inspection plan revision already exists.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                "revision-created",
                "InspectionPlan",
                plan.Id,
                plan.LegalEntityId,
                new { revisionId = priorRevisionId, version = priorVersion },
                new { revisionId = revision.Id, revision.RevisionNumber, version = updatedPlan.Version }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updatedPlan.Version}\"";
        return Results.Created(
            $"/api/v1/inspection-plans/{plan.Id}",
            QualityPlans.RevisionView(revision, characteristics));
    }

    internal static async Task<IResult> UpdateRevision(
        Guid inspectionPlanId,
        Guid revisionId,
        CreateInspectionPlanRevisionRequest body,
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
        var now = DateTimeOffset.UtcNow;
        var prepared = InspectionPlanRules.Prepare(body.SamplingRule, body.Characteristics);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var plan = await QualityPlans.LockAsync(database, tenantId, inspectionPlanId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection plan matches the identifier.");

        QualityRequest.RequireVersion(request, plan.Version);

        var revision = await QualityPlans.LockRevisionAsync(database, tenantId, plan.Id, revisionId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "No inspection plan revision matches the identifier.");

        if (plan.CurrentRevisionId != revision.Id
            || await QualityPlans.IsRevisionPinnedAsync(database, tenantId, revision.Id, cancellationToken))
        {
            throw new Rejection(
                "QUALITY_PLAN_REVISION_LOCKED",
                "A pinned or superseded inspection plan revision cannot be changed.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        await database.InspectionCharacteristics
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ExecuteDeleteAsync(cancellationToken);

        var characteristics = Characteristics(tenantId, revision.Id, prepared.Characteristics);
        var priorSamplingRule = revision.SamplingRule;

        var updatedRevision = revision with
        {
            SamplingRule = prepared.SamplingRule,
            Version = revision.Version + 1,
        };
        var updatedPlan = plan with
        {
            Version = plan.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(revision).CurrentValues.SetValues(updatedRevision);
        database.Entry(plan).CurrentValues.SetValues(updatedPlan);
        database.InspectionCharacteristics.AddRange(characteristics);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionPlanRevisionUpdated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionPlanId = plan.Id,
                    revisionId = revision.Id,
                    revision.RevisionNumber,
                    characteristicCount = characteristics.Count,
                },
                now,
                QualityRequestContext.CorrelationId(services.GetRequiredService<IHttpContextAccessor>())));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await QualityAudit.AppendAsync(
            services,
            new AuditEntry(
                "revision-updated",
                "InspectionPlan",
                plan.Id,
                plan.LegalEntityId,
                new { revisionId = revision.Id, samplingRule = priorSamplingRule },
                new { revisionId = revision.Id, samplingRule = updatedRevision.SamplingRule, characteristicCount = characteristics.Count }),
            cancellationToken);

        context.Response.Headers.ETag = $"\"{updatedPlan.Version}\"";
        return Results.Ok(QualityPlans.RevisionView(updatedRevision, characteristics));
    }

    private static List<InspectionCharacteristic> Characteristics(
        Guid tenantId,
        Guid revisionId,
        IReadOnlyList<PreparedCharacteristic> prepared) =>
        prepared.Select(x => new InspectionCharacteristic
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            RevisionId = revisionId,
            LineNumber = x.LineNumber,
            Code = x.Code,
            Uom = x.Uom,
            LowerLimit = x.LowerLimit,
            UpperLimit = x.UpperLimit,
            Precision = x.Precision,
        }).ToList();
}
