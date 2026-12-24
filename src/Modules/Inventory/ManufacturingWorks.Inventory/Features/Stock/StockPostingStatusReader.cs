using ManufacturingWorks.Contracts.Inventory;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Inventory;

public sealed class StockPostingStatusReader(InventoryDbContext database) : IStockPostingAccountingStatusReader
{
    public async Task<IReadOnlyDictionary<Guid, StockPostingAccountingStatus>> FindByPostingIds(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<Guid> postingIds,
        CancellationToken cancellationToken)
    {
        if (postingIds.Count == 0)
        {
            return new Dictionary<Guid, StockPostingAccountingStatus>();
        }

        var rows = await database.StockPostings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && postingIds.Contains(x.Id))
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(x => x.Id, View);
    }

    public async Task<IReadOnlyDictionary<string, StockPostingAccountingStatus>> FindByDocumentNumbers(
        Guid tenantId,
        Guid legalEntityId,
        IReadOnlyCollection<string> documentNumbers,
        CancellationToken cancellationToken)
    {
        var numbers = documentNumbers
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (numbers.Length == 0)
        {
            return new Dictionary<string, StockPostingAccountingStatus>(StringComparer.Ordinal);
        }

        var rows = await database.StockPostings
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && numbers.Contains(x.DocumentNumber))
            .OrderByDescending(x => x.PostedAt)
            .ThenByDescending(x => x.Id)
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(x => x.DocumentNumber, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => View(group
                    .OrderBy(x => AccountingPriority(x.AccountingStatus))
                    .ThenByDescending(x => x.PostedAt)
                    .ThenByDescending(x => x.Id)
                    .First()),
                StringComparer.Ordinal);
    }

    private static int AccountingPriority(string status) => status switch
    {
        "failed" => 0,
        "pending" => 1,
        "posted" => 2,
        "not_required" => 3,
        _ => 4,
    };

    internal static StockPostingAccountingStatus View(StockPosting posting) => new(
        posting.Id,
        posting.LegalEntityId,
        posting.DocumentNumber,
        posting.SourceModule,
        posting.SourceType,
        posting.SourceId,
        posting.AccountingStatus,
        posting.JournalEntryId,
        posting.JournalEntryNumber,
        posting.AccountingCode,
        posting.PostedAt,
        posting.VarianceValue,
        posting.VarianceAccountingEventType,
        posting.VarianceAccountingStatus,
        posting.VarianceJournalEntryId,
        posting.VarianceJournalEntryNumber,
        posting.VarianceAccountingCode);
}
