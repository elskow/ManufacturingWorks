using System.Globalization;
using System.Security.Claims;
using System.Text;
using ManufacturingWorks.Contracts;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

internal sealed record SingaporeGstLineView(
    string TaxCode,
    decimal Rate,
    string Direction,
    bool Recoverable,
    string ReportCode,
    decimal TaxableAmount,
    decimal TaxAmount,
    int Count);

internal sealed record SingaporeGstReportView(
    string Schema,
    string Boundary,
    ScopeView Scope,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    string RegistrationNumber,
    MoneyView StandardRatedSupplies,
    MoneyView ZeroRatedSupplies,
    MoneyView ExemptSupplies,
    MoneyView TaxablePurchases,
    MoneyView OutputTax,
    MoneyView InputTax,
    MoneyView NetGstPayable,
    IReadOnlyList<SingaporeGstLineView> Lines);

internal static class SingaporeGstReportEndpoint
{
    internal const string Schema = "manufacturingworks.sg-gst.v1";
    internal const string Boundary = "export-only; review before filing with IRAS; no automatic submission";
    internal const string NotSingapore = "ACCOUNTING_SG_GST_ENTITY_REQUIRED";

    internal static async Task<IResult> Get(
        Guid? legalEntityId,
        DateOnly? periodFrom,
        DateOnly? periodTo,
        string? format,
        AccountingDbContext database,
        IScopeAuthorizer scopeAuthorizer,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken)
    {
        var normalizedFormat = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();

        if (normalizedFormat is not ("json" or "csv"))
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "format must be json or csv.",
                new Dictionary<string, string> { ["format"] = "json or csv." });
        }

        if (legalEntityId is not { } entityId || entityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        var session = principal.Session();
        var tenantId = session.RequiredTenantId;
        await scopeAuthorizer.Demand(AccountingPermissions.Read, entityId, cancellationToken);
        var entity = await legalEntities.GetForTenant(tenantId, entityId, cancellationToken);

        if (!string.Equals(entity.CountryCode, "SG", StringComparison.OrdinalIgnoreCase))
        {
            throw new Rejection(
                NotSingapore,
                "Singapore GST reporting is available only for Singapore legal entities.",
                new Dictionary<string, string> { ["legalEntityId"] = entityId.ToString() });
        }

        var (start, end) = AccountingReportPeriod.Require(legalEntityId, periodFrom, periodTo);
        var report = await BuildAsync(database, tenantId, entity, start, end, cancellationToken);

        if (normalizedFormat == "json")
        {
            return Results.Ok(report);
        }

        return Results.File(
            Encoding.UTF8.GetBytes(BuildCsv(report)),
            CsvFormat.ContentType,
            CsvFormat.FileName("sg-gst-report", "csv", DateTimeOffset.UtcNow));
    }

    private static async Task<SingaporeGstReportView> BuildAsync(
        AccountingDbContext database,
        Guid tenantId,
        LegalEntitySnapshot entity,
        DateOnly start,
        DateOnly end,
        CancellationToken cancellationToken)
    {
        var transactions = await database.TaxTransactions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == entity.LegalEntityId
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

        var mapped = new List<(TaxTransaction Transaction, decimal Taxable, decimal Tax)>();

        foreach (var transaction in transactions)
        {
            if (!journals.TryGetValue(transaction.JournalEntryId, out var journal)
                || journal.Status != JournalStatuses.Posted
                || journal.LegalEntityId != entity.LegalEntityId)
            {
                continue;
            }

            var transactionCurrency = string.IsNullOrWhiteSpace(journal.TransactionCurrency)
                ? journal.Currency
                : journal.TransactionCurrency;
            var rate = string.Equals(transactionCurrency, entity.BaseCurrency, StringComparison.OrdinalIgnoreCase)
                ? 1m
                : journal.ExchangeRate;

            if (rate <= 0m)
            {
                throw new Rejection(
                    RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                    "The Singapore GST report could not convert a linked journal entry to SGD.",
                    new Dictionary<string, string> { ["journalEntryId"] = journal.Id.ToString() });
            }

            mapped.Add((
                transaction,
                Amounts.RoundMoney(Amounts.ConvertCurrency(transaction.TaxableAmount, rate)),
                Amounts.RoundMoney(Amounts.ConvertCurrency(transaction.TaxAmount, rate))));
        }

        var groups = mapped
            .GroupBy(row => new
            {
                row.Transaction.TaxCode,
                row.Transaction.Rate,
                row.Transaction.Direction,
                row.Transaction.Recoverable,
                row.Transaction.ReportCode,
            })
            .Select(group => new SingaporeGstLineView(
                group.Key.TaxCode,
                group.Key.Rate,
                group.Key.Direction,
                group.Key.Recoverable,
                group.Key.ReportCode,
                Amounts.RoundMoney(group.Sum(row => row.Taxable)),
                Amounts.RoundMoney(group.Sum(row => row.Tax)),
                group.Count()))
            .OrderBy(line => line.Direction, StringComparer.Ordinal)
            .ThenBy(line => line.TaxCode, StringComparer.Ordinal)
            .ToList();

        var standardRated = Amounts.RoundMoney(mapped
            .Where(row => row.Transaction.Direction == "output" && row.Transaction.Rate > 0m)
            .Sum(row => row.Taxable));
        var zeroRated = Amounts.RoundMoney(mapped
            .Where(row => row.Transaction.Direction == "output" && row.Transaction.Rate == 0m)
            .Sum(row => row.Taxable));
        var exempt = Amounts.RoundMoney(mapped
            .Where(row => row.Transaction.Direction == "output"
                && (row.Transaction.ReportCode.Contains("EXEMPT", StringComparison.OrdinalIgnoreCase)
                    || row.Transaction.TaxCode.Contains("EXEMPT", StringComparison.OrdinalIgnoreCase)))
            .Sum(row => row.Taxable));
        var taxablePurchases = Amounts.RoundMoney(mapped
            .Where(row => row.Transaction.Direction == "input" && row.Transaction.Recoverable)
            .Sum(row => row.Taxable));
        var outputTax = Amounts.RoundMoney(mapped
            .Where(row => row.Transaction.Direction == "output")
            .Sum(row => row.Tax));
        var inputTax = Amounts.RoundMoney(mapped
            .Where(row => row.Transaction.Direction == "input" && row.Transaction.Recoverable)
            .Sum(row => row.Tax));
        var net = Amounts.RoundMoney(outputTax - inputTax);
        var currency = entity.BaseCurrency;

        return new SingaporeGstReportView(
            Schema,
            Boundary,
            new ScopeView(tenantId, [entity.LegalEntityId], currency, DateTimeOffset.UtcNow, "Accounting"),
            start,
            end,
            entity.TaxRegistrationNumber ?? "",
            Format.Money(standardRated, currency),
            Format.Money(zeroRated, currency),
            Format.Money(exempt, currency),
            Format.Money(taxablePurchases, currency),
            Format.Money(outputTax, currency),
            Format.Money(inputTax, currency),
            Format.Money(net, currency),
            groups);
    }

    private static string BuildCsv(SingaporeGstReportView report)
    {
        var metadata = new List<IReadOnlyList<string?>>
        {
            new[] { "Schema", report.Schema },
            new[] { "Boundary", report.Boundary },
            new[] { "LegalEntityId", report.Scope.LegalEntityIds.FirstOrDefault().ToString() },
            new[] { "PeriodFrom", report.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            new[] { "PeriodTo", report.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
            new[] { "Currency", report.Scope.Currency },
            new[] { "RegistrationNumber", report.RegistrationNumber },
            new[] { "StandardRatedSupplies", report.StandardRatedSupplies.Amount },
            new[] { "ZeroRatedSupplies", report.ZeroRatedSupplies.Amount },
            new[] { "ExemptSupplies", report.ExemptSupplies.Amount },
            new[] { "TaxablePurchases", report.TaxablePurchases.Amount },
            new[] { "OutputTax", report.OutputTax.Amount },
            new[] { "InputTax", report.InputTax.Amount },
            new[] { "NetGstPayable", report.NetGstPayable.Amount },
        };
        var headers = new[] { "TaxCode", "Rate", "Direction", "Recoverable", "ReportCode", "TaxableAmount", "TaxAmount", "Count" };
        var rows = report.Lines
            .Select(line => (IReadOnlyList<string?>)new[]
            {
                line.TaxCode,
                line.Rate.ToString(CultureInfo.InvariantCulture),
                line.Direction,
                line.Recoverable ? "true" : "false",
                line.ReportCode,
                line.TaxableAmount.ToString(CultureInfo.InvariantCulture),
                line.TaxAmount.ToString(CultureInfo.InvariantCulture),
                line.Count.ToString(CultureInfo.InvariantCulture),
            })
            .ToList();
        var builder = new StringBuilder(CsvFormat.Build(["Field", "Value"], metadata));
        builder.Append('\n');
        builder.Append(CsvFormat.Build(headers, rows).TrimStart('\uFEFF'));
        return builder.ToString();
    }
}
