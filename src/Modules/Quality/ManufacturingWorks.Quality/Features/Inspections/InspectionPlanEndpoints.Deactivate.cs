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
    internal static async Task<IResult> Deactivate(
        Guid inspectionPlanId,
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

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);

        var plan = await QualityPlans.LockAsync(database, tenantId, inspectionPlanId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection plan matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.PlanManage, plan.LegalEntityId, cancellationToken);
        request.RequireVersion(plan.Version);

        if (plan.Status == QualityStatuses.PlanInactive)
        {
            await transaction.CommitAsync(cancellationToken);
            return Results.Ok(await ViewAsync(database, tenantId, plan, context, cancellationToken));
        }

        var activeInspection = await database.Inspections
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.InspectionPlanId == plan.Id
                    && (x.Status == QualityStatuses.InspectionPending || x.Status == QualityStatuses.InspectionInProgress),
                cancellationToken);

        if (activeInspection)
        {
            throw new Rejection(
                RejectionCodes.QUALITY_PLAN_IN_USE,
                "The inspection plan is referenced by active inspections.",
                new Dictionary<string, string> { ["inspectionPlanId"] = plan.Id.ToString() });
        }

        var priorStatus = plan.Status;
        var priorVersion = plan.Version;
        var updated = plan with
        {
            Status = QualityStatuses.PlanInactive,
            Version = plan.Version + 1,
            UpdatedAt = now,
        };

        database.Entry(plan).CurrentValues.SetValues(updated);

        var eventId = Guid.NewGuid();

        Outbox.Add(
            database,
            Outbox.Create(
                tenantId,
                eventId,
                "InspectionPlanDeactivated",
                new
                {
                    eventId,
                    tenantId,
                    occurredAt = now,
                    inspectionPlanId = updated.Id,
                    updated.PlanNumber,
                    updated.ItemId,
                    updated.LegalEntityId,
                    updated.SourceType,
                    previousStatus = priorStatus,
                    updated.Status,
                },
                now,
                QualityRequestContext.CorrelationId(context)));

        await database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditTrail.Append(
            new AuditEntry(
                "deactivated",
                "InspectionPlan",
                updated.Id,
                updated.LegalEntityId,
                new { status = priorStatus, version = priorVersion },
                new { status = updated.Status, version = updated.Version }),
            cancellationToken);

        return Results.Ok(await ViewAsync(database, tenantId, updated, context, cancellationToken));
    }

    private static async Task<InspectionPlanView> ViewAsync(
        QualityDbContext database,
        Guid tenantId,
        InspectionPlan plan,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var revisions = await QualityPlans.RevisionsAsync(database, tenantId, [plan.Id], cancellationToken);
        var characteristics = await QualityPlans.CharacteristicsAsync(
            database,
            tenantId,
            revisions.Select(x => x.Id).ToList(),
            cancellationToken);
        var pinned = await QualityPlans.IsRevisionPinnedAsync(database, tenantId, plan.CurrentRevisionId, cancellationToken);
        context.SetVersionHeader(plan.Version);
        return QualityPlans.View(plan, revisions, characteristics, pinned);
    }
}
