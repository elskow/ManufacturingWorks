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
            query.TenantId, query.LegalEntityId, query.From, query.To, false, cancellationToken);
        var byAccount = totals.ToDictionary(x => x.AccountId);
        var lines = new List<AccountingReportLine>(accounts.Count);
        var totalDebit = 0m;
        var totalCredit = 0m;

        foreach (var account in accounts)
        {
            var (debit, credit) = LineAmounts(byAccount.GetValueOrDefault(account.Id));
            totalDebit += debit;
            totalCredit += credit;
            lines.Add(ReportLine(account, debit, credit, debit == 0m && credit == 0m));
        }

        return new TrialBalanceResult(
            query.LegalEntityId, query.From, query.To, query.Currency, lines,
            Amounts.RoundMoney(totalDebit), Amounts.RoundMoney(totalCredit));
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
                "statement",
                "income-statement, balance-sheet, or cash-flow.")
        };

        if (statement == CashFlow)
        {
            return await CashFlowAsync(query, cancellationToken);
        }

        var balanceSheet = statement == BalanceSheet;
        EnsureQueryRange(query.LegalEntityId, query.From, query.To);
        var accounts = await AccountsAsync(query.TenantId, query.LegalEntityId, cancellationToken);
        var totals = await AccountTotalsAsync(
            query.TenantId, query.LegalEntityId, query.From, query.To, balanceSheet, cancellationToken);
        var byAccount = totals.ToDictionary(x => x.AccountId);
        var lines = new List<AccountingReportLine>();
        var totalDebit = 0m;
        var totalCredit = 0m;

        foreach (var account in accounts.Where(account => IncludedInStatement(account.AccountType, balanceSheet)))
        {
            var (debit, credit) = LineAmounts(byAccount.GetValueOrDefault(account.Id));
            var excluded = SignedAmount(account.NormalBalance, debit, credit) == 0m;
            totalDebit += debit;
            totalCredit += credit;
            lines.Add(ReportLine(account, debit, credit, excluded));
        }

        var included = lines.Where(line => !line.Excluded).ToList();
        var roundedDebit = Amounts.RoundMoney(totalDebit);
        var roundedCredit = Amounts.RoundMoney(totalCredit);

        if (!balanceSheet)
        {
            var revenue = SectionTotal(included, AccountTypes.Revenue);
            var expense = SectionTotal(included, AccountTypes.Expense);
            var netAmount = Amounts.RoundMoney(revenue - expense);

            return new FinancialStatementResult(
                query.LegalEntityId, statement, query.From, query.To, "period", query.Currency, lines,
                Sections(("revenue", revenue), ("expense", expense), ("net_income", netAmount)),
                roundedDebit, roundedCredit, netAmount);
        }

        var earnings = Amounts.RoundMoney(
            AccountTypeTotal(accounts, byAccount, AccountTypes.Revenue)
            - AccountTypeTotal(accounts, byAccount, AccountTypes.Expense));
        var assets = SectionTotal(included, AccountTypes.Asset);
        var liabilities = SectionTotal(included, AccountTypes.Liability);
        var equity = Amounts.RoundMoney(
            included.Where(line => line.AccountType == AccountTypes.Equity).Sum(line => line.Amount) + earnings);

        if (earnings != 0m)
        {
            lines.Add(new AccountingReportLine(
                Guid.Empty, "3999", "Current earnings", AccountTypes.Equity, NormalBalances.Credit,
                null, 0m, 0m, earnings, earnings, false, null));
        }

        return new FinancialStatementResult(
            query.LegalEntityId, statement, query.From, query.To, "cumulative_to", query.Currency, lines,
            Sections(
                ("assets", assets),
                ("liabilities", liabilities),
                ("equity", equity),
                ("liabilities_and_equity", Amounts.RoundMoney(liabilities + equity))),
            roundedDebit, roundedCredit, null);
    }

    public async Task<ControlBalancesResult> GetControlBalances(
        ControlBalancesQuery query,
        CancellationToken cancellationToken)
    {
        var allAccounts = await database.Accounts
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId && x.LegalEntityId == query.LegalEntityId
                && x.IsControl && x.ControlKind != null)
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
            .Where(x => x.TenantId == query.TenantId && x.LegalEntityId == query.LegalEntityId
                && x.Status == JournalStatuses.Posted && x.EntryDate <= query.AsOfDate);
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
                    account.Id, account.Code, account.Name, account.NormalBalance,
                    account.ControlKind!.Trim().ToLowerInvariant(), balance);
            })
            .ToList();

        return new ControlBalancesResult(query.LegalEntityId, query.AsOfDate, query.Currency, rows);
    }

    public async Task<ArOpenItemsResult> GetArOpenItems(
        ArOpenItemsQuery query,
        CancellationToken cancellationToken)
    {
        var scope = new OpenScope(query.TenantId, query.LegalEntityId, query.AsOfDate, query.Currency);
        var rows = await ArInvoicesAsync(scope, query.InvoiceDateTo ?? query.AsOfDate, cancellationToken);
        var items = await ArOpenItemsAsync(scope, rows, cancellationToken);

        return new ArOpenItemsResult(
            query.LegalEntityId,
            query.AsOfDate,
            query.Currency,
            items.Select(item => new ArOpenItem(
                item.Invoice.LegalEntityId, item.Invoice.Id, item.Invoice.PartnerId, item.Invoice.Number,
                item.Invoice.InvoiceDate, item.Invoice.DueDate, item.Currency, item.Status,
                item.DaysOverdue, item.GrossAmount, item.OpenAmount)).ToList());
    }

    private Task<List<InvoiceRow>> ArInvoicesAsync(
        OpenScope scope,
        DateOnly invoiceDateTo,
        CancellationToken cancellationToken) =>
        database.CustomerInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == scope.TenantId && x.LegalEntityId == scope.LegalEntityId
                && x.Status != SubledgerStatuses.Draft && x.InvoiceDate <= invoiceDateTo)
            .OrderBy(x => x.DueDate).ThenBy(x => x.Number)
            .Select(x => new InvoiceRow(
                x.Id, x.LegalEntityId, x.CustomerId, x.Number, "",
                x.InvoiceDate, x.DueDate, x.Currency, x.GrossAmount))
            .ToListAsync(cancellationToken);

    private async Task<List<OpenItemFacts>> ArOpenItemsAsync(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        CancellationToken cancellationToken)
    {
        var allocations = await ArAllocationsAsync(scope, rows, cancellationToken);
        var credits = await ArCreditsAsync(scope, rows, cancellationToken);
        return OpenItems(scope, rows, allocations, credits, 1);
    }

    private Task<Dictionary<Guid, decimal>> ArAllocationsAsync(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        CancellationToken cancellationToken)
    {
        var invoiceIds = rows.Select(row => row.Id).ToArray();

        return invoiceIds.Length == 0
            ? Task.FromResult(new Dictionary<Guid, decimal>())
            : (from allocation in database.CustomerReceiptAllocations.AsNoTracking()
               join receipt in database.CustomerReceipts.AsNoTracking()
                   on allocation.CustomerReceiptId equals receipt.Id
               where allocation.TenantId == scope.TenantId && receipt.TenantId == scope.TenantId
                   && receipt.LegalEntityId == scope.LegalEntityId
                   && invoiceIds.Contains(allocation.CustomerInvoiceId)
                   && receipt.Status == SubledgerStatuses.Posted && receipt.ValueDate <= scope.AsOfDate
               group allocation by allocation.CustomerInvoiceId into grouped
               select new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
    }

    private Task<Dictionary<Guid, decimal>> ArCreditsAsync(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        CancellationToken cancellationToken)
    {
        var invoiceIds = rows.Select(row => row.Id).ToArray();

        return invoiceIds.Length == 0
            ? Task.FromResult(new Dictionary<Guid, decimal>())
            : database.CustomerCreditNotes
                .AsNoTracking()
                .Where(x => x.TenantId == scope.TenantId && x.LegalEntityId == scope.LegalEntityId
                    && x.Status == SubledgerStatuses.Posted && x.CreditDate <= scope.AsOfDate
                    && invoiceIds.Contains(x.CorrectsInvoiceId))
                .GroupBy(x => x.CorrectsInvoiceId)
                .Select(grouped => new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.GrossAmount) })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
    }

    public async Task<ApOpenItemsResult> GetApOpenItems(
        ApOpenItemsQuery query,
        CancellationToken cancellationToken)
    {
        var scope = new OpenScope(query.TenantId, query.LegalEntityId, query.AsOfDate, query.Currency);
        var rows = await ApInvoicesAsync(scope, query.InvoiceDateTo ?? query.AsOfDate, cancellationToken);
        var items = await ApOpenItemsAsync(scope, rows, cancellationToken);

        return new ApOpenItemsResult(
            query.LegalEntityId,
            query.AsOfDate,
            query.Currency,
            items.Select(item => new ApOpenItem(
                item.Invoice.LegalEntityId, item.Invoice.Id, item.Invoice.PartnerId, item.Invoice.Number,
                item.Invoice.SupplierInvoiceNumber, item.Invoice.InvoiceDate, item.Invoice.DueDate,
                item.Currency, item.Status, item.DaysOverdue, item.GrossAmount, item.OpenAmount)).ToList());
    }

    private Task<List<InvoiceRow>> ApInvoicesAsync(
        OpenScope scope,
        DateOnly invoiceDateTo,
        CancellationToken cancellationToken) =>
        database.SupplierInvoices
            .AsNoTracking()
            .Where(x => x.TenantId == scope.TenantId && x.LegalEntityId == scope.LegalEntityId
                && x.Status != SubledgerStatuses.Draft && x.InvoiceDate <= invoiceDateTo)
            .OrderBy(x => x.DueDate).ThenBy(x => x.Number)
            .Select(x => new InvoiceRow(
                x.Id, x.LegalEntityId, x.SupplierId, x.Number, x.SupplierInvoiceNumber,
                x.InvoiceDate, x.DueDate, x.Currency, x.GrossAmount))
            .ToListAsync(cancellationToken);

    private async Task<List<OpenItemFacts>> ApOpenItemsAsync(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        CancellationToken cancellationToken)
    {
        var allocations = await ApAllocationsAsync(scope, rows, cancellationToken);
        var notes = await ApNotesAsync(scope, rows, cancellationToken);
        return OpenItems(scope, rows, allocations, notes, -1);
    }

    private Task<Dictionary<Guid, decimal>> ApAllocationsAsync(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        CancellationToken cancellationToken)
    {
        var invoiceIds = rows.Select(row => row.Id).ToArray();

        return invoiceIds.Length == 0
            ? Task.FromResult(new Dictionary<Guid, decimal>())
            : (from allocation in database.SupplierPaymentAllocations.AsNoTracking()
               join payment in database.SupplierPayments.AsNoTracking()
                   on allocation.SupplierPaymentId equals payment.Id
               where allocation.TenantId == scope.TenantId && payment.TenantId == scope.TenantId
                   && payment.LegalEntityId == scope.LegalEntityId
                   && invoiceIds.Contains(allocation.SupplierInvoiceId)
                   && payment.Status == SubledgerStatuses.Posted && payment.PaymentDate <= scope.AsOfDate
               group allocation by allocation.SupplierInvoiceId into grouped
               select new { InvoiceId = grouped.Key, Amount = grouped.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
    }

    private Task<Dictionary<Guid, decimal>> ApNotesAsync(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        CancellationToken cancellationToken)
    {
        var invoiceIds = rows.Select(row => row.Id).ToArray();

        return invoiceIds.Length == 0
            ? Task.FromResult(new Dictionary<Guid, decimal>())
            : database.SupplierNotes
                .AsNoTracking()
                .Where(x => x.TenantId == scope.TenantId && x.LegalEntityId == scope.LegalEntityId
                    && x.Status == SubledgerStatuses.Posted && x.NoteDate <= scope.AsOfDate
                    && invoiceIds.Contains(x.CorrectsInvoiceId))
                .GroupBy(x => x.CorrectsInvoiceId)
                .Select(grouped => new
                {
                    InvoiceId = grouped.Key,
                    Amount = grouped.Sum(x => x.Kind == SupplierNoteKinds.Debit ? x.GrossAmount : -x.GrossAmount)
                })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Amount, cancellationToken);
    }

    private static List<OpenItemFacts> OpenItems(
        OpenScope scope,
        IReadOnlyList<InvoiceRow> rows,
        IReadOnlyDictionary<Guid, decimal> allocations,
        IReadOnlyDictionary<Guid, decimal> adjustments,
        int adjustmentSign)
    {
        var items = new List<OpenItemFacts>(rows.Count);

        foreach (var invoice in rows)
        {
            var allocated = Amounts.RoundMoney(allocations.GetValueOrDefault(invoice.Id));
            var adjusted = Amounts.RoundMoney(adjustments.GetValueOrDefault(invoice.Id));
            var settled = Amounts.RoundMoney(allocated + adjustmentSign * adjusted);
            var open = Amounts.RoundMoney(invoice.GrossAmount - settled);

            if (open <= 0m)
            {
                continue;
            }

            items.Add(new OpenItemFacts(
                invoice,
                string.IsNullOrWhiteSpace(invoice.Currency) ? scope.Currency : invoice.Currency,
                settled > 0m ? SubledgerStatuses.PartiallyPaid : SubledgerStatuses.Posted,
                Math.Max(0, scope.AsOfDate.DayNumber - invoice.DueDate.DayNumber),
                Amounts.RoundMoney(invoice.GrossAmount),
                open));
        }

        return items;
    }

    public async Task<IntercompanySummaryResult> GetIntercompanySummary(
        IntercompanySummaryQuery query,
        CancellationToken cancellationToken)
    {
        var scope = new OpenScope(query.TenantId, query.LegalEntityId, query.AsOfDate, query.Currency);
        var salesRows = await ArInvoicesAsync(scope, query.AsOfDate, cancellationToken);
        var purchaseRows = await ApInvoicesAsync(scope, query.AsOfDate, cancellationToken);
        var receivables = await ArOpenItemsAsync(scope, salesRows, cancellationToken);
        var payables = await ApOpenItemsAsync(scope, purchaseRows, cancellationToken);

        var invoicedSales = GroupAmounts(salesRows.Select(x => (x.PartnerId, x.Currency, x.GrossAmount)));
        var invoicedPurchases = GroupAmounts(purchaseRows.Select(x => (x.PartnerId, x.Currency, x.GrossAmount)));
        var openReceivables = GroupAmounts(receivables.Select(x => (x.Invoice.PartnerId, x.Currency, x.OpenAmount)));
        var openPayables = GroupAmounts(payables.Select(x => (x.Invoice.PartnerId, x.Currency, x.OpenAmount)));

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
                query.LegalEntityId, CashFlow, query.From, query.To, "period", query.Currency, [],
                Sections(
                    ("operating", 0m), ("investing", 0m), ("financing", 0m),
                    ("net_change_cash", 0m), ("opening_cash", 0m), ("closing_cash", 0m)),
                0m, 0m, 0m);
        }

        var openingTotals = await AccountTotalsAsync(
            query.TenantId, query.LegalEntityId, query.From, query.From.AddDays(-1), true, cancellationToken);
        var openingByAccount = openingTotals
            .Where(total => cashIds.Contains(total.AccountId))
            .ToDictionary(total => total.AccountId);
        var opening = Amounts.RoundMoney(cashAccounts.Sum(account =>
            SignedAmount(
                account.NormalBalance,
                openingByAccount.GetValueOrDefault(account.Id)?.Debit ?? 0m,
                openingByAccount.GetValueOrDefault(account.Id)?.Credit ?? 0m)));

        var entries = database.JournalEntries
            .AsNoTracking()
            .Where(x => x.TenantId == query.TenantId && x.LegalEntityId == query.LegalEntityId
                && x.Status == JournalStatuses.Posted
                && x.EntryDate >= query.From && x.EntryDate <= query.To);
        var cashLines = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in entries on line.JournalEntryId equals entry.Id
                where line.TenantId == query.TenantId && entry.TenantId == query.TenantId
                    && cashIds.Contains(line.AccountId)
                select new CashMovement(line.JournalEntryId, line.AccountId, line.Debit, line.Credit))
            .ToListAsync(cancellationToken);
        var entryIds = cashLines.Select(line => line.JournalEntryId).Distinct().ToArray();
        var counterpartLines = entryIds.Length == 0
            ? new List<CashMovement>()
            : await database.JournalLines
                .AsNoTracking()
                .Where(x => x.TenantId == query.TenantId && entryIds.Contains(x.JournalEntryId)
                    && !cashIds.Contains(x.AccountId))
                .Select(x => new CashMovement(x.JournalEntryId, x.AccountId, x.Debit, x.Credit))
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
        var perAccount = cashAccounts.ToDictionary(account => account.Id, _ => (Debit: 0m, Credit: 0m));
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
                    account.Id, account.Code, account.Name, account.AccountType, account.NormalBalance,
                    account.ControlKind, totals.Debit, totals.Credit,
                    Amounts.RoundMoney(totals.Debit - totals.Credit), amount,
                    amount == 0m, amount == 0m ? ZeroBalanceReason : null);
            })
            .ToList();

        return new FinancialStatementResult(
            query.LegalEntityId, CashFlow, query.From, query.To, "period", query.Currency, lines,
            Sections(
                ("operating", operating), ("investing", investing), ("financing", financing),
                ("net_change_cash", netChange), ("opening_cash", opening),
                ("closing_cash", Amounts.RoundMoney(opening + netChange))),
            Amounts.RoundMoney(totalDebit), Amounts.RoundMoney(totalCredit), netChange);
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
        AccountingRequest.RequireLegalEntityId(legalEntityId);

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
                "to",
                "On or after from.");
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
            .Where(x => x.TenantId == tenantId && x.LegalEntityId == legalEntityId
                && x.Status == JournalStatuses.Posted);

        entries = cumulativeTo
            ? entries.Where(x => x.EntryDate <= to)
            : entries.Where(x => x.EntryDate >= from && x.EntryDate <= to);

        var rows = await (
                from line in database.JournalLines.AsNoTracking()
                join entry in entries on line.JournalEntryId equals entry.Id
                where line.TenantId == tenantId && entry.TenantId == tenantId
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

    private static (decimal Debit, decimal Credit) LineAmounts(AccountTotal? total) =>
        (Amounts.RoundMoney(total?.Debit ?? 0m), Amounts.RoundMoney(total?.Credit ?? 0m));

    private static AccountingReportLine ReportLine(
        Account account,
        decimal debit,
        decimal credit,
        bool excluded) =>
        new(
            account.Id, account.Code, account.Name, account.AccountType, account.NormalBalance,
            account.ControlKind, debit, credit, Amounts.RoundMoney(debit - credit),
            SignedAmount(account.NormalBalance, debit, credit),
            excluded, excluded ? ZeroBalanceReason : null);

    private static decimal SectionTotal(IReadOnlyList<AccountingReportLine> lines, string accountType) =>
        Amounts.RoundMoney(lines
            .Where(line => line.AccountType == accountType)
            .Sum(line => line.Amount));

    private static decimal AccountTypeTotal(
        IReadOnlyList<Account> accounts,
        IReadOnlyDictionary<Guid, AccountTotal> totals,
        string accountType) =>
        accounts
            .Where(account => account.AccountType == accountType)
            .Sum(account => AccountAmount(account, totals.GetValueOrDefault(account.Id)));

    private static IReadOnlyList<AccountingReportSection> Sections(params (string Section, decimal Amount)[] items) =>
        items.Select(item => new AccountingReportSection(item.Section, item.Amount)).ToList();

    private static bool IncludedInStatement(string accountType, bool balanceSheet) =>
        balanceSheet
            ? accountType is AccountTypes.Asset or AccountTypes.Liability or AccountTypes.Equity
            : accountType is AccountTypes.Revenue or AccountTypes.Expense;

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

    private readonly record struct OpenScope(Guid TenantId, Guid LegalEntityId, DateOnly AsOfDate, string Currency);

    private sealed record AccountTotal(Guid AccountId, decimal Debit, decimal Credit);

    private sealed record CashMovement(Guid JournalEntryId, Guid AccountId, decimal Debit, decimal Credit);

    private sealed record InvoiceRow(
        Guid Id, Guid LegalEntityId, Guid PartnerId, string Number, string SupplierInvoiceNumber,
        DateOnly InvoiceDate, DateOnly DueDate, string Currency, decimal GrossAmount);

    private sealed record OpenItemFacts(
        InvoiceRow Invoice, string Currency, string Status, int DaysOverdue,
        decimal GrossAmount, decimal OpenAmount);
}
