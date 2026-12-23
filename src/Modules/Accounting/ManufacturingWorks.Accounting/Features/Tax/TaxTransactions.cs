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
    string? SourceReference,
    Guid? AccountId = null,
    string Jurisdiction = "",
    string ReportCode = "");

internal sealed record TaxAccountRoute(
    TaxCode? TaxCode,
    Guid AccountId);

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
    internal static string NormalizeCode(string? value) =>
        (value ?? "").Trim().ToUpperInvariant();

    internal static async Task<Dictionary<string, TaxAccountRoute>> ResolveRoutesAsync(
        AccountingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string direction,
        IEnumerable<string?> codes,
        CancellationToken cancellationToken)
    {
        var normalized = codes
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(NormalizeCode)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (normalized.Count == 0)
        {
            return [];
        }

        var taxCodes = await LoadTaxCodesAsync(
            database,
            tenantId,
            legalEntityId,
            normalized,
            cancellationToken);
        var controlRole = direction switch
        {
            "output" => ControlRoles.TaxOutput,
            "input" => ControlRoles.TaxInput,
            _ => null,
        };
        Account? fallback = null;

        if (controlRole is not null
            && normalized.Any(code => !taxCodes.TryGetValue(code, out var taxCode) || taxCode.AccountId is null))
        {
            var accounts = await Subledger.ControlAccountsAsync(
                database,
                tenantId,
                legalEntityId,
                [controlRole],
                cancellationToken);
            fallback = accounts[controlRole];
        }

        var routes = new Dictionary<string, TaxAccountRoute>(StringComparer.Ordinal);

        foreach (var code in normalized)
        {
            taxCodes.TryGetValue(code, out var taxCode);
            var accountId = taxCode?.AccountId ?? fallback?.Id
                ?? throw new Rejection(
                    RejectionCodes.ACCOUNTING_CONTROL_ACCOUNT_MISSING,
                    controlRole is null
                        ? $"No active routing account is configured for tax code {code}."
                        : $"No active {ControlRoles.Describe(controlRole)} control account is configured for tax code {code}.",
                    new Dictionary<string, string> { ["taxCode"] = code });

            routes[code] = new TaxAccountRoute(taxCode, accountId);
        }

        return routes;
    }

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
                Jurisdiction = draft.Jurisdiction.Trim().ToUpperInvariant(),
                ReportCode = string.IsNullOrWhiteSpace(draft.ReportCode)
                    ? NormalizeCode(draft.TaxCode)
                    : draft.ReportCode.Trim().ToUpperInvariant(),
                Rate = draft.Rate,
                Recoverable = draft.Recoverable,
                Direction = draft.Direction,
                TaxableAmount = Amounts.RoundMoney(draft.TaxableAmount),
                TaxAmount = Amounts.RoundMoney(draft.TaxAmount),
                AccountId = draft.AccountId,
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
