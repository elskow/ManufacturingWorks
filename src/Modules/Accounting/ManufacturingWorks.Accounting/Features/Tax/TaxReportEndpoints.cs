using System.Security.Claims;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class TaxReportsEndpoints
{
    internal static async Task<IResult> Get(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? periodFrom,
        DateOnly? periodTo,
        CancellationToken cancellationToken)
    {
        var session = principal.Session();
        var tenantId = session.RequiredTenantId;

        if (legalEntityId is not { } entity || entity == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        await scopeAuthorizer.Demand(AccountingPermissions.Read, entity, cancellationToken);

        var (start, end) = AccountingReportPeriod.Require(legalEntityId, periodFrom, periodTo);
        var legalEntity = await legalEntities.GetForTenant(tenantId, entity, cancellationToken);
        var baseCurrency = legalEntity.BaseCurrency;
        var now = DateTimeOffset.UtcNow;

        var transactions = await database.TaxTransactions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == entity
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

        var mapped = new List<(TaxTransaction Transaction, decimal TaxableAmount, decimal TaxAmount)>();

        foreach (var transaction in transactions)
        {
            if (!journals.TryGetValue(transaction.JournalEntryId, out var journal))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "A tax transaction links to a journal entry that is not available for the legal entity.",
                    new Dictionary<string, string> { ["journalEntryId"] = transaction.JournalEntryId.ToString() });
            }

            if (journal.LegalEntityId != entity)
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_RESOURCE_NOT_FOUND,
                    "A tax transaction links to a journal entry of another legal entity.",
                    new Dictionary<string, string> { ["journalEntryId"] = journal.Id.ToString() });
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
                    "The tax report could not convert a linked journal entry to the legal entity base currency.",
                    new Dictionary<string, string> { ["journalEntryId"] = journal.Id.ToString() });
            }

            mapped.Add((
                transaction,
                Amounts.RoundMoney(Amounts.ConvertCurrency(transaction.TaxableAmount, rate)),
                Amounts.RoundMoney(Amounts.ConvertCurrency(transaction.TaxAmount, rate))));
        }

        var groups = mapped
            .Select(row => new
            {
                row.Transaction.TaxCode,
                row.Transaction.Rate,
                row.Transaction.Direction,
                row.Transaction.Recoverable,
                Jurisdiction = string.IsNullOrWhiteSpace(row.Transaction.Jurisdiction)
                    ? legalEntity.CountryCode.Trim().ToUpperInvariant()
                    : row.Transaction.Jurisdiction.Trim().ToUpperInvariant(),
                ReportCode = string.IsNullOrWhiteSpace(row.Transaction.ReportCode)
                    ? TaxTransactions.NormalizeCode(row.Transaction.TaxCode)
                    : row.Transaction.ReportCode.Trim().ToUpperInvariant(),
                row.TaxableAmount,
                row.TaxAmount,
            })
            .GroupBy(x => new { x.Jurisdiction, x.ReportCode, x.TaxCode, x.Rate, x.Direction, x.Recoverable })
            .Select(group => new
            {
                group.Key.Jurisdiction,
                group.Key.ReportCode,
                group.Key.TaxCode,
                group.Key.Rate,
                group.Key.Direction,
                group.Key.Recoverable,
                Net = Amounts.RoundMoney(group.Sum(x => x.TaxableAmount)),
                Tax = Amounts.RoundMoney(group.Sum(x => x.TaxAmount)),
                Count = group.Count(),
            })
            .OrderBy(x => x.Jurisdiction, StringComparer.Ordinal)
            .ThenBy(x => x.ReportCode, StringComparer.Ordinal)
            .ThenBy(x => x.Direction, StringComparer.Ordinal)
            .ThenBy(x => x.TaxCode, StringComparer.Ordinal)
            .ThenBy(x => x.Rate)
            .ToList();

        var lines = groups.Select(line => new TaxReportLineView(
            line.TaxCode,
            line.Rate,
            line.Direction,
            Format.Money(line.Net, baseCurrency),
            Format.Money(line.Tax, baseCurrency),
            Format.Money(Amounts.RoundMoney(line.Net + line.Tax), baseCurrency),
            line.Recoverable,
            line.Count,
            line.Jurisdiction,
            line.ReportCode)).ToList();

        var totalNet = Amounts.RoundMoney(groups.Sum(x => x.Net));
        var totalTax = Amounts.RoundMoney(groups.Sum(x => x.Tax));
        var withholdingTax = Amounts.RoundMoney(groups
            .Where(x => string.Equals(x.Direction, "withholding", StringComparison.Ordinal))
            .Sum(x => x.Tax));
        var outputTax = Amounts.RoundMoney(groups
            .Where(x => string.Equals(x.Direction, "output", StringComparison.Ordinal))
            .Sum(x => x.Tax));
        var recoverableInputTax = Amounts.RoundMoney(groups
            .Where(x => string.Equals(x.Direction, "input", StringComparison.Ordinal) && x.Recoverable)
            .Sum(x => x.Tax));

        var report = new TaxReportView(
            new ScopeView(tenantId, [entity], baseCurrency, now, "Accounting"),
            start,
            end,
            Format.Money(totalNet, baseCurrency),
            Format.Money(totalTax, baseCurrency),
            Format.Money(Amounts.RoundMoney(totalNet + totalTax), baseCurrency),
            Format.Money(withholdingTax, baseCurrency),
            lines,
            legalEntity.CountryCode.Trim().ToUpperInvariant(),
            Format.Money(Amounts.RoundMoney(outputTax - recoverableInputTax), baseCurrency));

        return Results.Ok(report);
    }
}
