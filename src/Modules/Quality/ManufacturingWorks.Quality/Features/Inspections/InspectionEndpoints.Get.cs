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
    internal static async Task<IResult> Get(
        Guid inspectionId,
        QualityDbContext database,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        session.Demand(QualityPermissions.Read);
        var tenantId = session.RequiredTenantId;

        var inspection = await InspectionViews.FindAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        var results = await InspectionViews.ResultsAsync(database, tenantId, [inspection.Id], cancellationToken);
        var releases = await InspectionViews.ReleasesAsync(database, tenantId, [inspection.Id], cancellationToken);

        context.SetVersionHeader(inspection.Version);
        return Results.Ok(InspectionViews.View(inspection, results, releases.GetValueOrDefault(inspection.Id)));
    }
}
