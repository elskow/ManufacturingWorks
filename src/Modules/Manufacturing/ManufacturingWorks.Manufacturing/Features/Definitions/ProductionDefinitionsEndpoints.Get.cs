using System.Globalization;
using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Manufacturing;

internal static partial class ProductionDefinitionsEndpoints
{
    internal static async Task<IResult> Get(
        Guid productionDefinitionId,
        ManufacturingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();

        var definition = await ProductionDefinitionQueries.FindAsync(
            database,
            session.RequiredTenantId,
            productionDefinitionId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No production definition matches the identifier.");

        if (definition.LegalEntityId is { } legalEntityId)
        {
            await scopeAuthorizer.Demand(ManufacturingPermissions.Read, legalEntityId, cancellationToken);
        }
        else
        {
            session.Demand(ManufacturingPermissions.Read);
        }

        context.SetVersionHeader(definition.Version);
        return Results.Ok(await ProductionDefinitionQueries.ViewAsync(
            database,
            session.RequiredTenantId,
            productionDefinitionId,
            true,
            cancellationToken));
    }
}
