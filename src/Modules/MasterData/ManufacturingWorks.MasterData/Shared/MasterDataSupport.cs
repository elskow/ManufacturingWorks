using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

internal static partial class MasterDataSupport
{
    internal static Guid Authenticate(HttpContext context, string permission)
    {
        var session = context.User.Session();
        var tenantId = session.RequiredTenantId;
        session.Demand(permission);
        return tenantId;
    }

    internal static int RequiredVersion(HttpRequest request, int currentVersion) =>
        request.RequireVersion(currentVersion);

    internal static async Task<Item> RequireItem(
        MasterDataDbContext database,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        return await database.Items
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == itemId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The item does not exist.");
    }

    internal static async Task<BusinessPartner> RequirePartner(
        MasterDataDbContext database,
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        return await database.BusinessPartners
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == partnerId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection(RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND, "The business partner does not exist.");
    }

    internal static async Task RequireUom(
        MasterDataDbContext database,
        Guid tenantId,
        string code,
        CancellationToken cancellationToken)
    {
        var exists = await database.Uoms
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.Code == code && x.IsActive, cancellationToken);

        if (!exists)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_UOM_UNKNOWN,
                "The unit of measure does not exist in the tenant catalog.",
                "uomCode",
                code);
        }
    }

    internal static async Task<ItemCategory> RequireCategory(
        MasterDataDbContext database,
        Guid tenantId,
        Guid categoryId,
        CancellationToken cancellationToken)
    {
        return await database.ItemCategories
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == categoryId && x.TenantId == tenantId && x.IsActive, cancellationToken)
            ?? throw new Rejection(
                RejectionCodes.MASTERDATA_CATEGORY_NOT_FOUND,
                "The item category does not exist in the tenant catalog.",
                "categoryId",
                categoryId.ToString());
    }

    internal static async Task<LegalEntitySnapshot> RequireLegalEntity(
        ILegalEntityDirectory legalEntities,
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await legalEntities.GetForTenant(tenantId, legalEntityId, cancellationToken);
        }
        catch (Rejection)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "The legal entity does not belong to this tenant.",
                "legalEntityId",
                legalEntityId.ToString());
        }
    }

    internal static async Task<LegalEntitySnapshot> AuthorizeLegalEntity(
        ILegalEntityDirectory legalEntities,
        IScopeAuthorizer scopeAuthorizer,
        Guid tenantId,
        Guid legalEntityId,
        string permission,
        CancellationToken cancellationToken)
    {
        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.MASTERDATA_SETTINGS_SCOPE_INVALID,
                "A legal entity is required.",
                "legalEntityId",
                "Required.");
        }

        var entity = await RequireLegalEntity(legalEntities, tenantId, legalEntityId, cancellationToken);
        await scopeAuthorizer.Demand(permission, legalEntityId, cancellationToken);
        return entity;
    }

    internal static async Task<bool> HasStockOnHandAsync(
        MasterDataDbContext database,
        IStockAvailabilityReader stockAvailability,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        foreach (var legalEntityId in await StockEntityIds(database, tenantId, itemId, cancellationToken))
        {
            var rows = await stockAvailability.GetMany(legalEntityId, new[] { itemId }, cancellationToken);

            if (rows.Any(row => row.OnHand != 0 || row.InTransit != 0))
            {
                return true;
            }
        }

        return false;
    }

    private static Task<List<Guid>> StockEntityIds(
        MasterDataDbContext database,
        Guid tenantId,
        Guid itemId,
        CancellationToken cancellationToken) =>
        database.ItemCompanySettings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.ItemId == itemId)
            .Select(x => x.LegalEntityId)
            .Distinct()
            .ToListAsync(cancellationToken);
}
