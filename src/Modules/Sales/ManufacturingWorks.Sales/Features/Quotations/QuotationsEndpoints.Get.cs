using System.Security.Claims;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ManufacturingWorks.Sales;

internal static partial class QuotationsEndpoints
{
    internal static async Task<IResult> Get(
        Guid quotationId,
        SalesDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ClaimsPrincipal principal,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var quotation = await QuotationQueries.FindAsync(
            database,
            session.RequiredTenantId,
            quotationId,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation matches the identifier.");

        await scopeAuthorizer.Demand(SalesPermissions.Read, quotation.LegalEntityId, cancellationToken);

        var revision = await QuotationQueries.CurrentRevisionAsync(
            database,
            session.RequiredTenantId,
            quotation,
            cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "No quotation revision matches the identifier.");
        var lines = await QuotationQueries.LinesAsync(
            database,
            session.RequiredTenantId,
            revision.Id,
            cancellationToken);

        context.SetVersionHeader(quotation.Version);
        return Results.Ok(QuotationQueries.View(quotation, revision, lines));
    }
}
