using ManufacturingWorks.Contracts.Inventory;

namespace ManufacturingWorks.Inventory;

internal static class StockPostingStatusReader
{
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
