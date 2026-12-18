using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;
internal static class ItemsGetEndpoint
{
    internal static async Task<IResult> Handle(
        Guid itemId,
        Guid? legalEntityId,
        MasterDataDbContext database,
        HttpContext httpContext,
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        CancellationToken cancellationToken)
    {
        var (_, tenantId) = MasterDataSupport.Authenticate(httpContext, MasterDataPermissions.ItemRead);

        var item = await MasterDataSupport.RequireItem(database, tenantId, itemId, cancellationToken);
        ItemCompanySetting? settings = null;

        if (legalEntityId is { } entityId)
        {
            await MasterDataSupport.AuthorizeLegalEntity(
                legalEntities,
                scopeAuthorizer,
                tenantId,
                entityId,
                MasterDataPermissions.ItemRead,
                cancellationToken);
            settings = await database.ItemCompanySettings
                .AsNoTracking()
                .SingleOrDefaultAsync(
                    x => x.TenantId == tenantId && x.ItemId == itemId && x.LegalEntityId == entityId,
                    cancellationToken);
        }

        httpContext.SetVersionHeader(item.Version);
        return Results.Ok(new ItemReadResponse(
            MasterDataSupport.View(item),
            settings is null ? null : MasterDataSupport.SettingsView(settings)));
    }
}
