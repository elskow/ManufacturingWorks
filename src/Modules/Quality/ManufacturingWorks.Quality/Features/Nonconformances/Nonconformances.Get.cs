using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Quality;

internal static partial class NonconformanceEndpoints
{
    internal static async Task<IResult> Get(
        Guid nonconformanceId,
        QualityDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        var nonconformance = await NonconformanceViews.FindAsync(database, tenantId, nonconformanceId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No nonconformance matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, nonconformance.LegalEntityId, cancellationToken);

        var dispositions = await NonconformanceViews.DispositionsAsync(
            database,
            tenantId,
            [nonconformance.Id],
            cancellationToken);

        context.SetVersionHeader(nonconformance.Version);
        return Results.Ok(NonconformanceViews.View(nonconformance, dispositions));
    }
}
