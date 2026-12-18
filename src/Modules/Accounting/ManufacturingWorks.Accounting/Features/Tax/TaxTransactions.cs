using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record TaxTransactionDraft(
    string TaxCode,
    decimal Rate,
    bool Recoverable,
    string Direction,
    decimal TaxableAmount,
    decimal TaxAmount,
    Guid SourceLineId,
    int SourceLineNo,
    string SourceDocumentType,
    Guid SourceDocumentId,
    string? SourceReference);

internal static class TaxCalculation
{
    internal static (decimal Net, decimal Tax, decimal Gross) Compute(
        decimal quantity,
        decimal unitPrice,
        TaxCode taxCode)
    {
        if (taxCode.IsInclusive)
        {
            var gross = Amounts.RoundMoney(quantity * unitPrice);
            var net = Amounts.RoundMoney(gross / (1m + taxCode.Rate));
            var tax = Amounts.RoundMoney(gross - net);

            return (net, tax, gross);
        }

        var exclusiveNet = Amounts.RoundMoney(quantity * unitPrice);
        var exclusiveTax = Amounts.RoundMoney(exclusiveNet * taxCode.Rate);

        return (exclusiveNet, exclusiveTax, Amounts.RoundMoney(exclusiveNet + exclusiveTax));
    }
}

internal static class TaxTransactions
{
    internal static async Task<Dictionary<string, TaxCode>> LoadTaxCodesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        IEnumerable<string?> codes,
        CancellationToken cancellationToken)
    {
        var normalized = codes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code!.Trim().ToUpperInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (normalized.Count == 0)
        {
            return [];
        }

        return await database.TaxCodes
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && normalized.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, StringComparer.Ordinal, cancellationToken);
    }

    internal static void AddRange(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        Guid journalEntryId,
        DateOnly entryDate,
        IReadOnlyList<TaxTransactionDraft> drafts,
        DateTimeOffset now)
    {
        foreach (var draft in drafts)
        {
            database.TaxTransactions.Add(new TaxTransaction
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                LegalEntityId = legalEntityId,
                JournalEntryId = journalEntryId,
                TaxCode = draft.TaxCode,
                Rate = draft.Rate,
                Recoverable = draft.Recoverable,
                Direction = draft.Direction,
                TaxableAmount = Amounts.RoundMoney(draft.TaxableAmount),
                TaxAmount = Amounts.RoundMoney(draft.TaxAmount),
                SourceLineId = draft.SourceLineId,
                SourceLineNo = draft.SourceLineNo,
                SourceDocumentType = draft.SourceDocumentType,
                SourceDocumentId = draft.SourceDocumentId,
                SourceReference = draft.SourceReference,
                EntryDate = entryDate,
                CreatedAt = now,
            });
        }
    }
}
