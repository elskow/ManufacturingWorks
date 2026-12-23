using ManufacturingWorks.Contracts.Inventory;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class InventoryControlFactsReader(InventoryDbContext database) : IInventoryControlFactsReader
{
    public async Task<InventoryControlFacts> Get(
        Guid tenantId,
        Guid legalEntityId,
        DateTimeOffset periodStartInclusive,
        DateTimeOffset periodEndExclusive,
        CancellationToken cancellationToken)
    {
        var valuation = await database.StockLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Ownership == StockOwnership.Owned
                && x.StockStatus != StockStatuses.Scrap
                && x.PostedAt < periodEndExclusive)
            .SumAsync(x => (decimal?)x.Value, cancellationToken) ?? 0m;

        var pending = await database.StockPostings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.PostedAt >= periodStartInclusive
                && x.PostedAt < periodEndExclusive
                && x.AccountingEventType != ""
                && (x.AccountingStatus == InventoryAccounting.Pending || x.AccountingStatus == InventoryAccounting.Failed))
            .CountAsync(cancellationToken);

        return new InventoryControlFacts(Amounts.RoundMoney(valuation), pending);
    }
}
