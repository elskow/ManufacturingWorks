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
    internal static async Task<IResult> CreateRevision(
        Guid inspectionPlanId,
        CreateInspectionPlanRevisionRequest body,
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
        var now = DateTimeOffset.UtcNow;
        var prepared = InspectionPlanRules.Prepare(body.SamplingRule, body.SampleSize, body.Characteristics);

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var plan = await QualityPlans.LockAsync(database, tenantId, inspectionPlanId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection plan matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.PlanManage, plan.LegalEntityId, cancellationToken);
        request.RequireVersion(plan.Version);

        if (plan.Status != QualityStatuses.PlanActive)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_NOT_ACTIVE,
                "A deactivated inspection plan cannot receive new revisions.",
                new Dictionary<string, string> { ["status"] = plan.Status });
        }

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
            SampleSize = prepared.SampleSize,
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
                    revision.SampleSize,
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
                "The inspection plan revision already exists.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        await auditTrail.Append(
            new AuditEntry(
                "revision-created",
                "InspectionPlan",
                plan.Id,
                plan.LegalEntityId,
                new { revisionId = priorRevisionId, version = priorVersion },
                new { revisionId = revision.Id, revision.RevisionNumber, revision.SamplingRule, revision.SampleSize, version = updatedPlan.Version }),
            cancellationToken);

        context.SetVersionHeader(updatedPlan.Version);
        return Results.Created(
            $"/api/v1/inspection-plans/{plan.Id}",
            QualityPlans.RevisionView(revision, characteristics));
    }

}
