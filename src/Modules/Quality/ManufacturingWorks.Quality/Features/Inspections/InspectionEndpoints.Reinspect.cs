using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class InspectionEndpoints
{
    internal static async Task<IResult> Reinspect(
        Guid inspectionId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IUomConverter uomConverter,
        ILegalEntityDirectory legalEntities,
        IDocumentNumbering numbering,
        IAuditTrail auditTrail,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var actorUserId = session.UserId;
        var correlationId = QualityRequestContext.CorrelationId(context);
        var now = DateTimeOffset.UtcNow;

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var original = await InspectionViews.LockAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.InspectionRecord, original.LegalEntityId, cancellationToken);

        if (original.Status is not (QualityStatuses.InspectionPassed or QualityStatuses.InspectionFailed))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_REINSPECTION_NOT_ALLOWED,
                "Only a completed inspection can be re-inspected.",
                new Dictionary<string, string> { ["status"] = original.Status });
        }

        var hasOpenReinspection = await database.Inspections
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.ReinspectionOfInspectionId == original.Id
                    && (x.Status == QualityStatuses.InspectionPending
                        || x.Status == QualityStatuses.InspectionInProgress),
                cancellationToken);

        if (hasOpenReinspection)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_REINSPECTION_NOT_ALLOWED,
                "The inspection already has an open re-inspection.",
                new Dictionary<string, string> { ["status"] = "re-inspection open" });
        }

        var entity = await legalEntities.Get(original.LegalEntityId, cancellationToken);
        QualityFormat.EnsureActive(entity);

        var item = await items.Get(tenantId, original.ItemId, cancellationToken);

        if (!item.IsActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_ITEM_INACTIVE,
                $"The item {item.Code} is inactive.",
                new Dictionary<string, string> { ["itemId"] = original.ItemId.ToString() });
        }

        await items.GetCompanySettings(tenantId, original.ItemId, original.LegalEntityId, cancellationToken);

        var plan = await database.InspectionPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.Id == original.InspectionPlanId,
                cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "The inspection plan no longer exists.",
                new Dictionary<string, string> { ["inspectionPlanId"] = original.InspectionPlanId.ToString() });

        if (plan.Status != QualityStatuses.PlanActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "The inspection plan is not active.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        if (plan.ItemId != original.ItemId
            || plan.LegalEntityId != original.LegalEntityId
            || plan.SourceType != original.SourceType)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_REINSPECTION_SCOPE_INVALID,
                "The inspection plan does not cover the original item, legal entity, and source type.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        var revisionId = plan.CurrentRevisionId == original.PlanRevisionId
            ? original.PlanRevisionId
            : plan.CurrentRevisionId;
        var revision = await QualityPlans.FindRevisionAsync(
            database,
            tenantId,
            plan.Id,
            revisionId,
            cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "The inspection plan has no active revision.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });

        var characteristicCount = await database.InspectionCharacteristics
            .AsNoTracking()
            .CountAsync(
                x => x.TenantId == tenantId && x.RevisionId == revision.Id,
                cancellationToken);

        if (characteristicCount == 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_CHARACTERISTIC_REQUIRED,
                "The pinned inspection plan revision has no characteristics.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        if (original.Quantity is not { } quantity || quantity <= 0)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_QUANTITY_INVALID,
                "The inspection has no positive quantity to re-inspect.",
                new Dictionary<string, string> { ["quantity"] = "Required." });
        }

        var inspectionNumber = (await numbering.Allocate(
            new DocumentNumberRequest(
                QualityNumbers.Module,
                QualityNumbers.Inspection,
                original.LegalEntityId),
            cancellationToken)).Value;

        var inspection = new Inspection
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            LegalEntityId = original.LegalEntityId,
            ItemId = original.ItemId,
            InspectionNumber = inspectionNumber,
            InspectionPlanId = plan.Id,
            PlanRevisionId = revision.Id,
            SourceType = original.SourceType,
            SourceEventId = original.SourceEventId,
            SourceDocumentId = original.SourceDocumentId,
            ReinspectionOfInspectionId = original.Id,
            LotId = original.LotId,
            Quantity = quantity,
            Uom = original.Uom,
            ReleasedQuantity = 0,
            SampleCount = revision.SampleSize ?? 1,
            Status = QualityStatuses.InspectionPending,
            InspectorId = null,
            OpenedAt = now,
            CompletedAt = null,
            Version = 1,
            ActorUserId = actorUserId,
            CorrelationId = correlationId,
        };

        database.Inspections.Add(inspection);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionOpened",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionId = inspection.Id,
                    inspection.InspectionNumber,
                    inspection.SourceType,
                    sourceEventId = inspection.SourceEventId,
                    inspection.SourceDocumentId,
                    reinspectionOfInspectionId = original.Id,
                    reinspectionOfInspectionNumber = original.InspectionNumber,
                    inspection.LegalEntityId,
                    inspection.ItemId,
                    inspection.LotId,
                    inspection.InspectionPlanId,
                    inspection.PlanRevisionId,
                    inspection.Status,
                    inspection.Quantity,
                    inspection.Uom,
                    inspection.SampleCount,
                },
                now,
                correlationId));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "re-inspected",
                "Inspection",
                inspection.Id,
                inspection.LegalEntityId,
                null,
                new
                {
                    inspection.InspectionNumber,
                    reinspectionOfInspectionId = original.Id,
                    reinspectionOfInspectionNumber = original.InspectionNumber,
                    inspection.InspectionPlanId,
                    inspection.PlanRevisionId,
                    inspection.SampleCount,
                }),
            cancellationToken);

        context.SetVersionHeader(inspection.Version);
        return Results.Created(
            $"/api/v1/inspections/{inspection.Id}",
            await InspectionViews.LoadViewAsync(
                database,
                items,
                uomConverter,
                tenantId,
                inspection,
                cancellationToken));
    }
}
