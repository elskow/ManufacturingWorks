using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal static class CustomerProfileGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid partnerId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.PartnerRead);

        await MasterDataSupport.RequirePartner(database, tenantId, partnerId, cancellationToken);

        var profile = await PartnerProfileWrite.RequireCustomerProfile(
            database,
            tenantId,
            partnerId,
            legalEntityId,
            cancellationToken);
        await MasterDataSupport.AuthorizeLegalEntity(
            legalEntities,
            scopeAuthorizer,
            tenantId,
            profile.LegalEntityId,
            MasterDataPermissions.PartnerRead,
            cancellationToken);

        httpContext.SetVersionHeader(profile.Version);
        return Results.Ok(await PartnerProfileWrite.CustomerView(database, tenantId, profile, cancellationToken));
    }
}
