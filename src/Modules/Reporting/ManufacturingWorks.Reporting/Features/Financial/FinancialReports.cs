using System.Security.Claims;
using System.Text;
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
        ReportingDbContext database,
        ILegalEntityDirectory legalEntities,
        ClaimsPrincipal principal,
        string statement,
        Guid? legalEntityId,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken)
    {
        var session = ReportScope.Demand(principal);
        var entity = await ReportScope.Entity(legalEntities, legalEntityId, cancellationToken);
        var (fromDate, toDate) = ReportScope.Period(from, to);
        var normalized = Normalize(statement);
        var entries = await AccountsAsync(
            database,
            session.RequiredTenantId,
            entity.LegalEntityId,
            normalized,
            fromDate,
            toDate,
            cancellationToken);

        var currency = entity.BaseCurrency;
        var lines = entries
            .Select(entry => BuildLine(entry, normalized, currency))
            .ToList();
        var included = lines.Where(line => !line.Line.Excluded).ToList();
        var totalDebit = entries.Sum(entry => entry.Debit);
        var totalCredit = entries.Sum(entry => entry.Credit);
        var earnings = normalized == BalanceSheet
            ? await EarningsAsync(database, session.RequiredTenantId, entity.LegalEntityId, toDate, cancellationToken)
            : 0m;
        var sections = Sections(normalized, included, currency, earnings);
        var reportLines = lines.Select(line => line.Line).ToList();

        if (normalized == BalanceSheet && earnings != 0m)
        {
            reportLines.Add(new FinancialStatementLine(
                Guid.Empty,
                "3999",
                "Current earnings",
                "equity",
                "credit",
                ReportFormat.Money(0m, currency),
                ReportFormat.Money(0m, currency),
                ReportFormat.Money(earnings, currency),
                ReportFormat.Money(earnings, currency),
                false,
                null));
        }

        var netAmount = normalized == IncomeStatement
            ? ReportFormat.Money(
                included.Where(line => line.Line.AccountType == "revenue").Sum(line => line.Amount) -
                included.Where(line => line.Line.AccountType == "expense").Sum(line => line.Amount),
                currency)
            : null;

        return Results.Ok(new FinancialStatementReport(
            ReportScope.Envelope(session.RequiredTenantId, [entity], "Accounting", toDate, reportLines.Count),
            normalized,
            fromDate,
            toDate,
            normalized == BalanceSheet ? "cumulative_to" : "period",
            reportLines,
            sections,
            ReportFormat.Money(totalDebit, currency),
            ReportFormat.Money(totalCredit, currency),
            netAmount));
    }

    private static async Task<List<AccountEntry>> AccountsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        string statement,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        var typeFilter = statement switch
        {
            IncomeStatement => "AND a.account_type IN ('revenue', 'expense')",
            BalanceSheet => "AND a.account_type IN ('asset', 'liability', 'equity')",
            _ => "",
        };
        var dateFilter = statement == BalanceSheet
            ? "AND je.entry_date <= @to"
            : "AND je.entry_date BETWEEN @from AND @to";
        var sql = new StringBuilder(
            $"""
            SELECT a.id, a.code, a.name, a.account_type, a.normal_balance,
                   COALESCE(t.debit, 0), COALESCE(t.credit, 0)
            FROM accounting.accounts a
            LEFT JOIN (
                SELECT jl.account_id, jl.tenant_id, SUM(jl.debit) AS debit, SUM(jl.credit) AS credit
                FROM accounting.journal_lines jl
                JOIN accounting.journal_entries je
                    ON je.id = jl.journal_entry_id AND je.tenant_id = jl.tenant_id
                WHERE jl.tenant_id = @tenantId
                  AND je.legal_entity_id = @legalEntityId
                  AND je.status = 'posted'
                  {dateFilter}
                GROUP BY jl.account_id, jl.tenant_id
            ) t ON t.account_id = a.id AND t.tenant_id = a.tenant_id
            WHERE a.tenant_id = @tenantId
              AND a.legal_entity_id = @legalEntityId
              {typeFilter}
            ORDER BY a.code
            """);
        var parameters = new List<ReportParameter>
        {
            new("@tenantId", tenantId),
            new("@legalEntityId", legalEntityId),
            new("@to", to),
        };

        if (statement != BalanceSheet)
        {
            parameters.Add(new ReportParameter("@from", from));
        }

        return await ReportingQuery.ReadAsync(
            database,
            sql.ToString(),
            parameters,
            reader => new AccountEntry(
                reader.Identifier(0),
                reader.Text(1),
                reader.Text(2),
                reader.Text(3),
                reader.Text(4),
                reader.Number(5),
                reader.Number(6)),
            cancellationToken);
    }

    private static async Task<decimal> EarningsAsync(
        ReportingDbContext database,
        Guid tenantId,
        Guid legalEntityId,
        DateOnly to,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT a.account_type, COALESCE(SUM(jl.debit), 0) AS debit, COALESCE(SUM(jl.credit), 0) AS credit
            FROM accounting.journal_lines jl
            JOIN accounting.journal_entries je
                ON je.id = jl.journal_entry_id AND je.tenant_id = jl.tenant_id
            JOIN accounting.accounts a
                ON a.id = jl.account_id AND a.tenant_id = jl.tenant_id
            WHERE jl.tenant_id = @tenantId
              AND je.legal_entity_id = @legalEntityId
              AND je.status = 'posted'
              AND je.entry_date <= @to
              AND a.account_type IN ('revenue', 'expense')
            GROUP BY a.account_type
            """;

        var rows = await ReportingQuery.ReadAsync(
            database,
            sql,
            [
                new ReportParameter("@tenantId", tenantId),
                new ReportParameter("@legalEntityId", legalEntityId),
                new ReportParameter("@to", to),
            ],
            reader => new
            {
                Type = reader.Text(0),
                Debit = reader.Number(1),
                Credit = reader.Number(2),
            },
            cancellationToken);

        var revenue = rows.Where(x => x.Type == "revenue").Sum(x => x.Credit - x.Debit);
        var expense = rows.Where(x => x.Type == "expense").Sum(x => x.Debit - x.Credit);

        return Amounts.RoundMoney(revenue - expense);
    }

    private static LineValue BuildLine(
        AccountEntry entry,
        string statement,
        string currency)
    {
        var balance = entry.Debit - entry.Credit;
        var amount = entry.NormalBalance == "credit" ? entry.Credit - entry.Debit : balance;
        var excluded = statement == TrialBalance
            ? entry.Debit == 0m && entry.Credit == 0m
            : amount == 0m;
        var line = new FinancialStatementLine(
            entry.AccountId,
            entry.AccountCode,
            entry.AccountName,
            entry.AccountType,
            entry.NormalBalance,
            ReportFormat.Money(entry.Debit, currency),
            ReportFormat.Money(entry.Credit, currency),
            ReportFormat.Money(balance, currency),
            ReportFormat.Money(amount, currency),
            excluded,
            excluded ? "zero_balance" : null);

        return new LineValue(line, amount);
    }

    private static IReadOnlyList<FinancialStatementSection> Sections(
        string statement,
        IReadOnlyList<LineValue> lines,
        string currency,
        decimal earnings = 0m)
    {
        if (statement == TrialBalance)
        {
            return [];
        }

        if (statement == IncomeStatement)
        {
            var revenue = lines.Where(line => line.Line.AccountType == "revenue").Sum(line => line.Amount);
            var expense = lines.Where(line => line.Line.AccountType == "expense").Sum(line => line.Amount);

            return
            [
                new FinancialStatementSection("revenue", ReportFormat.Money(revenue, currency)),
                new FinancialStatementSection("expense", ReportFormat.Money(expense, currency)),
                new FinancialStatementSection("net_income", ReportFormat.Money(revenue - expense, currency)),
            ];
        }

        var assets = lines.Where(line => line.Line.AccountType == "asset").Sum(line => line.Amount);
        var liabilities = lines.Where(line => line.Line.AccountType == "liability").Sum(line => line.Amount);
        var equity = lines.Where(line => line.Line.AccountType == "equity").Sum(line => line.Amount) + earnings;

        return
        [
            new FinancialStatementSection("assets", ReportFormat.Money(assets, currency)),
            new FinancialStatementSection("liabilities", ReportFormat.Money(liabilities, currency)),
            new FinancialStatementSection("equity", ReportFormat.Money(equity, currency)),
            new FinancialStatementSection("liabilities_and_equity", ReportFormat.Money(liabilities + equity, currency)),
        ];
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

    private sealed record LineValue(FinancialStatementLine Line, decimal Amount);

    private sealed record AccountEntry(
        Guid AccountId,
        string AccountCode,
        string AccountName,
        string AccountType,
        string NormalBalance,
        decimal Debit,
        decimal Credit);
}
