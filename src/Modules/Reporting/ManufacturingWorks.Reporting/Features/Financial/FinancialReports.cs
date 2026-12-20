using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static class FinancialReports
{
    private const string TrialBalance = "trial-balance";
    private const string IncomeStatement = "income-statement";
    private const string BalanceSheet = "balance-sheet";
    private const string CashFlow = "cash-flow";

    internal static async Task<IResult> FinancialStatement(
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IExchangeRateReader fxRates,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        string statement,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        string? presentationCurrency,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        var entity = scope.Entity;
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);
        var normalized = Normalize(statement);
        var tenantId = session.RequiredTenantId;
        var currency = entity.BaseCurrency;
        var requestedPresentation = (presentationCurrency ?? "").Trim().ToUpperInvariant();
        string? displayCurrency = null;
        decimal? translationRate = null;

        if (requestedPresentation.Length > 0)
        {
            if (requestedPresentation.Length != 3 || !requestedPresentation.All(char.IsAsciiLetterUpper))
            {
                throw new Rejection(
                    RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                    "A presentation currency is a three-letter ISO 4217 code.",
                    new Dictionary<string, string> { ["presentationCurrency"] = "Three-letter ISO 4217 code." });
            }

            if (string.Equals(requestedPresentation, currency, StringComparison.Ordinal))
            {
                displayCurrency = currency;
                translationRate = 1m;
            }
            else
            {
                var rate = await fxRates.GetRateAsync(tenantId, currency, requestedPresentation, toDate, cancellationToken);

                if (rate is null)
                {
                    throw new Rejection(
                        RejectionCodes.ACCOUNTING_CURRENCY_UNSUPPORTED,
                        $"No {currency}->{requestedPresentation} exchange rate is effective on or before {toDate:yyyy-MM-dd} for translated reporting.",
                        new Dictionary<string, string> { ["presentationCurrency"] = $"An exchange rate {currency}->{requestedPresentation}." });
                }

                displayCurrency = requestedPresentation;
                translationRate = rate.Value;
            }
        }

        MoneyValue DisplayMoney(decimal amount) =>
            ReportFormat.Money(
                translationRate is { } rate ? Amounts.ConvertCurrency(amount, rate) : amount,
                displayCurrency ?? currency);

        FinancialStatementReport Build(
            IReadOnlyList<FinancialStatementLine> lines,
            IReadOnlyList<FinancialStatementSection> sections,
            decimal totalDebit,
            decimal totalCredit,
            decimal? netAmount) =>
            new(
                displayCurrency is null
                    ? ReportScope.Envelope(tenantId, [entity], "Accounting", toDate, lines.Count)
                    : ReportScope.Envelope(tenantId, [entity], "Accounting", toDate, lines.Count) with { Currency = displayCurrency },
                normalized,
                fromDate,
                toDate,
                normalized == BalanceSheet ? "cumulative_to" : "period",
                lines,
                sections,
                DisplayMoney(totalDebit),
                DisplayMoney(totalCredit),
                netAmount is { } amount ? DisplayMoney(amount) : null,
                displayCurrency,
                translationRate);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(Build([], [], 0m, 0m, null), [entity.LegalEntityId]);
        }

        (fromDate, toDate) = ReportScope.Period(from, to);

        IReadOnlyList<AccountingReportLine> contractLines;
        IReadOnlyList<AccountingReportSection> contractSections;
        decimal totalDebitValue;
        decimal totalCreditValue;
        decimal? netAmountValue;

        if (normalized == TrialBalance)
        {
            var read = await AccountingSource.ReadAsync(
                token => accounting.GetTrialBalance(
                    new TrialBalanceQuery(tenantId, entity.LegalEntityId, fromDate, toDate, currency),
                    token),
                cancellationToken);

            if (!read.Available)
            {
                return ReportFailures.SourceUnavailable(Build([], [], 0m, 0m, null));
            }

            var result = read.Value;
            if (result is null)
            {
                return ReportFailures.SourceUnavailable(Build([], [], 0m, 0m, null));
            }

            contractLines = result.Lines;
            contractSections = [];
            totalDebitValue = result.TotalDebit;
            totalCreditValue = result.TotalCredit;
            netAmountValue = null;
        }
        else
        {
            var read = await AccountingSource.ReadAsync(
                token => accounting.GetFinancialStatement(
                    new FinancialStatementQuery(
                        tenantId,
                        entity.LegalEntityId,
                        normalized,
                        fromDate,
                        toDate,
                        currency),
                    token),
                cancellationToken);

            if (!read.Available)
            {
                return ReportFailures.SourceUnavailable(Build([], [], 0m, 0m, null));
            }

            var result = read.Value;
            if (result is null)
            {
                return ReportFailures.SourceUnavailable(Build([], [], 0m, 0m, null));
            }

            contractLines = result.Lines;
            contractSections = result.Sections;
            totalDebitValue = result.TotalDebit;
            totalCreditValue = result.TotalCredit;
            netAmountValue = result.NetAmount;
        }

        var lines = contractLines
            .Select(line => new FinancialStatementLine(
                line.AccountId,
                line.AccountCode,
                line.AccountName,
                line.AccountType,
                line.NormalBalance,
                DisplayMoney(line.Debit),
                DisplayMoney(line.Credit),
                DisplayMoney(line.Balance),
                DisplayMoney(line.Amount),
                line.Excluded,
                line.ExclusionReason))
            .ToList();
        var sections = contractSections
            .Select(section => new FinancialStatementSection(
                section.Section,
                DisplayMoney(section.Amount)))
            .ToList();

        return Results.Ok(Build(lines, sections, totalDebitValue, totalCreditValue, netAmountValue));
    }

    internal static async Task<IResult> ApAging(
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        HttpRequest request,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entities(legalEntities, permissions, request, cancellationToken);
        var entities = scope.Entities;
        var tenantId = session.RequiredTenantId;
        var reportDate = ReportScope.AsOfOrFallback(asOf);

        ApAgingReport Build(IReadOnlyList<ApAgingRow> rows) =>
            new(
                ReportScope.Envelope(tenantId, entities, "Accounting", reportDate, rows.Count),
                reportDate,
                rows);

        if (scope.Forbidden)
        {
            return ReportFailures.ScopeForbidden(
                Build([]),
                entities.Select(entity => entity.LegalEntityId).ToList());
        }

        var entries = new List<ApOpenItem>();

        foreach (var entity in entities)
        {
            var entityDate = ReportScope.AsOf(asOf, entity.TimeZone);
            reportDate = entityDate > reportDate ? entityDate : reportDate;
            var read = await AccountingSource.ReadAsync(
                token => accounting.GetApOpenItems(
                    new ApOpenItemsQuery(
                        tenantId,
                        entity.LegalEntityId,
                        entityDate,
                        entityDate,
                        entity.BaseCurrency),
                    token),
                cancellationToken);

            if (!read.Available || read.Value is null)
            {
                return ReportFailures.SourceUnavailable(Build([]));
            }

            entries.AddRange(read.Value.Items);
        }

        var partners = await SupplierLabelsAsync(
            database,
            tenantId,
            entries.Select(entry => entry.SupplierId).Distinct().ToList(),
            cancellationToken);
        var rows = entries
            .OrderBy(entry => entry.DueDate)
            .ThenBy(entry => entry.DocumentNumber, StringComparer.Ordinal)
            .Select(entry =>
            {
                var partner = partners.GetValueOrDefault(entry.SupplierId);
                return new ApAgingRow(
                    entry.LegalEntityId,
                    entry.SupplierInvoiceId,
                    entry.SupplierId,
                    partner?.Code ?? "",
                    partner?.Name ?? "",
                    entry.DocumentNumber,
                    entry.SupplierInvoiceNumber,
                    entry.InvoiceDate,
                    entry.DueDate,
                    entry.Currency,
                    entry.Status,
                    entry.DaysOverdue,
                    ReportFormat.Money(entry.GrossAmount, entry.Currency),
                    ReportFormat.Money(entry.OpenAmount, entry.Currency));
            })
            .ToList();

        return Results.Ok(Build(rows));
    }

    private sealed record SupplierLabel(Guid SupplierId, string Code, string Name);

    private static async Task<Dictionary<Guid, SupplierLabel>> SupplierLabelsAsync(
        ReportingDbContext database,
        Guid tenantId,
        IReadOnlyList<Guid> supplierIds,
        CancellationToken cancellationToken)
    {
        if (supplierIds.Count == 0)
        {
            return [];
        }

        const string sql =
            """
            SELECT id, COALESCE(code, ''), COALESCE(name, '')
            FROM masterdata.business_partners
            WHERE tenant_id = @tenantId
              AND id = ANY(@supplierIds)
            """;
        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@supplierIds", supplierIds.ToArray()),
            ],
            reader => new SupplierLabel(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2)),
            cancellationToken);

        return rows.ToDictionary(row => row.SupplierId);
    }

    private static string Normalize(string statement)
    {
        var normalized = statement.Trim().ToLowerInvariant().Replace('_', '-');

        return normalized switch
        {
            TrialBalance => TrialBalance,
            IncomeStatement or "profit-and-loss" => IncomeStatement,
            BalanceSheet => BalanceSheet,
            CashFlow => CashFlow,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "statement must be trial-balance, income-statement, balance-sheet, or cash-flow.",
                new Dictionary<string, string>
                {
                    ["statement"] = "trial-balance, income-statement, balance-sheet, or cash-flow.",
                }),
        };
    }
}
