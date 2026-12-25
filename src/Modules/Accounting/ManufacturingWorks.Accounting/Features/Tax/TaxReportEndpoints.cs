using System.Globalization;
using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal static class TaxReportsEndpoints
{
    private static readonly string[] ReportMetadata = ["Report", "Tax report"];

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
        var report = await BuildAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            principal,
            legalEntityId,
            periodFrom,
            periodTo,
            cancellationToken);
        return Results.Ok(report);
    }

    internal static async Task<IResult> Export(
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        Guid? legalEntityId,
        DateOnly? periodFrom,
        DateOnly? periodTo,
        string? format,
        CancellationToken cancellationToken)
    {
        var normalized = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();

        if (normalized is not ("json" or "csv"))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "format must be json or csv.",
                new Dictionary<string, string> { ["format"] = "json or csv." });
        }

        var report = await BuildAsync(
            database,
            scopeAuthorizer,
            legalEntities,
            principal,
            legalEntityId,
            periodFrom,
            periodTo,
            cancellationToken);

        if (normalized == "json")
        {
            return Results.Ok(report);
        }

        var content = BuildCsv(report);
        return Results.File(
            Encoding.UTF8.GetBytes(content),
            CsvFormat.ContentType,
            CsvFormat.FileName("tax-report", "csv", DateTimeOffset.UtcNow));
    }

    private static async Task<TaxReportView> BuildAsync(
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
                row.TaxAmount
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
                Count = group.Count()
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

        return report;
    }

    private static string BuildCsv(TaxReportView report)
    {
        var metadata = new List<IReadOnlyList<string?>>
        {
            ReportMetadata,
            new[] { "LegalEntityId", report.Scope.LegalEntityIds.FirstOrDefault().ToString() },
            new[] { "PeriodFrom", report.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            new[] { "PeriodTo", report.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            new[] { "Currency", report.Scope.Currency },
            new[] { "Jurisdiction", report.Jurisdiction },
            new[] { "TotalNet", report.TotalNet.Amount },
            new[] { "TotalTax", report.TotalTax.Amount },
            new[] { "TotalGross", report.TotalGross.Amount },
            new[] { "WithholdingTax", report.WithholdingTax.Amount },
            new[] { "NetPayable", report.NetPayable.Amount }
        };
        var rows = report.Lines
            .Select(line => (IReadOnlyList<string?>)new[]
            {
                line.TaxCode,
                line.Rate.ToString(CultureInfo.InvariantCulture),
                line.Direction,
                line.Recoverable ? "true" : "false",
                line.Jurisdiction,
                line.ReportCode,
                line.NetAmount.Amount,
                line.TaxAmount.Amount,
                line.GrossAmount.Amount,
                line.LineCount.ToString(CultureInfo.InvariantCulture)
            })
            .ToList();
        var headers = new[]
        {
            "TaxCode",
            "Rate",
            "Direction",
            "Recoverable",
            "Jurisdiction",
            "ReportCode",
            "NetAmount",
            "TaxAmount",
            "GrossAmount",
            "LineCount"
        };
        var builder = new StringBuilder(CsvFormat.Build(["Field", "Value"], metadata));
        builder.Append('\n');
        builder.Append(CsvFormat.Build(headers, rows).TrimStart('\uFEFF'));
        return builder.ToString();
    }
}
