using ManufacturingWorks.Contracts.Quality;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Rejection = ManufacturingWorks.SharedKernel.Rejection;

namespace ManufacturingWorks.Quality;

public sealed class InspectionGate(QualityDbContext database, IHttpContextAccessor httpContextAccessor) : IInspectionGate
{
    public async Task<InspectionRequirement> RequiresInspection(
        Guid itemId,
        InspectionSourceType sourceType,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var session = QualityRequestContext.Session(httpContextAccessor);
        var tenantId = session.RequiredTenantId;
        var source = QualitySourceTypes.FromContract(sourceType);

        var plan = await QualityPlans.FindActiveAsync(
            database,
            tenantId,
            itemId,
            source,
            legalEntityId,
            cancellationToken);

        return plan is null
            ? new InspectionRequirement(false)
            : new InspectionRequirement(true, plan.Id);
    }
}

internal static class QualityPlans
{
    internal static Task<InspectionPlan?> FindActiveAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid itemId,
        string sourceType,
        Guid legalEntityId,
        CancellationToken cancellationToken) =>
        database.InspectionPlans
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.ItemId == itemId
                && x.SourceType == sourceType
                && x.LegalEntityId == legalEntityId
                && x.Status == QualityStatuses.PlanActive)
            .OrderBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

    internal static async Task<InspectionPlan?> LockAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid planId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.inspection_plans
            WHERE tenant_id = {tenantId} AND id = {planId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.InspectionPlans
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == planId, cancellationToken);
    }

    internal static Task<InspectionPlanRevision?> FindRevisionAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid planId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        database.InspectionPlanRevisions
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.InspectionPlanId == planId && x.Id == revisionId,
                cancellationToken);

    internal static async Task<InspectionPlanRevision?> LockRevisionAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid planId,
        Guid revisionId,
        CancellationToken cancellationToken)
    {
        await database.Database.ExecuteSqlInterpolatedAsync(
            $"""
            SELECT id FROM quality.inspection_plan_revisions
            WHERE tenant_id = {tenantId} AND inspection_plan_id = {planId} AND id = {revisionId}
            FOR UPDATE
            """,
            cancellationToken);

        return await database.InspectionPlanRevisions
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.InspectionPlanId == planId && x.Id == revisionId,
                cancellationToken);
    }

    internal static Task<List<InspectionPlanRevision>> RevisionsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> planIds,
        CancellationToken cancellationToken) =>
        planIds.Count == 0
            ? Task.FromResult(new List<InspectionPlanRevision>())
            : database.InspectionPlanRevisions
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && planIds.Contains(x.InspectionPlanId))
                .OrderBy(x => x.RevisionNumber)
                .ToListAsync(cancellationToken);

    internal static Task<List<InspectionCharacteristic>> CharacteristicsAsync(
        QualityDbContext database,
        Guid tenantId,
        IReadOnlyCollection<Guid> revisionIds,
        CancellationToken cancellationToken) =>
        revisionIds.Count == 0
            ? Task.FromResult(new List<InspectionCharacteristic>())
            : database.InspectionCharacteristics
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && revisionIds.Contains(x.RevisionId))
                .OrderBy(x => x.LineNumber)
                .ToListAsync(cancellationToken);

    internal static Task<bool> IsRevisionPinnedAsync(
        QualityDbContext database,
        Guid tenantId,
        Guid revisionId,
        CancellationToken cancellationToken) =>
        database.Inspections
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.PlanRevisionId == revisionId, cancellationToken);

    internal static int NextRevisionNumber(IEnumerable<InspectionPlanRevision> revisions) =>
        revisions.Select(x => x.RevisionNumber).DefaultIfEmpty(0).Max() + 1;

    internal static InspectionPlanView View(
        InspectionPlan plan,
        IReadOnlyList<InspectionPlanRevision> revisions,
        IReadOnlyList<InspectionCharacteristic> characteristics) => new(
        plan.Id,
        plan.PlanNumber,
        plan.ItemId,
        plan.LegalEntityId,
        plan.SourceType,
        plan.Status,
        plan.CurrentRevisionId,
        revisions
            .Where(x => x.InspectionPlanId == plan.Id)
            .OrderBy(x => x.RevisionNumber)
            .Select(revision => RevisionView(
                revision,
                characteristics.Where(x => x.RevisionId == revision.Id).OrderBy(x => x.LineNumber).ToList()))
            .ToList(),
        plan.Version);

    internal static InspectionPlanRevisionView RevisionView(
        InspectionPlanRevision revision,
        IReadOnlyList<InspectionCharacteristic> characteristics) => new(
        revision.Id,
        revision.InspectionPlanId,
        revision.RevisionNumber,
        revision.SamplingRule,
        characteristics.Select(CharacteristicView).ToList(),
        revision.ActivatedAt,
        revision.CreatedAt);

    private static InspectionCharacteristicView CharacteristicView(InspectionCharacteristic characteristic) => new(
        characteristic.Id,
        characteristic.Code,
        characteristic.Uom,
        QualityFormat.Plain(characteristic.LowerLimit),
        QualityFormat.Plain(characteristic.UpperLimit),
        characteristic.Precision);
}
