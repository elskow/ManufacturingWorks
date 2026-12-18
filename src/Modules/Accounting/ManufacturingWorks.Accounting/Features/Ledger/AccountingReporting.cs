using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingReporting(AccountingDbContext database) : IAccountingReporting
{
    private const string IncomeStatement = "income-statement";
    private const string BalanceSheet = "balance-sheet";
    private const string ZeroBalanceReason = "zero_balance";

    public async Task<TrialBalanceResult> GetTrialBalance(
        TrialBalanceQuery query,
        CancellationToken cancellationToken)
    {
        var accounts = await AccountsAsync(query.TenantId, cancellationToken);
        var totals = await AccountTotalsAsync(
            query.TenantId,
            query.LegalEntityId,
            query.From,
            query.To,
            false,
            cancellationToken);
        var byAccount = totals.ToDictionary(x => x.AccountId);
        var lines = new List<AccountingReportLine>(accounts.Count);
        var totalDebit = 0m;
        var totalCredit = 0m;

        foreach (var account in accounts)
        {
            var total = byAccount.GetValueOrDefault(account.Id);
            var debit = Amounts.RoundMoney(total?.Debit ?? 0m);
            var credit = Amounts.RoundMoney(total?.Credit ?? 0m);
            var balance = Amounts.RoundMoney(debit - credit);
            var amount = SignedAmount(account.NormalBalance, debit, credit);
            var excluded = debit == 0m && credit == 0m;

            totalDebit += debit;
            totalCredit += credit;
            lines.Add(new AccountingReportLine(
                account.Id,
                account.Code,
                account.Name,
                account.AccountType,
                account.NormalBalance,
                account.ControlKind,
                debit,
                credit,
                balance,
                amount,
                excluded,
                excluded ? ZeroBalanceReason : null));
        }

        return new TrialBalanceResult(
            query.LegalEntityId,
            query.From,
            query.To,
            query.Currency,
            lines,
            Amounts.RoundMoney(totalDebit),
            Amounts.RoundMoney(totalCredit));
    }

    public async Task<FinancialStatementResult> GetFinancialStatement(
        FinancialStatementQuery query,
        CancellationToken cancellationToken)
    {
        var statement = query.Statement switch
        {
            IncomeStatement => IncomeStatement,
            BalanceSheet => BalanceSheet,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "statement must be income-statement or balance-sheet.",
                new Dictionary<string, string>
                {
                    ["statement"] = "income-statement or balance-sheet.",
                }),
        };
        var balanceSheet = statement == BalanceSheet;
        var accounts = await AccountsAsync(query.TenantId, cancellationToken);
        var totals = await AccountTotalsAsync(
            query.TenantId,
            query.LegalEntityId,
            query.From,
            query.To,
            balanceSheet,
            cancellationToken);
        var byAccount = totals.ToDictionary(x => x.AccountId);
        var lines = new List<AccountingReportLine>();
        var totalDebit = 0m;
        var totalCredit = 0m;

        foreach (var account in accounts.Where(account => IncludedInStatement(account.AccountType, balanceSheet)))
        {
            var total = byAccount.GetValueOrDefault(account.Id);
            var debit = Amounts.RoundMoney(total?.Debit ?? 0m);
            var credit = Amounts.RoundMoney(total?.Credit ?? 0m);
            var balance = Amounts.RoundMoney(debit - credit);
            var amount = SignedAmount(account.NormalBalance, debit, credit);
            var excluded = amount == 0m;

            totalDebit += debit;
            totalCredit += credit;
            lines.Add(new AccountingReportLine(
                account.Id,
                account.Code,
                account.Name,
                account.AccountType,
                account.NormalBalance,
                account.ControlKind,
                debit,
                credit,
                balance,
                amount,
                excluded,
                excluded ? ZeroBalanceReason : null));
        }

        var included = lines.Where(line => !line.Excluded).ToList();
        var roundedDebit = Amounts.RoundMoney(totalDebit);
        var roundedCredit = Amounts.RoundMoney(totalCredit);

        if (!balanceSheet)
        {
            var revenue = Amounts.RoundMoney(included
                .Where(line => line.AccountType == AccountTypes.Revenue)
                .Sum(line => line.Amount));
            var expense = Amounts.RoundMoney(included
                .Where(line => line.AccountType == AccountTypes.Expense)
                .Sum(line => line.Amount));
            var netAmount = Amounts.RoundMoney(revenue - expense);

            return new FinancialStatementResult(
                query.LegalEntityId,
                statement,
                query.From,
                query.To,
                "period",
                query.Currency,
                lines,
                [
                    new AccountingReportSection("revenue", revenue),
                    new AccountingReportSection("expense", expense),
                    new AccountingReportSection("net_income", netAmount),
                ],
                roundedDebit,
                roundedCredit,
                netAmount);
        }

        var revenueTotal = accounts
            .Where(account => account.AccountType == AccountTypes.Revenue)
            .Sum(account => AccountAmount(account, byAccount.GetValueOrDefault(account.Id)));
        var expenseTotal = accounts
            .Where(account => account.AccountType == AccountTypes.Expense)
            .Sum(account => AccountAmount(account, byAccount.GetValueOrDefault(account.Id)));
        var earnings = Amounts.RoundMoney(revenueTotal - expenseTotal);
        var assets = Amounts.RoundMoney(included
            .Where(line => line.AccountType == AccountTypes.Asset)
            .Sum(line => line.Amount));
        var liabilities = Amounts.RoundMoney(included
            .Where(line => line.AccountType == AccountTypes.Liability)
            .Sum(line => line.Amount));
        var equity = Amounts.RoundMoney(included
            .Where(line => line.AccountType == AccountTypes.Equity)
            .Sum(line => line.Amount) + earnings);

        if (earnings != 0m)
        {
            lines.Add(new AccountingReportLine(
                Guid.Empty,
                "3999",
                "Current earnings",
                AccountTypes.Equity,
                NormalBalances.Credit,
                null,
                0m,
                0m,
                earnings,
                earnings,
                false,
                null));
        }

        return new FinancialStatementResult(
            query.LegalEntityId,
            statement,
            query.From,
            query.To,
            "cumulative_to",
            query.Currency,
            lines,
            [
                new AccountingReportSection("assets", assets),
                new AccountingReportSection("liabilities", liabilities),
                new AccountingReportSection("equity", equity),
                new AccountingReportSection("liabilities_and_equity", Amounts.RoundMoney(liabilities + equity)),
            ],
            roundedDebit,
            roundedCredit,
            null);
    }

    public async Task<ControlBalancesResult> GetControlBalances(
        ControlBalancesQuery query,
        CancellationToken cancellationToken)
    {
        var allAccounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId && x.IsControl && x.ControlKind != null)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);
        var requestedKinds = query.ControlKinds?
            .Where(kind => !string.IsNullOrWhiteSpace(kind))
            .Select(kind => kind.Trim().ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var accounts = requestedKinds is { Count: > 0 }
            ? allAccounts
                .Where(account => requestedKinds.Contains(account.ControlKind!.Trim().ToLowerInvariant()))
                .ToList()
            : allAccounts;

        if (accounts.Count == 0)
        {
            return new ControlBalancesResult(query.LegalEntityId, query.AsOfDate, query.Currency, []);
        }

        var accountIds = accounts.Select(account => account.Id).ToArray();
        var entries = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.Status == JournalStatuses.Posted
                && x.EntryDate <= query.AsOfDate);
        var totals = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in entries on line.JournalEntryId equals entry.Id
                where line.TenantId == query.TenantId
                    && entry.TenantId == query.TenantId
                    && accountIds.Contains(line.AccountId)
                group line by line.AccountId into grouped
                select new
                {
                    AccountId = grouped.Key,
                    Debit = grouped.Sum(line => line.Debit),
                    Credit = grouped.Sum(line => line.Credit),
                })
            .ToListAsync(cancellationToken);
        var byAccount = totals.ToDictionary(x => x.AccountId);
        var rows = accounts
            .Select(account =>
            {
                var total = byAccount.GetValueOrDefault(account.Id);
                var balance = SignedAmount(account.NormalBalance, total?.Debit ?? 0m, total?.Credit ?? 0m);

                return new ControlBalance(
                    account.Id,
                    account.Code,
                    account.Name,
                    account.NormalBalance,
                    account.ControlKind!.Trim().ToLowerInvariant(),
                    balance);
            })
            .ToList();

        return new ControlBalancesResult(
            query.LegalEntityId,
            query.AsOfDate,
            query.Currency,
            rows);
    }

    public async Task<ArOpenItemsResult> GetArOpenItems(
        ArOpenItemsQuery query,
        CancellationToken cancellationToken)
    {
        var cutoff = query.InvoiceDateTo ?? query.AsOfDate;
        var rows = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.Status != SubledgerStatuses.Draft
                && x.InvoiceDate <= cutoff)
            .OrderBy(x => x.DueDate)
            .ThenBy(x => x.Number)
            .ToListAsync(cancellationToken);
        var invoiceIds = rows.Select(row => row.Id).ToArray();
        var allocations = invoiceIds.Length == 0
            ? new Dictionary<Guid, decimal>()
            : await (
                    from allocation in database.CustomerReceiptAllocations.AsNoTracking()
                    join receipt in database.CustomerReceipts.AsNoTracking()
                        on allocation.CustomerReceiptId equals receipt.Id
                    where allocation.TenantId == query.TenantId
                        && receipt.TenantId == query.TenantId
                        && invoiceIds.Contains(allocation.CustomerInvoiceId)
                        && receipt.Status == SubledgerStatuses.Posted
                        && receipt.ValueDate <= query.AsOfDate
                    group allocation by allocation.CustomerInvoiceId into grouped
                    select new
                    {
                        InvoiceId = grouped.Key,
                        Amount = grouped.Sum(x => x.Amount),
                    })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
        var credits = invoiceIds.Length == 0
            ? new Dictionary<Guid, decimal>()
            : await database.CustomerCreditNotes
                .AsNoTracking()
                .Where(x => x.TenantId == query.TenantId
                    && x.LegalEntityId == query.LegalEntityId
                    && x.Status == SubledgerStatuses.Posted
                    && x.CreditDate <= query.AsOfDate
                    && invoiceIds.Contains(x.CorrectsInvoiceId))
                .GroupBy(x => x.CorrectsInvoiceId)
                .Select(grouped => new
                {
                    InvoiceId = grouped.Key,
                    Amount = grouped.Sum(x => x.GrossAmount),
                })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
        var items = new List<ArOpenItem>(rows.Count);

        foreach (var invoice in rows)
        {
            var allocated = Amounts.RoundMoney(allocations.GetValueOrDefault(invoice.Id));
            var credited = Amounts.RoundMoney(credits.GetValueOrDefault(invoice.Id));
            var settled = Amounts.RoundMoney(allocated + credited);
            var open = Amounts.RoundMoney(invoice.GrossAmount - settled);

            if (open <= 0m)
            {
                continue;
            }

            items.Add(new ArOpenItem(
                invoice.LegalEntityId,
                invoice.Id,
                invoice.CustomerId,
                invoice.Number,
                invoice.InvoiceDate,
                invoice.DueDate,
                string.IsNullOrWhiteSpace(invoice.Currency) ? query.Currency : invoice.Currency,
                settled > 0m ? SubledgerStatuses.PartiallyPaid : SubledgerStatuses.Posted,
                Math.Max(0, query.AsOfDate.DayNumber - invoice.DueDate.DayNumber),
                Amounts.RoundMoney(invoice.GrossAmount),
                open));
        }

        return new ArOpenItemsResult(
            query.LegalEntityId,
            query.AsOfDate,
            query.Currency,
            items);
    }

    private Task<List<Account>> AccountsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.Code)
            .ToListAsync(cancellationToken);

    private async Task<List<AccountTotal>> AccountTotalsAsync(
        Guid tenantId,
        Guid legalEntityId,
        DateOnly from,
        DateOnly to,
        bool cumulativeTo,
        CancellationToken cancellationToken)
    {
        var entries = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId
                && x.LegalEntityId == legalEntityId
                && x.Status == JournalStatuses.Posted);

        entries = cumulativeTo
            ? entries.Where(x => x.EntryDate <= to)
            : entries.Where(x => x.EntryDate >= from && x.EntryDate <= to);

        var rows = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in entries on line.JournalEntryId equals entry.Id
                where line.TenantId == tenantId
                    && entry.TenantId == tenantId
                group line by line.AccountId into grouped
                select new
                {
                    AccountId = grouped.Key,
                    Debit = grouped.Sum(line => line.Debit),
                    Credit = grouped.Sum(line => line.Credit),
                })
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new AccountTotal(row.AccountId, row.Debit, row.Credit))
            .ToList();
    }

    private static bool IncludedInStatement(string accountType, bool balanceSheet) =>
        balanceSheet
            ? accountType == AccountTypes.Asset
                || accountType == AccountTypes.Liability
                || accountType == AccountTypes.Equity
            : accountType == AccountTypes.Revenue || accountType == AccountTypes.Expense;

    private static decimal AccountAmount(Account account, AccountTotal? total) =>
        SignedAmount(account.NormalBalance, total?.Debit ?? 0m, total?.Credit ?? 0m);

    private static decimal SignedAmount(string normalBalance, decimal debit, decimal credit)
    {
        var roundedDebit = Amounts.RoundMoney(debit);
        var roundedCredit = Amounts.RoundMoney(credit);

        return Amounts.RoundMoney(
            string.Equals(normalBalance, NormalBalances.Credit, StringComparison.Ordinal)
                ? roundedCredit - roundedDebit
                : roundedDebit - roundedCredit);
    }

    private sealed record AccountTotal(Guid AccountId, decimal Debit, decimal Credit);
}
