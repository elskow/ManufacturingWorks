using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal static class SupplierProfileGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var profile = await PartnerProfileWrite.RequireSupplierProfile(
            database,
            tenantId,
            partnerId,
            legalEntityId,
            cancellationToken);

        httpContext.SetVersionHeader(profile.Version);
        return Results.Ok(await PartnerProfileWrite.SupplierView(database, tenantId, profile, cancellationToken));
    }
}
