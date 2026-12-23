using ManufacturingWorks.Contracts.Accounting;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.MasterData;

public sealed class MasterDataTaxCodeUsageReader(MasterDataDbContext database) : ITaxCodeUsageReader
{
    public async Task<bool> HasActiveReferenceAsync(
        Guid tenantId,
        Guid legalEntityId,
        string code,
        CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToUpperInvariant();

        var itemSettings = await (from setting in database.ItemCompanySettings.AsNoTracking()
                                  join item in database.Items.AsNoTracking() on setting.ItemId equals item.Id
                                  where setting.TenantId == tenantId
                                      && setting.LegalEntityId == legalEntityId
                                      && item.TenantId == tenantId
                                      && item.IsActive
                                      && (setting.DefaultTaxCode == normalized
                                          || setting.PurchasingTaxCode == normalized
                                          || setting.SalesTaxCode == normalized)
                                  select setting.Id).AnyAsync(cancellationToken);

        if (itemSettings)
        {
            return true;
        }

        return await (from profile in database.CustomerProfiles.AsNoTracking()
                      join partner in database.BusinessPartners.AsNoTracking() on profile.PartnerId equals partner.Id
                      where profile.TenantId == tenantId
                          && profile.LegalEntityId == legalEntityId
                          && profile.IsActive
                          && profile.TaxCode == normalized
                          && partner.TenantId == tenantId
                          && partner.IsActive
                      select profile.Id).AnyAsync(cancellationToken);
    }
}
