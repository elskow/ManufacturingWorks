using ManufacturingWorks.Contracts.MasterData;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingBusinessPartnerUsageReader(AccountingDbContext database) : IBusinessPartnerUsageReader
{
    public async Task<bool> HasOpenOrActiveDocumentsAsync(
        Guid tenantId,
        Guid partnerId,
        CancellationToken cancellationToken)
    {
        var openReceivable = await database.CustomerInvoices
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.CustomerId == partnerId
                    && x.OpenAmount > 0
                    && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid),
                cancellationToken);

        if (openReceivable)
        {
            return true;
        }

        return await database.SupplierInvoices
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.SupplierId == partnerId
                    && x.OpenAmount > 0
                    && (x.Status == SubledgerStatuses.Posted || x.Status == SubledgerStatuses.PartiallyPaid),
                cancellationToken);
    }
}
