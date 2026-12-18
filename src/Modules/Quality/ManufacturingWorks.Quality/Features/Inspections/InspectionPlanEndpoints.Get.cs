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
    internal static async Task<IResult> Get(
        Guid inspectionPlanId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var plan = await database.InspectionPlans
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Id == inspectionPlanId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection plan matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, plan.LegalEntityId, cancellationToken);

        var revisions = await QualityPlans.RevisionsAsync(database, tenantId, [plan.Id], cancellationToken);
        var characteristics = await QualityPlans.CharacteristicsAsync(
            database,
            tenantId,
            revisions.Select(x => x.Id).ToList(),
            cancellationToken);

        var pinned = await QualityPlans.IsRevisionPinnedAsync(database, tenantId, plan.CurrentRevisionId, cancellationToken);

        context.SetVersionHeader(plan.Version);
        return Results.Ok(QualityPlans.View(plan, revisions, characteristics, pinned));
    }

}
