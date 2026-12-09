using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class BusinessPartnerDirectory(
    MasterDataDbContext database,
    IHttpContextAccessor httpContextAccessor) : IBusinessPartnerDirectory
{
    public async Task<BusinessPartnerSnapshot> Get(Guid partnerId, CancellationToken cancellationToken)
    {
        var tenantId = MasterDataSupport.RequiredTenant(httpContextAccessor);

        var partner = await database.BusinessPartners
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == partnerId && x.TenantId == tenantId, cancellationToken)
            ?? throw new Rejection("PLATFORM_RESOURCE_NOT_FOUND", "The business partner does not exist.");

        if (!partner.IsActive)
        {
            throw new Rejection(
                "MASTERDATA_PARTNER_INACTIVE",
                $"The business partner {partner.Code} is inactive.",
                new Dictionary<string, string> { ["partnerId"] = partnerId.ToString() });
        }

        return new BusinessPartnerSnapshot(
            partner.Id,
            partner.Code,
            partner.Name,
            partner.IsCustomer,
            partner.IsSupplier,
            partner.IsActive);
    }
}
