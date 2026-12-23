using ManufacturingWorks.Contracts;
using System.Security.Claims;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class JournalEntryViews
{
    internal static async Task<JournalEntryView> BuildOneAsync(
        AccountingDbContext database,
        IUserDirectory users,
        JournalEntry entry,
        CancellationToken cancellationToken)
    {
        var views = await BuildManyAsync(database, users, [entry], cancellationToken);
        return views[0];
    }

    internal static async Task<List<JournalEntryView>> BuildManyAsync(
        AccountingDbContext database,
        IUserDirectory users,
        IReadOnlyList<JournalEntry> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var tenantId = entries[0].TenantId;
        var legalEntityIds = entries.Select(x => x.LegalEntityId).Distinct().ToList();
        var entryIds = entries.Select(x => x.Id).ToList();

        var lines = await database.JournalLines
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && entryIds.Contains(x.JournalEntryId))
            .OrderBy(x => x.LineNo)
            .ToListAsync(cancellationToken);

        var accountIds = lines.Select(x => x.AccountId).Distinct().ToList();
        var accounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && legalEntityIds.Contains(x.LegalEntityId)
                && accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Code, cancellationToken);

        var byEntry = lines
            .GroupBy(x => x.JournalEntryId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var sourceNumbers = await SourceNumbersAsync(database, tenantId, legalEntityIds, entries, cancellationToken);
        var periodIds = entries.Select(x => x.FiscalPeriodId).Distinct().ToList();
        var periods = await database.FiscalPeriods
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && legalEntityIds.Contains(x.LegalEntityId)
                && periodIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => $"{x.Year:0000}-{x.Month:00}", cancellationToken);
        var userIds = entries
            .Select(x => x.CreatedByUserId)
            .Concat(entries.Where(x => x.PostedByUserId is not null).Select(x => x.PostedByUserId!.Value))
            .Distinct()
            .ToList();
        var userEmails = await users.GetEmails(tenantId, userIds, cancellationToken);
        var views = new List<JournalEntryView>(entries.Count);

        foreach (var entry in entries)
        {
            var entryLines = byEntry.GetValueOrDefault(entry.Id) ?? [];
            var totalDebit = Amounts.RoundMoney(entryLines.Sum(x => x.Debit));
            var totalCredit = Amounts.RoundMoney(entryLines.Sum(x => x.Credit));
            var sourceNumber = entry.SourceType == "manual_journal"
                ? entry.Number
                : sourceNumbers.GetValueOrDefault((entry.SourceType, entry.SourceId));

            views.Add(new JournalEntryView(
                entry.Id,
                entry.LegalEntityId,
                entry.FiscalPeriodId,
                periods.GetValueOrDefault(entry.FiscalPeriodId, ""),
                entry.Number,
                entry.Status,
                entry.EventType,
                entry.PostingRuleVersion,
                entry.SourceDeliveryId,
                entry.MatchReferenceId,
                new DocumentRefView(
                    entry.SourceModule,
                    entry.SourceType,
                    entry.SourceId,
                    sourceNumber,
                    null),
                entry.EntryDate,
                entry.Currency,
                entry.Reason,
                entryLines.Select(line => new JournalLineView(
                    accounts.GetValueOrDefault(line.AccountId, ""),
                    Format.Money(line.Debit, line.Currency),
                    Format.Money(line.Credit, line.Currency),
                    AccountingJson.DeserializeDimensions(line.Dimensions),
                    line.Description)).ToList(),
                Format.Money(totalDebit, entry.Currency),
                Format.Money(totalCredit, entry.Currency),
                entry.ReversalOfEntryId,
                entry.CorrelationId,
                entry.PostedAt,
                string.IsNullOrWhiteSpace(entry.TransactionCurrency) ? entry.Currency : entry.TransactionCurrency,
                entry.ExchangeRate == 0 ? 1m : entry.ExchangeRate,
                userEmails.GetValueOrDefault(entry.CreatedByUserId) ?? "Unknown user",
                entry.PostedByUserId is { } postedByUser
                    ? userEmails.GetValueOrDefault(postedByUser) ?? "Unknown user"
                    : null,
                entry.Version));
        }

        return views;
    }

    private static async Task<Dictionary<(string Type, Guid Id), string>> SourceNumbersAsync(
        AccountingDbContext database,
        Guid tenantId,
        IReadOnlyList<Guid> legalEntityIds,
        IReadOnlyList<JournalEntry> entries,
        CancellationToken cancellationToken)
    {
        var numbers = new Dictionary<(string Type, Guid Id), string>();

        foreach (var group in entries.GroupBy(entry => entry.SourceType, StringComparer.Ordinal))
        {
            var ids = group.Select(entry => entry.SourceId).Distinct().ToList();

            switch (group.Key)
            {
                case SubledgerDocuments.SupplierInvoice:
                    await AddSourceNumbersAsync(
                        database.SupplierInvoices.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
                case SubledgerDocuments.SupplierCreditNote:
                case SubledgerDocuments.SupplierDebitNote:
                    await AddSourceNumbersAsync(
                        database.SupplierNotes.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
                case SubledgerDocuments.SupplierPayment:
                    await AddSourceNumbersAsync(
                        database.SupplierPayments.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
                case SubledgerDocuments.CustomerInvoice:
                    await AddSourceNumbersAsync(
                        database.CustomerInvoices.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
                case SubledgerDocuments.CustomerReceipt:
                    await AddSourceNumbersAsync(
                        database.CustomerReceipts.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
                case SubledgerDocuments.CustomerCreditNote:
                    await AddSourceNumbersAsync(
                        database.CustomerCreditNotes.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
                case "journal_entry":
                    await AddSourceNumbersAsync(
                        database.JournalEntries.AsNoTracking()
                            .Where(x => x.TenantId == tenantId
                                && legalEntityIds.Contains(x.LegalEntityId)
                                && ids.Contains(x.Id))
                            .Select(x => new SourceNumber(x.Id, x.Number)),
                        group.Key,
                        numbers,
                        cancellationToken);
                    break;
            }
        }

        return numbers;
    }

    private static async Task AddSourceNumbersAsync(
        IQueryable<SourceNumber> query,
        string sourceType,
        Dictionary<(string Type, Guid Id), string> numbers,
        CancellationToken cancellationToken)
    {
        var rows = await query.ToListAsync(cancellationToken);

        foreach (var row in rows)
        {
            numbers[(sourceType, row.Id)] = row.Number;
        }
    }

    private sealed record SourceNumber(Guid Id, string Number);
}
