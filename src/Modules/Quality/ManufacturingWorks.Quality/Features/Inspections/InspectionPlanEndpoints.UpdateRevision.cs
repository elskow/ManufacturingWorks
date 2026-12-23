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
    internal static async Task<IResult> UpdateRevision(
        Guid inspectionPlanId,
        Guid revisionId,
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
                "A deactivated inspection plan cannot have its revisions edited.",
                new Dictionary<string, string> { ["status"] = plan.Status });
        }

        var revision = await QualityPlans.LockRevisionAsync(database, tenantId, plan.Id, revisionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection plan revision matches the identifier.");

        if (plan.CurrentRevisionId != revision.Id
            || await QualityPlans.IsRevisionPinnedAsync(database, tenantId, revision.Id, cancellationToken))
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_REVISION_LOCKED,
                "A pinned or superseded inspection plan revision cannot be changed.",
                new Dictionary<string, string> { ["revisionId"] = revision.Id.ToString() });
        }

        await database.InspectionCharacteristics
            .Where(x => x.TenantId == tenantId && x.RevisionId == revision.Id)
            .ExecuteDeleteAsync(cancellationToken);

        var characteristics = Characteristics(tenantId, revision.Id, prepared.Characteristics);
        var priorSamplingRule = revision.SamplingRule;
        var priorSampleSize = revision.SampleSize;

        var updatedRevision = revision with
        {
            SamplingRule = prepared.SamplingRule,
            SampleSize = prepared.SampleSize,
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
                    samplingRule = updatedRevision.SamplingRule,
                    sampleSize = updatedRevision.SampleSize,
                    characteristicCount = characteristics.Count,
                },
                now,
                QualityRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "revision-updated",
                "InspectionPlan",
                plan.Id,
                plan.LegalEntityId,
                new { revisionId = revision.Id, samplingRule = priorSamplingRule, sampleSize = priorSampleSize },
                new { revisionId = revision.Id, samplingRule = updatedRevision.SamplingRule, sampleSize = updatedRevision.SampleSize, characteristicCount = characteristics.Count }),
            cancellationToken);

        context.SetVersionHeader(updatedPlan.Version);
        return Results.Ok(QualityPlans.RevisionView(updatedRevision, characteristics));
    }

}
