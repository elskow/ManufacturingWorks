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
    private void BuildSalesFulfillmentVisuals()
    {
        var ordered = AggregateQuantity("ordered");
        var delivered = AggregateQuantity("delivered");
        var invoiced = AggregateQuantity("invoiced");
        var leadTimes = _rows
            .Select(row => TryGet(row, "leadTimeDays", out var lead) && TryNumber(lead, out var leadValue) ? leadValue : (decimal?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();

        _metrics =
        [
            new(UiText.T("Ordered"), QuantityAggregateText(ordered), _rows.Count == 1 ? UiText.T("{0} order line", _rows.Count) : UiText.T("{0} order lines", _rows.Count)),
            new(UiText.T("Delivered"), QuantityAggregateText(delivered), ordered.Value > 0 && delivered.Value is not null ? UiText.T("{0} of ordered", FormatPercent((delivered.Value!.Value / ordered.Value.Value) * 100)) : UiText.T("Quantity delivered")),
            new(UiText.T("Invoiced"), QuantityAggregateText(invoiced), UiText.T("Quantity invoiced")),
            new(UiText.T("Avg lead time"), leadTimes.Count == 0 ? "—" : UiText.T("{0} days", leadTimes.Average().ToString("0.#", CultureInfo.InvariantCulture)), leadTimes.Count == 1 ? UiText.T("{0} line measured", leadTimes.Count) : UiText.T("{0} lines measured", leadTimes.Count)),
        ];

        var segments = _rows
            .Select(row => TextValue(row, "status"))
            .Where(status => status.Length > 0)
            .GroupBy(status => status)
            .OrderByDescending(group => group.Count())
            .Select(group => new ReportSegment(
                Display.Label(group.Key),
                group.Count(),
                group.Count() == 1 ? UiText.T("{0} line", group.Count()) : UiText.T("{0} lines", group.Count()),
                StatusTone(group.Key)))
            .ToList();

        if (segments.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Order lines by status"), UiText.T("{0} order lines", _rows.Count), segments);
        }
    }

    private void BuildOutstandingInvoicesVisuals()
    {
        var currency = _envelope?.Currency;
        var rows = _rows
            .Select(row =>
            {
                var open = TryGet(row, "openAmount", out var openElement) && TryMoney(openElement, out var openAmount, out var openCurrency)
                    ? (Amount: openAmount, Currency: openCurrency)
                    : (Amount: 0m, Currency: "");
                return new
                {
                    CustomerCode = TextValue(row, "customerCode"),
                    CustomerName = TextValue(row, "customerName"),
                    Open = open.Amount,
                    Currency = open.Currency,
                    DaysOverdue = IntValue(row, "daysOverdue"),
                };
            })
            .ToList();

        var currencies = rows.Select(row => row.Currency).Where(value => value.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? currency : null;

        if (currency is null)
        {
            var overdueCount = rows.Count(row => row.DaysOverdue > 0);
            var oldest = rows.Count == 0 ? 0 : rows.Max(row => row.DaysOverdue);
            _metrics =
            [
                new(UiText.T("Open amount"), UiText.T("Multiple currencies"), rows.Count == 1 ? UiText.T("{0} invoice", rows.Count) : UiText.T("{0} invoices", rows.Count)),
                new(UiText.T("Overdue"), UiText.T("Multiple currencies"), overdueCount == 1 ? UiText.T("{0} invoice past due", overdueCount) : UiText.T("{0} invoices past due", overdueCount), overdueCount > 0 ? "danger" : null),
                new(UiText.T("Oldest overdue"), oldest > 0 ? UiText.T("{0} days", oldest) : UiText.T("None"), oldest > 0 ? UiText.T("Past due date") : UiText.T("Nothing past due"), oldest > 0 ? "warn" : null),
            ];
            return;
        }

        var openTotal = rows.Sum(row => row.Open);
        var overdueRows = rows.Where(row => row.DaysOverdue > 0).ToList();
        var overdueAmount = overdueRows.Sum(row => row.Open);
        var maxOverdue = rows.Count == 0 ? 0 : rows.Max(row => row.DaysOverdue);

        _metrics =
        [
            new(UiText.T("Open amount"), FormatMoney(openTotal, currency), rows.Count == 1 ? UiText.T("{0} invoice", rows.Count) : UiText.T("{0} invoices", rows.Count)),
            new(UiText.T("Overdue"), FormatMoney(overdueAmount, currency), overdueRows.Count == 1 ? UiText.T("{0} invoice past due", overdueRows.Count) : UiText.T("{0} invoices past due", overdueRows.Count), overdueRows.Count > 0 ? "danger" : null),
            new(UiText.T("Oldest overdue"), maxOverdue > 0 ? UiText.T("{0} days", maxOverdue) : UiText.T("None"), maxOverdue > 0 ? UiText.T("Past due date") : UiText.T("Nothing past due"), maxOverdue > 0 ? "warn" : null),
        ];

        var top = rows
            .Where(row => row.Open != 0)
            .GroupBy(row => row.CustomerCode)
            .Select(group => new
            {
                Code = group.Key,
                Name = group.First().CustomerName,
                Open = group.Sum(row => row.Open),
            })
            .OrderByDescending(group => group.Open)
            .ToList();

        var shown = top.Take(8).ToList();

        if (shown.Count > 0)
        {
            _rankedItems = shown.Select(group => new RankedBars.Item($"{group.Code} · {group.Name}", group.Open)).ToList();
            _rankedCaption = top.Count > 8
                ? UiText.T("Open amount · top 8 of {0} customers", top.Count)
                : top.Count == 1 ? UiText.T("Open amount · {0} customer", top.Count) : UiText.T("Open amount · {0} customers", top.Count);
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

    private void BuildSalesMarginVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                CustomerCode = TextValue(row, "customerCode"),
                CustomerName = TextValue(row, "customerName"),
                Revenue = TryGet(row, "revenue", out var revenueElement) && TryMoney(revenueElement, out var revenueAmount, out var revenueCurrency)
                    ? (Amount: revenueAmount, Currency: revenueCurrency)
                    : (Amount: 0m, Currency: ""),
                Cost = TryGet(row, "cost", out var costElement) && TryMoney(costElement, out var costAmount, out _) ? costAmount : 0m,
                Margin = TryGet(row, "margin", out var marginElement) && TryMoney(marginElement, out var marginAmount, out _) ? marginAmount : 0m,
            })
            .ToList();
        var currencies = rows
            .Select(row => row.Revenue.Currency)
            .Where(currency => currency.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? _envelope?.Currency : null;

        if (currency is null)
        {
            var deliveries = _rows
                .Select(row => TextValue(row, "deliveryNumber"))
                .Where(number => number.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Count();

            _metrics =
            [
                new(UiText.T("Lines"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Delivered lines")),
                new(UiText.T("Deliveries"), deliveries.ToString(CultureInfo.InvariantCulture), UiText.T("Confirmed deliveries")),
                new(UiText.T("Revenue"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
            ];
            return;
        }

        var revenue = rows.Sum(row => row.Revenue.Amount);
        var cost = rows.Sum(row => row.Cost);
        var margin = revenue - cost;
        var marginPercent = revenue > 0 ? margin / revenue * 100 : (decimal?)null;

        _metrics =
        [
            new(UiText.T("Revenue"), FormatMoney(revenue, currency), rows.Count == 1 ? UiText.T("{0} delivered line", rows.Count) : UiText.T("{0} delivered lines", rows.Count)),
            new(UiText.T("Cost"), FormatMoney(cost, currency), UiText.T("Goods issued at cost")),
            new(UiText.T("Gross margin"), FormatMoney(margin, currency), marginPercent is null ? UiText.T("No revenue") : FormatPercent(marginPercent.Value), margin > 0 ? "success" : margin < 0 ? "danger" : null),
            new(UiText.T("Margin %"), marginPercent is null ? "—" : FormatPercent(marginPercent.Value), UiText.T("Gross margin ÷ revenue")),
        ];

        var ranked = rows
            .Where(row => row.Margin != 0)
            .GroupBy(row => row.CustomerCode)
            .Select(group => new
            {
                Code = group.Key,
                Name = group.First().CustomerName,
                Margin = group.Sum(row => row.Margin),
            })
            .OrderByDescending(item => item.Margin)
            .ToList();

        if (ranked.Count > 0)
        {
            _rankedItems = ranked
                .Take(8)
                .Select(item => new RankedBars.Item(item.Name.Length > 0 ? $"{item.Code} · {item.Name}" : item.Code, item.Margin))
                .ToList();
            _rankedCaption = ranked.Count > 8
                ? UiText.T("Gross margin by customer · top 8 of {0}", ranked.Count)
                : ranked.Count == 1 ? UiText.T("Gross margin by customer · {0} customer", ranked.Count) : UiText.T("Gross margin by customer · {0} customers", ranked.Count);
            _rankedFormat = value => FormatMoney(value, currency);
            _rankedToneBySign = true;
        }
    }

}
