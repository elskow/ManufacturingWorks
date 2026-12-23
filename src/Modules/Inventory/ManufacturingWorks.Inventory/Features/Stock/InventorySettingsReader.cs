using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class InventorySettingsReader(InventoryDbContext database) : IInventorySettingsReader
{
    public async Task<InventorySettingsSnapshot> Get(
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken)
    {
        var settings = await database.InventorySettings
            .AsNoTracking()
            .FirstOrDefaultAsync(
                x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId,
                cancellationToken);

        return new InventorySettingsSnapshot(
            legalEntityId,
            settings?.TransitTimeoutDays ?? InventorySettingDefaults.TransitTimeoutDays,
            settings?.ReservationExpiryDays ?? InventorySettingDefaults.ReservationExpiryDays,
            InventoryValuationMethods.DefaultOr(settings?.ValuationMethod),
            settings?.Version ?? 0);
    }
}
