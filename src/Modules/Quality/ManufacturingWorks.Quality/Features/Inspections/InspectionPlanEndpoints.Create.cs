using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionPlanEndpoints
{
    internal static async Task<IResult> Create(
        CreateInspectionPlanRequest body,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        await scopeAuthorizer.Demand(QualityPermissions.PlanManage, body.LegalEntityId, cancellationToken);
        var tenantId = session.RequiredTenantId;
        var now = DateTimeOffset.UtcNow;

        Format.EnsureIdentifier(body.ItemId, "itemId");
        Format.EnsureIdentifier(body.LegalEntityId, "legalEntityId");

        var entity = await legalEntities.Get(body.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var item = await items.Get(tenantId, body.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        await items.GetCompanySettings(tenantId, body.ItemId, body.LegalEntityId, cancellationToken);

        var sourceType = QualitySourceTypes.EnsureKnown(body.SourceType, "QUALITY_PLAN_SOURCE_INVALID");
        var prepared = InspectionPlanRules.Prepare(body.SamplingRule, body.SampleSize, body.Characteristics);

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
                RejectionCodes.QUALITY_PLAN_CONFLICT,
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
            SampleSize = prepared.SampleSize,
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
                    samplingRule = revision.SamplingRule,
                    sampleSize = revision.SampleSize,
                    characteristicCount = characteristics.Count,
                },
                now,
                QualityRequestContext.CorrelationId(context)));

        try
        {
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CONFLICT,
                "An active inspection plan already covers this item, source type, and legal entity.",
                new Dictionary<string, string> { ["itemId"] = body.ItemId.ToString() });
        }

        await auditTrail.Append(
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
                    samplingRule = revision.SamplingRule,
                    sampleSize = revision.SampleSize,
                    characteristicCount = characteristics.Count,
                }),
            cancellationToken);

        context.SetVersionHeader(plan.Version);
        return Results.Created(
            $"/api/v1/inspection-plans/{plan.Id}",
            QualityPlans.View(plan, [revision], characteristics, false));
    }

}
