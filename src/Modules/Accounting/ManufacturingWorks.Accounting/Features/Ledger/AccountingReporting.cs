using ManufacturingWorks.Contracts.Accounting;
using ManufacturingWorks.Contracts.MasterData;
using Microsoft.EntityFrameworkCore;

namespace ManufacturingWorks.Accounting;

public sealed class AccountingReporting(
    AccountingDbContext database,
    IBusinessPartnerDirectory partners) : IAccountingReporting
{
    private const string IncomeStatement = "income-statement";
    private const string BalanceSheet = "balance-sheet";
    private const string CashFlow = "cash-flow";
    private const string ZeroBalanceReason = "zero_balance";

    public async Task<TrialBalanceResult> GetTrialBalance(
        TrialBalanceQuery query,
        CancellationToken cancellationToken)
    {
        EnsureQueryRange(query.LegalEntityId, query.From, query.To);
        var accounts = await AccountsAsync(query.TenantId, query.LegalEntityId, cancellationToken);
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
            CashFlow => CashFlow,
            _ => throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "statement must be income-statement, balance-sheet, or cash-flow.",
                new Dictionary<string, string>
                {
                    ["statement"] = "income-statement, balance-sheet, or cash-flow."
                })
        };

        if (statement == CashFlow)
        {
            return await CashFlowAsync(query, cancellationToken);
        }

        var balanceSheet = statement == BalanceSheet;
        EnsureQueryRange(query.LegalEntityId, query.From, query.To);
        var accounts = await AccountsAsync(query.TenantId, query.LegalEntityId, cancellationToken);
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
                    new AccountingReportSection("net_income", netAmount)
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
                new AccountingReportSection("liabilities_and_equity", Amounts.RoundMoney(liabilities + equity))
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
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.IsControl
                && x.ControlKind != null)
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
                    Credit = grouped.Sum(line => line.Credit)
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
                        && receipt.LegalEntityId == query.LegalEntityId
                        && invoiceIds.Contains(allocation.CustomerInvoiceId)
                        && receipt.Status == SubledgerStatuses.Posted
                        && receipt.ValueDate <= query.AsOfDate
                    group allocation by allocation.CustomerInvoiceId into grouped
                    select new
                    {
                        InvoiceId = grouped.Key,
                        Amount = grouped.Sum(x => x.Amount)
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
                    Amount = grouped.Sum(x => x.GrossAmount)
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

    public async Task<ApOpenItemsResult> GetApOpenItems(
        ApOpenItemsQuery query,
        CancellationToken cancellationToken)
    {
        var cutoff = query.InvoiceDateTo ?? query.AsOfDate;
        var rows = await database.SupplierInvoices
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
                    from allocation in database.SupplierPaymentAllocations.AsNoTracking()
                    join payment in database.SupplierPayments.AsNoTracking()
                        on allocation.SupplierPaymentId equals payment.Id
                    where allocation.TenantId == query.TenantId
                        && payment.TenantId == query.TenantId
                        && payment.LegalEntityId == query.LegalEntityId
                        && invoiceIds.Contains(allocation.SupplierInvoiceId)
                        && payment.Status == SubledgerStatuses.Posted
                        && payment.PaymentDate <= query.AsOfDate
                    group allocation by allocation.SupplierInvoiceId into grouped
                    select new
                    {
                        InvoiceId = grouped.Key,
                        Amount = grouped.Sum(x => x.Amount)
                    })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
        var notes = invoiceIds.Length == 0
            ? new Dictionary<Guid, decimal>()
            : await database.SupplierNotes
                .AsNoTracking()
                .Where(x => x.TenantId == query.TenantId
                    && x.LegalEntityId == query.LegalEntityId
                    && x.Status == SubledgerStatuses.Posted
                    && x.NoteDate <= query.AsOfDate
                    && invoiceIds.Contains(x.CorrectsInvoiceId))
                .GroupBy(x => x.CorrectsInvoiceId)
                .Select(grouped => new
                {
                    InvoiceId = grouped.Key,
                    Amount = grouped.Sum(x => x.Kind == SupplierNoteKinds.Debit ? x.GrossAmount : -x.GrossAmount)
                })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
        var items = new List<ApOpenItem>(rows.Count);

        foreach (var invoice in rows)
        {
            var allocated = Amounts.RoundMoney(allocations.GetValueOrDefault(invoice.Id));
            var noted = Amounts.RoundMoney(notes.GetValueOrDefault(invoice.Id));
            var settled = Amounts.RoundMoney(allocated - noted);
            var open = Amounts.RoundMoney(invoice.GrossAmount - settled);

            if (open <= 0m)
            {
                continue;
            }

            items.Add(new ApOpenItem(
                invoice.LegalEntityId,
                invoice.Id,
                invoice.SupplierId,
                invoice.Number,
                invoice.SupplierInvoiceNumber,
                invoice.InvoiceDate,
                invoice.DueDate,
                string.IsNullOrWhiteSpace(invoice.Currency) ? query.Currency : invoice.Currency,
                settled > 0m ? SubledgerStatuses.PartiallyPaid : SubledgerStatuses.Posted,
                Math.Max(0, query.AsOfDate.DayNumber - invoice.DueDate.DayNumber),
                Amounts.RoundMoney(invoice.GrossAmount),
                open));
        }

        return new ApOpenItemsResult(
            query.LegalEntityId,
            query.AsOfDate,
            query.Currency,
            items);
    }

    public async Task<IntercompanySummaryResult> GetIntercompanySummary(
        IntercompanySummaryQuery query,
        CancellationToken cancellationToken)
    {
        var salesRows = await database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.Status != SubledgerStatuses.Draft
                && x.InvoiceDate <= query.AsOfDate)
            .Select(x => new { x.CustomerId, x.Currency, x.GrossAmount })
            .ToListAsync(cancellationToken);
        var purchaseRows = await database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.Status != SubledgerStatuses.Draft
                && x.InvoiceDate <= query.AsOfDate)
            .Select(x => new { x.SupplierId, x.Currency, x.GrossAmount })
            .ToListAsync(cancellationToken);
        var receivables = await GetArOpenItems(
            new ArOpenItemsQuery(query.TenantId, query.LegalEntityId, query.AsOfDate, null, query.Currency),
            cancellationToken);
        var payables = await GetApOpenItems(
            new ApOpenItemsQuery(query.TenantId, query.LegalEntityId, query.AsOfDate, null, query.Currency),
            cancellationToken);

        var invoicedSales = GroupAmounts(salesRows.Select(x => (x.CustomerId, x.Currency, x.GrossAmount)));
        var invoicedPurchases = GroupAmounts(purchaseRows.Select(x => (x.SupplierId, x.Currency, x.GrossAmount)));
        var openReceivables = GroupAmounts(receivables.Items.Select(x => (x.CustomerId, x.Currency, x.OpenAmount)));
        var openPayables = GroupAmounts(payables.Items.Select(x => (x.SupplierId, x.Currency, x.OpenAmount)));

        var keys = new HashSet<(Guid PartnerId, string Currency)>(invoicedSales.Keys);
        keys.UnionWith(invoicedPurchases.Keys);
        keys.UnionWith(openReceivables.Keys);
        keys.UnionWith(openPayables.Keys);

        var counterparts = new Dictionary<Guid, Guid?>();

        foreach (var partnerId in keys.Select(x => x.PartnerId).Distinct())
        {
            try
            {
                counterparts[partnerId] = (await partners.Get(query.TenantId, partnerId, cancellationToken)).LegalEntityId;
            }
            catch (Rejection)
            {
                counterparts[partnerId] = null;
            }
        }

        var items = new List<IntercompanySummaryItem>();

        foreach (var (partnerId, currency) in keys)
        {
            var counterpart = counterparts[partnerId];

            if (counterpart is null || counterpart.Value == query.LegalEntityId)
            {
                continue;
            }

            items.Add(new IntercompanySummaryItem(
                partnerId,
                counterpart.Value,
                currency,
                Amounts.RoundMoney(invoicedSales.GetValueOrDefault((partnerId, currency))),
                Amounts.RoundMoney(openReceivables.GetValueOrDefault((partnerId, currency))),
                Amounts.RoundMoney(invoicedPurchases.GetValueOrDefault((partnerId, currency))),
                Amounts.RoundMoney(openPayables.GetValueOrDefault((partnerId, currency)))));
        }

        return new IntercompanySummaryResult(
            query.LegalEntityId,
            query.AsOfDate,
            query.Currency,
            items.OrderBy(x => x.PartnerId).ThenBy(x => x.Currency, StringComparer.Ordinal).ToList());
    }

    private static Dictionary<(Guid PartnerId, string Currency), decimal> GroupAmounts(
        IEnumerable<(Guid PartnerId, string Currency, decimal Amount)> rows)
    {
        var totals = new Dictionary<(Guid PartnerId, string Currency), decimal>();

        foreach (var (partnerId, currency, amount) in rows)
        {
            var key = (partnerId, currency.Trim().ToUpperInvariant());
            totals[key] = totals.GetValueOrDefault(key) + amount;
        }

        return totals;
    }

    private async Task<FinancialStatementResult> CashFlowAsync(
        FinancialStatementQuery query,
        CancellationToken cancellationToken)
    {
        EnsureQueryRange(query.LegalEntityId, query.From, query.To);
        var accounts = await AccountsAsync(query.TenantId, query.LegalEntityId, cancellationToken);
        var cashAccounts = accounts
            .Where(account => string.Equals(account.ControlKind?.Trim(), "bank", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var cashIds = cashAccounts.Select(account => account.Id).ToHashSet();
        var byId = accounts.ToDictionary(account => account.Id);

        if (cashAccounts.Count == 0)
        {
            return new FinancialStatementResult(
                query.LegalEntityId,
                CashFlow,
                query.From,
                query.To,
                "period",
                query.Currency,
                [],
                [
                    new AccountingReportSection("operating", 0m),
                    new AccountingReportSection("investing", 0m),
                    new AccountingReportSection("financing", 0m),
                    new AccountingReportSection("net_change_cash", 0m),
                    new AccountingReportSection("opening_cash", 0m),
                    new AccountingReportSection("closing_cash", 0m)
                ],
                0m,
                0m,
                0m);
        }

        var openingTotals = await AccountTotalsAsync(
            query.TenantId,
            query.LegalEntityId,
            query.From,
            query.From.AddDays(-1),
            true,
            cancellationToken);
        var openingByAccount = openingTotals
            .Where(total => cashIds.Contains(total.AccountId))
            .ToDictionary(total => total.AccountId);
        var opening = Amounts.RoundMoney(cashAccounts.Sum(account =>
            SignedAmount(account.NormalBalance, openingByAccount.GetValueOrDefault(account.Id)?.Debit ?? 0m, openingByAccount.GetValueOrDefault(account.Id)?.Credit ?? 0m)));

        var entries = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId
                && x.LegalEntityId == query.LegalEntityId
                && x.Status == JournalStatuses.Posted
                && x.EntryDate >= query.From
                && x.EntryDate <= query.To);
        var cashLines = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in entries on line.JournalEntryId equals entry.Id
                where line.TenantId == query.TenantId
                    && entry.TenantId == query.TenantId
                    && cashIds.Contains(line.AccountId)
                select new
                {
                    line.JournalEntryId,
                    line.AccountId,
                    line.Debit,
                    line.Credit
                })
            .ToListAsync(cancellationToken);
        var entryIds = cashLines.Select(line => line.JournalEntryId).Distinct().ToArray();
        var counterpartLines = entryIds.Length == 0
            ? []
            : await database.JournalLines
                .AsNoTracking()
                .Where(x => x.TenantId == query.TenantId && entryIds.Contains(x.JournalEntryId) && !cashIds.Contains(x.AccountId))
                .Select(x => new { x.JournalEntryId, x.AccountId, x.Debit, x.Credit })
                .ToListAsync(cancellationToken);
        var counterpartsByEntry = counterpartLines
            .GroupBy(line => line.JournalEntryId)
            .ToDictionary(group => group.Key, group => group.ToList());

        var buckets = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["operating"] = 0m,
            ["investing"] = 0m,
            ["financing"] = 0m
        };
        var perAccount = cashAccounts.ToDictionary(
            account => account.Id,
            _ => (Debit: 0m, Credit: 0m));
        var totalDebit = 0m;
        var totalCredit = 0m;

        foreach (var line in cashLines)
        {
            var account = byId[line.AccountId];
            var signed = SignedAmount(account.NormalBalance, line.Debit, line.Credit);
            totalDebit += line.Debit;
            totalCredit += line.Credit;
            var current = perAccount[account.Id];
            perAccount[account.Id] = (
                Amounts.RoundMoney(current.Debit + line.Debit),
                Amounts.RoundMoney(current.Credit + line.Credit));

            var counterparts = counterpartsByEntry.GetValueOrDefault(line.JournalEntryId, []);
            var dominant = counterparts.Count == 0
                ? null
                : counterparts.OrderByDescending(x => Math.Abs(x.Debit - x.Credit)).First();
            var bucket = dominant is null || !byId.TryGetValue(dominant.AccountId, out var counterpartAccount)
                ? "operating"
                : ClassifyCashFlow(counterpartAccount);
            buckets[bucket] = Amounts.RoundMoney(buckets[bucket] + signed);
        }

        var operating = Amounts.RoundMoney(buckets["operating"]);
        var investing = Amounts.RoundMoney(buckets["investing"]);
        var financing = Amounts.RoundMoney(buckets["financing"]);
        var netChange = Amounts.RoundMoney(operating + investing + financing);

        var lines = cashAccounts
            .Select(account =>
            {
                var totals = perAccount[account.Id];
                var amount = SignedAmount(account.NormalBalance, totals.Debit, totals.Credit);
                return new AccountingReportLine(
                    account.Id,
                    account.Code,
                    account.Name,
                    account.AccountType,
                    account.NormalBalance,
                    account.ControlKind,
                    totals.Debit,
                    totals.Credit,
                    Amounts.RoundMoney(totals.Debit - totals.Credit),
                    amount,
                    amount == 0m,
                    amount == 0m ? ZeroBalanceReason : null);
            })
            .ToList();

        return new FinancialStatementResult(
            query.LegalEntityId,
            CashFlow,
            query.From,
            query.To,
            "period",
            query.Currency,
            lines,
            [
                new AccountingReportSection("operating", operating),
                new AccountingReportSection("investing", investing),
                new AccountingReportSection("financing", financing),
                new AccountingReportSection("net_change_cash", netChange),
                new AccountingReportSection("opening_cash", opening),
                new AccountingReportSection("closing_cash", Amounts.RoundMoney(opening + netChange))
            ],
            Amounts.RoundMoney(totalDebit),
            Amounts.RoundMoney(totalCredit),
            netChange);
    }

    private static string ClassifyCashFlow(Account counterpart)
    {
        var kind = counterpart.ControlKind?.Trim().ToLowerInvariant();

        if (kind is "ar" or "ap" or "tax" or "tax_output" or "tax_input" or "inventory" or "wip" or "gr_ir")
        {
            return "operating";
        }

        return counterpart.AccountType switch
        {
            AccountTypes.Asset => "investing",
            AccountTypes.Liability or AccountTypes.Equity => "financing",
            _ => "operating"
        };
    }

    private static void EnsureQueryRange(Guid legalEntityId, DateOnly from, DateOnly to)
    {
        if (legalEntityId == Guid.Empty)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "legalEntityId is required.",
                new Dictionary<string, string> { ["legalEntityId"] = "Required." });
        }

        if (from == default || to == default)
        {
            var fields = new Dictionary<string, string>();

            if (from == default)
            {
                fields["from"] = "Required.";
            }

            if (to == default)
            {
                fields["to"] = "Required.";
            }

            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "from and to are required together.",
                fields);
        }

        if (to < from)
        {
            throw new Rejection(
                RejectionCodes.PLATFORM_SETTING_VALUE_INVALID,
                "to may not precede from.",
                new Dictionary<string, string> { ["to"] = "On or after from." });
        }
    }

    private Task<List<Account>> AccountsAsync(Guid tenantId, Guid legalEntityId, CancellationToken cancellationToken) =>
        database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId)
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
                    Credit = grouped.Sum(line => line.Credit)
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
