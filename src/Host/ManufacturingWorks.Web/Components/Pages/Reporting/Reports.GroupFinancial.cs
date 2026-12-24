using System.Globalization;
using System.Text.Json;
using ManufacturingWorks.Web.Components.Shared;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Pages.Reporting;

public partial class Reports
{
    private void BuildGroupSummaryVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                Code = TextValue(row, "legalEntityCode"),
                Name = TextValue(row, "legalEntityName"),
                ActiveItems = IntValue(row, "activeItemCount"),
                OpenPo = IntValue(row, "openPurchaseOrderCount"),
                OpenSo = IntValue(row, "openSalesOrderCount"),
                Production = IntValue(row, "productionOrdersInProgress"),
            })
            .ToList();

        _metrics =
        [
            new(UiText.T("Legal entities"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("In scope")),
            new(UiText.T("Active items"), rows.Sum(row => row.ActiveItems).ToString(CultureInfo.InvariantCulture), UiText.T("Across entities")),
            new(UiText.T("Open sales orders"), rows.Sum(row => row.OpenSo).ToString(CultureInfo.InvariantCulture), UiText.T("Awaiting fulfillment")),
            new(UiText.T("Open purchase orders"), rows.Sum(row => row.OpenPo).ToString(CultureInfo.InvariantCulture), UiText.T("Awaiting receipt")),
            new(UiText.T("In production"), rows.Sum(row => row.Production).ToString(CultureInfo.InvariantCulture), UiText.T("Production orders in progress")),
        ];

        if (rows.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Open documents by legal entity"),
                rows.Count == 1 ? UiText.T("{0} entity", rows.Count) : UiText.T("{0} entities", rows.Count),
                UiText.T("Open sales orders"),
                UiText.T("Open purchase orders"),
                rows.Select(row => new ReportPairedPoint(
                    $"{row.Code} · {row.Name}",
                    row.OpenSo.ToString(CultureInfo.InvariantCulture),
                    row.OpenSo,
                    row.OpenPo.ToString(CultureInfo.InvariantCulture),
                    row.OpenPo)).ToList());
        }
    }

    private void BuildGroupFinancialVisuals()
    {
        var currency = _envelope?.Currency;
        var inventory = 0m;
        var wip = 0m;
        var receivable = 0m;
        var payable = 0m;
        var revenue = 0m;
        var hasTotal = false;

        if (_groupTotal is { } total && total.ValueKind == JsonValueKind.Object
            && TryGet(total, "inventoryValue", out var inventoryElement)
            && TryMoney(inventoryElement, out inventory, out var inventoryCurrency))
        {
            hasTotal = true;
            if (!string.IsNullOrWhiteSpace(inventoryCurrency))
            {
                currency = inventoryCurrency;
            }

            if (TryGet(total, "workInProgress", out var wipElement) && TryMoney(wipElement, out var wipAmount, out _))
            {
                wip = wipAmount;
            }

            if (TryGet(total, "accountsReceivable", out var receivableElement) && TryMoney(receivableElement, out var receivableAmount, out _))
            {
                receivable = receivableAmount;
            }

            if (TryGet(total, "accountsPayable", out var payableElement) && TryMoney(payableElement, out var payableAmount, out _))
            {
                payable = payableAmount;
            }

            if (TryGet(total, "revenue", out var revenueElement) && TryMoney(revenueElement, out var revenueAmount, out _))
            {
                revenue = revenueAmount;
            }
        }

        if (!hasTotal)
        {
            inventory = _rows.Sum(row => TryGet(row, "inventoryValue", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            wip = _rows.Sum(row => TryGet(row, "workInProgress", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            receivable = _rows.Sum(row => TryGet(row, "accountsReceivable", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            payable = _rows.Sum(row => TryGet(row, "accountsPayable", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
            revenue = _rows.Sum(row => TryGet(row, "revenue", out var element) && TryMoney(element, out var amount, out _) ? amount : 0m);
        }

        _metrics =
        [
            new(UiText.T("Legal entities"), _rows.Count.ToString(CultureInfo.InvariantCulture), _consolidation == false ? UiText.T("Not consolidated") : UiText.T("In scope")),
            new(UiText.T("Inventory value"), FormatMoney(inventory, currency), UiText.T("Inventory control balance")),
            new(UiText.T("Work in progress"), FormatMoney(wip, currency), UiText.T("WIP control balance")),
            new(UiText.T("Accounts receivable"), FormatMoney(receivable, currency), UiText.T("AR control balance")),
            new(UiText.T("Accounts payable"), FormatMoney(payable, currency), UiText.T("AP control balance")),
            new(UiText.T("Revenue"), FormatMoney(revenue, currency), UiText.T("Month to date")),
        ];

        var lineSets = new (string Label, decimal Value)[]
        {
            (UiText.T("Inventory"), inventory),
            (UiText.T("WIP"), wip),
            (UiText.T("Receivable"), receivable),
            (UiText.T("Payable"), payable),
            (UiText.T("Revenue"), revenue),
        };

        if (currency is not null && lineSets.Any(item => item.Value != 0))
        {
            _rankedItems = lineSets.Select(item => new RankedBars.Item(item.Label, item.Value)).ToList();
            _rankedCaption = _eliminations == "none"
                ? UiText.T("Group totals by line set · arithmetic sum, no eliminations")
                : UiText.T("Group totals by line set");
            _rankedFormat = value => FormatMoney(value, currency);
            _rankedToneBySign = true;
        }
    }

    private void BuildFinancialStatementVisuals()
    {
        var currency = _envelope?.Currency;
        var sections = ArrayOf(_sections)
            .Select(section => new
            {
                Key = TextValue(section, "section"),
                Amount = TryGet(section, "amount", out var amountElement) && TryMoney(amountElement, out var amount, out var amountCurrency)
                    ? (Amount: amount, Currency: amountCurrency)
                    : (Amount: 0m, Currency: ""),
            })
            .Where(section => section.Key.Length > 0)
            .ToList();

        if (_resultStatement == "trial-balance")
        {
            var debit = _totalDebit is { } debitElement && TryMoney(debitElement, out var debitAmount, out var debitCurrency) ? debitAmount : 0m;
            var credit = _totalCredit is { } creditElement && TryMoney(creditElement, out var creditAmount, out _) ? creditAmount : 0m;
            var difference = debit - credit;
            var activeAccounts = _rows.Count(row => !(TryGet(row, "excluded", out var excluded) && excluded.ValueKind == JsonValueKind.True));

            if (_totalDebit is { } totalDebitElement && TryMoney(totalDebitElement, out _, out var totalCurrency) && !string.IsNullOrWhiteSpace(totalCurrency))
            {
                currency = totalCurrency;
            }

            _metrics =
            [
                new(UiText.T("Total debit"), FormatMoney(debit, currency), UiText.T("Posted entries in period")),
                new(UiText.T("Total credit"), FormatMoney(credit, currency), UiText.T("Posted entries in period")),
                new(UiText.T("Difference"), difference == 0 ? UiText.T("Balanced") : FormatMoney(difference, currency), difference == 0 ? UiText.T("Debits equal credits") : UiText.T("Debits do not equal credits"), difference == 0 ? "success" : "danger"),
                new(UiText.T("Accounts"), activeAccounts.ToString(CultureInfo.InvariantCulture), UiText.T("Accounts with postings")),
            ];

            var activity = _rows
                .Select(row =>
                {
                    var type = TextValue(row, "accountType");
                    var debitValue = TryGet(row, "debit", out var debitElement) && TryMoney(debitElement, out var debitAmount, out _) ? debitAmount : 0m;
                    var creditValue = TryGet(row, "credit", out var creditElement) && TryMoney(creditElement, out var creditAmount, out _) ? creditAmount : 0m;
                    return new { Type = type, Activity = debitValue + creditValue };
                })
                .Where(row => row.Type.Length > 0)
                .GroupBy(row => row.Type)
                .Select(group => new
                {
                    Type = group.Key,
                    Activity = group.Sum(row => row.Activity),
                })
                .Where(group => group.Activity != 0)
                .OrderByDescending(group => group.Activity)
                .ToList();

            if (activity.Count > 0)
            {
                _rankedItems = activity.Select(group => new RankedBars.Item(Display.Label(group.Type), group.Activity)).ToList();
                _rankedCaption = UiText.T("Debit and credit activity by account type");
                _rankedFormat = value => FormatMoney(value, currency);
            }

            return;
        }

        decimal SectionAmount(string key)
        {
            var section = sections.FirstOrDefault(section => section.Key == key);
            return section is null ? 0m : section.Amount.Amount;
        }

        if (_resultStatement == "cash-flow")
        {
            var operating = SectionAmount("operating");
            var investing = SectionAmount("investing");
            var financing = SectionAmount("financing");
            var netChange = _netAmount is { } netElement && TryMoney(netElement, out var netAmount, out _)
                ? netAmount
                : SectionAmount("net_change_cash");
            var opening = SectionAmount("opening_cash");
            var closing = SectionAmount("closing_cash");
            var cashCheck = opening + netChange - closing;

            _metrics =
            [
                new(UiText.T("Operating"), FormatMoney(operating, currency), UiText.T("Operating cash flow")),
                new(UiText.T("Investing"), FormatMoney(investing, currency), UiText.T("Investing cash flow")),
                new(UiText.T("Financing"), FormatMoney(financing, currency), UiText.T("Financing cash flow")),
                new(UiText.T("Net change"), FormatMoney(netChange, currency), netChange >= 0 ? UiText.T("Cash increase for the period") : UiText.T("Cash decrease for the period"), netChange >= 0 ? "success" : "danger"),
                new(UiText.T("Opening cash"), FormatMoney(opening, currency), UiText.T("Bank balances before the period")),
                new(UiText.T("Closing cash"), FormatMoney(closing, currency), cashCheck == 0 ? UiText.T("Opening plus net change") : UiText.T("Opening plus net change differs"), cashCheck == 0 ? "success" : "danger"),
            ];

            var cashSections = sections
                .Where(section => section.Key is "operating" or "investing" or "financing")
                .ToList();

            if (cashSections.Count > 0)
            {
                _rankedItems = cashSections
                    .Select(section => new RankedBars.Item(SectionLabel(section.Key), section.Amount.Amount))
                    .ToList();
                _rankedCaption = UiText.T("Cash flow by activity");
                _rankedFormat = value => FormatMoney(value, currency);
                _rankedToneBySign = true;
            }

            return;
        }

        if (_resultStatement == "income-statement")
        {
            var revenue = SectionAmount("revenue");
            var expense = SectionAmount("expense");
            var netIncome = _netAmount is { } netElement && TryMoney(netElement, out var netAmount, out _) ? netAmount : SectionAmount("net_income");

            _metrics =
            [
                new(UiText.T("Revenue"), FormatMoney(revenue, currency), UiText.T("Statement revenue")),
                new(UiText.T("Expenses"), FormatMoney(expense, currency), UiText.T("Statement expenses")),
                new(UiText.T("Net income"), FormatMoney(netIncome, currency), netIncome >= 0 ? UiText.T("Profit for the period") : UiText.T("Loss for the period"), netIncome >= 0 ? "success" : "danger"),
            ];

            var chartSections = sections
                .Where(section => section.Key is "revenue" or "expense" or "net_income")
                .ToList();

            if (chartSections.Count > 0)
            {
                _rankedItems = chartSections.Select(section => new RankedBars.Item(SectionLabel(section.Key), section.Amount.Amount)).ToList();
                _rankedCaption = UiText.T("Statement sections");
                _rankedFormat = value => FormatMoney(value, currency);
                _rankedToneBySign = true;
            }

            return;
        }

        var assets = SectionAmount("assets");
        var liabilities = SectionAmount("liabilities");
        var equity = SectionAmount("equity");
        var check = assets - (liabilities + equity);

        _metrics =
        [
            new(UiText.T("Assets"), FormatMoney(assets, currency), UiText.T("As of period end")),
            new(UiText.T("Liabilities"), FormatMoney(liabilities, currency), UiText.T("As of period end")),
            new(UiText.T("Equity"), FormatMoney(equity, currency), UiText.T("As of period end")),
            new(UiText.T("Balance check"), check == 0 ? UiText.T("Balanced") : FormatMoney(check, currency), check == 0 ? UiText.T("Assets equal liabilities and equity") : UiText.T("Assets do not equal liabilities and equity"), check == 0 ? "success" : "danger"),
        ];

        var balanceSections = sections
            .Where(section => section.Key is "assets" or "liabilities" or "equity")
            .ToList();

        if (balanceSections.Count > 0)
        {
            _rankedItems = balanceSections.Select(section => new RankedBars.Item(SectionLabel(section.Key), section.Amount.Amount)).ToList();
            _rankedCaption = UiText.T("Balance sheet sections");
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

    private (decimal? Value, string Uom, bool Mixed) AggregateQuantity(string path)
    {
        var values = new List<(decimal Value, string Uom)>();

        foreach (var row in _rows)
        {
            if (TryGet(row, path, out var quantity) && TryQuantity(quantity, out var value, out var uom))
            {
                values.Add((value, uom));
            }
        }

        if (values.Count == 0)
        {
            return (null, "", false);
        }

        var units = values.Select(value => value.Uom).Where(uom => !string.IsNullOrWhiteSpace(uom)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (units.Count > 1)
        {
            return (null, "multiple units", true);
        }

        return (values.Sum(value => value.Value), units.FirstOrDefault() ?? "", false);
    }

}
