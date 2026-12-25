using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record TaxReportAmount(
    TaxTransaction Transaction,
    decimal TaxableAmount,
    decimal TaxAmount);

internal static class TaxReportQueries
{
    internal static async Task<List<TaxReportAmount>> LoadPostedAmountsAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string baseCurrency,
        DateOnly start,
        DateOnly end,
        bool rejectUnresolvedJournals,
        string conversionFailureMessage,
        CancellationToken cancellationToken)
    {
        var transactions = await database.TaxTransactions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.EntryDate >= start
                && x.EntryDate <= end)
            .ToListAsync(cancellationToken);
        var journalIds = transactions.Select(x => x.JournalEntryId).Distinct().ToList();
        var journals = journalIds.Count == 0
            ? new Dictionary<Guid, JournalEntry>()
            : await database.JournalEntries
                .AsNoTracking()
                .Where(x => x.TenantId == tenantId && journalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, cancellationToken);

        var mapped = new List<TaxReportAmount>();

        foreach (var transaction in transactions)
        {
            if (!journals.TryGetValue(transaction.JournalEntryId, out var journal))
            {
                if (rejectUnresolvedJournals)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "A tax transaction links to a journal entry that is not available for the legal entity.",
                        new Dictionary<string, string> { ["journalEntryId"] = transaction.JournalEntryId.ToString() });
                }

                continue;
            }

            if (journal.LegalEntityId != legalEntityId)
            {
                if (rejectUnresolvedJournals)
                {
                    throw new Rejection(
                        RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                        "A tax transaction links to a journal entry of another legal entity.",
                        new Dictionary<string, string> { ["journalEntryId"] = journal.Id.ToString() });
                }

                continue;
            }

            if (journal.Status != JournalStatuses.Posted)
            {
                continue;
            }

            var transactionCurrency = string.IsNullOrWhiteSpace(journal.TransactionCurrency)
                ? journal.Currency
                : journal.TransactionCurrency;
            var rate = string.Equals(transactionCurrency, baseCurrency, StringComparison.OrdinalIgnoreCase)
                ? 1m
                : journal.ExchangeRate;

            if (rate <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    conversionFailureMessage,
                    new Dictionary<string, string> { ["journalEntryId"] = journal.Id.ToString() });
            }

            mapped.Add(new TaxReportAmount(
                transaction,
                Amounts.RoundMoney(Amounts.ConvertCurrency(transaction.TaxableAmount, rate)),
                Amounts.RoundMoney(Amounts.ConvertCurrency(transaction.TaxAmount, rate))));
        }

        return mapped;
    }
}
