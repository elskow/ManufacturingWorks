using System.Security.Claims;
using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.Platform;
using ManufacturingWorks.SharedKernel;
using Microsoft.AspNetCore.Http;

namespace ManufacturingWorks.Reporting;

internal static class FinancialReports
{
    private const string TrialBalance = "trial-balance";
    private const string IncomeStatement = "income-statement";
    private const string BalanceSheet = "balance-sheet";

    internal static async Task<IResult> FinancialStatement(
        ILegalEntityDirectory legalEntities,
        IPermissionEvaluator permissions,
        IAccountingReporting accounting,
        ClaimsPrincipal principal,
        string statement,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var scope = await ReportScope.Entity(legalEntities, permissions, legalEntityId, cancellationToken);
        var entity = scope.Entity;
        var (fromDate, toDate) = ReportScope.PeriodOrFallback(from, to);
        var normalized = Normalize(statement);
        var tenantId = session.RequiredTenantId;
        var currency = entity.BaseCurrency;

        FinancialStatementReport Build(
            IReadOnlyList<FinancialStatementLine> lines,
            IReadOnlyList<FinancialStatementSection> sections,
            decimal totalDebit,
            decimal totalCredit,
            decimal? netAmount) =>
            new(
                ReportScope.Envelope(tenantId, [entity], "Accounting", toDate, lines.Count),
                normalized,
                fromDate,
                toDate,
                normalized == BalanceSheet ? "cumulative_to" : "period",
                lines,
                sections,
                ReportFormat.Money(totalDebit, currency),
                ReportFormat.Money(totalCredit, currency),
                netAmount is { } amount ? ReportFormat.Money(amount, currency) : null);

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
                ReportFormat.Money(line.Debit, currency),
                ReportFormat.Money(line.Credit, currency),
                ReportFormat.Money(line.Balance, currency),
                ReportFormat.Money(line.Amount, currency),
                line.Excluded,
                line.ExclusionReason))
            .ToList();
        var sections = contractSections
            .Select(section => new FinancialStatementSection(
                section.Section,
                ReportFormat.Money(section.Amount, currency)))
            .ToList();

        return Results.Ok(Build(lines, sections, totalDebitValue, totalCreditValue, netAmountValue));
    }

    private static string Normalize(string statement)
    {
        var normalized = statement.Trim().ToLowerInvariant().Replace('_', '-');

        return normalized switch
        {
            TrialBalance => TrialBalance,
            IncomeStatement or "profit-and-loss" => IncomeStatement,
            BalanceSheet => BalanceSheet,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "statement must be trial-balance, income-statement, or balance-sheet.",
                new Dictionary<string, string>
                {
                    ["statement"] = "trial-balance, income-statement, or balance-sheet.",
                }),
        };
    }
}
