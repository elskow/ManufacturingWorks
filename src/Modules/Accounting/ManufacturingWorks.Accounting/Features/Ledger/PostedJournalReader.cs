using ManufacturingWorks.Contracts.Platform;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed class PostedJournalReader(AccountingDbContext database) : IPostedJournalReader
{
    public Task<bool> HasPostedJournal(
        Guid tenantId,
        Guid legalEntityId,
        CancellationToken cancellationToken) =>
        database.JournalEntries
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId
                    && x.LegalEntityId == legalEntityId
                    && x.Status == JournalStatuses.Posted,
                cancellationToken);
}
