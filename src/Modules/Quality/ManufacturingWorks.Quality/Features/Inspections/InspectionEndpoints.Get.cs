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
        IScopeAuthorizer scopeAuthorizer,
        IItemCatalog items,
        IUomConverter uomConverter,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        var inspection = await InspectionViews.FindAsync(database, tenantId, inspectionId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No inspection matches the identifier.");

        await scopeAuthorizer.Demand(QualityPermissions.Read, inspection.LegalEntityId, cancellationToken);

        var results = await InspectionViews.ResultsAsync(database, tenantId, [inspection.Id], cancellationToken);
        var amendments = await InspectionViews.AmendmentsAsync(database, tenantId, [inspection.Id], cancellationToken);
        var equipmentCodes = await InspectionViews.EquipmentCodesAsync(database, tenantId, results, cancellationToken);
        var characteristicCounts = await InspectionViews.CharacteristicCountsAsync(
            database,
            tenantId,
            [inspection.PlanRevisionId],
            cancellationToken);
        var releaseContexts = await InspectionViews.ReleaseContextAsync(tenantId, [inspection], items, uomConverter, cancellationToken);
        var releaseContext = releaseContexts.GetValueOrDefault(inspection.Id);
        IReadOnlySet<Guid> fullyReleased = releaseContext?.FullyReleased == true
            ? new HashSet<Guid> { inspection.Id }
            : new HashSet<Guid>();
        var releases = await InspectionViews.ReleasesAsync(database, tenantId, [inspection.Id], fullyReleased, cancellationToken);

        context.SetVersionHeader(inspection.Version);
        return Results.Ok(InspectionViews.View(
            inspection,
            results,
            characteristicCounts.GetValueOrDefault(inspection.PlanRevisionId),
            releases.GetValueOrDefault(inspection.Id),
            releaseContext?.BaseUom,
            equipmentCodes,
            amendments));
    }
}
