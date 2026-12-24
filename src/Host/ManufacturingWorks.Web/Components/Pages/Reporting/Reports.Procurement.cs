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
    private void BuildProcurementSpendVisuals()
    {
        var rows = _rows
            .Select(row =>
            {
                var code = TextValue(row, "supplierCode");
                var name = TextValue(row, "supplierName");
                var ordered = TryGet(row, "orderedValue", out var orderedElement) && TryMoney(orderedElement, out var orderedAmount, out var orderedCurrency)
                    ? (Amount: orderedAmount, Currency: orderedCurrency)
                    : (Amount: 0m, Currency: TextValue(row, "currency"));
                var received = TryGet(row, "receivedValue", out var receivedElement) && TryMoney(receivedElement, out var receivedAmount, out var receivedCurrency)
                    ? (Amount: receivedAmount, Currency: receivedCurrency)
                    : (Amount: 0m, Currency: TextValue(row, "currency"));
                return new
                {
                    Code = code,
                    Name = name,
                    Ordered = ordered.Amount,
                    Received = received.Amount,
                    Currency = !string.IsNullOrWhiteSpace(ordered.Currency) ? ordered.Currency : received.Currency,
                };
            })
            .Where(row => row.Code.Length > 0 || row.Name.Length > 0)
            .ToList();

        var currencies = rows.Select(row => row.Currency).Where(currency => !string.IsNullOrWhiteSpace(currency)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? _envelope?.Currency : null;

        if (currency is null)
        {
            _metrics =
            [
                new(UiText.T("Suppliers"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Suppliers with spend")),
                new(UiText.T("Ordered"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
                new(UiText.T("Received"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
            ];
            return;
        }

        var orderedTotal = rows.Sum(row => row.Ordered);
        var receivedTotal = rows.Sum(row => row.Received);
        var openCommitment = orderedTotal - receivedTotal;

        _metrics =
        [
            new(UiText.T("Ordered"), FormatMoney(orderedTotal, currency), rows.Count == 1 ? UiText.T("{0} supplier", rows.Count) : UiText.T("{0} suppliers", rows.Count)),
            new(UiText.T("Received"), FormatMoney(receivedTotal, currency), orderedTotal == 0 ? UiText.T("No orders") : UiText.T("{0} of ordered", FormatPercent(receivedTotal / orderedTotal * 100))),
            new(UiText.T("Open commitment"), FormatMoney(openCommitment, currency), openCommitment > 0 ? UiText.T("Ordered minus received") : UiText.T("Fully received")),
        ];

        var top = rows
            .OrderByDescending(row => row.Ordered)
            .ThenByDescending(row => row.Received)
            .Take(8)
            .ToList();

        if (top.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Ordered vs received value"),
                rows.Count > 8 ? UiText.T("Top 8 of {0} suppliers", rows.Count) : rows.Count == 1 ? UiText.T("{0} supplier", rows.Count) : UiText.T("{0} suppliers", rows.Count),
                UiText.T("Ordered"),
                UiText.T("Received"),
                top.Select(row =>
                {
                    var label = row.Name.Length > 0 ? $"{row.Code} · {row.Name}" : row.Code;
                    return new ReportPairedPoint(label, FormatMoney(row.Ordered, currency), row.Ordered, FormatMoney(row.Received, currency), row.Received);
                }).ToList());
        }
    }

    private void BuildSupplierPerformanceVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                Code = TextValue(row, "supplierCode"),
                Name = TextValue(row, "supplierName"),
                Receipts = IntValue(row, "receiptCount"),
                OnTime = IntValue(row, "onTimeCount"),
                OnTimePercentage = TryGet(row, "onTimePercentage", out var percent) && TryNumber(percent, out var percentValue) ? percentValue : (decimal?)null,
                AverageDaysLate = TryGet(row, "averageDaysLate", out var late) && TryNumber(late, out var lateValue) ? lateValue : (decimal?)null,
            })
            .Where(row => row.Code.Length > 0 || row.Name.Length > 0)
            .ToList();

        var receiptTotal = rows.Sum(row => row.Receipts);
        var onTimeTotal = rows.Sum(row => row.OnTime);
        var onTimePercent = receiptTotal > 0 ? 100m * onTimeTotal / receiptTotal : (decimal?)null;
        var lateRows = rows.Where(row => row.AverageDaysLate is not null).ToList();
        var lateWeight = lateRows.Sum(row => row.Receipts);
        var averageLate = lateWeight > 0
            ? lateRows.Sum(row => row.AverageDaysLate!.Value * row.Receipts) / lateWeight
            : (decimal?)null;

        _metrics =
        [
            new(UiText.T("Suppliers"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Suppliers in scope")),
            new(UiText.T("Receipts"), receiptTotal.ToString(CultureInfo.InvariantCulture), UiText.T("Posted goods receipts")),
            new(UiText.T("On-time"), onTimePercent is null ? "—" : FormatPercent(onTimePercent.Value), onTimePercent is null ? UiText.T("No receipts in period") : UiText.T("{0} of {1} receipts", onTimeTotal, receiptTotal)),
            new(UiText.T("Avg days late"), averageLate is null ? "—" : averageLate.Value.ToString("0.#", CultureInfo.InvariantCulture), UiText.T("Weighted by receipts")),
            new(UiText.T("KPI"), _kpi?.Code ?? "—", _kpi is null ? UiText.T("No KPI definition") : UiText.T("v{0} · {1}", _kpi.Version, _kpi.Formula)),
        ];

        var top = rows
            .Where(row => row.Receipts > 0)
            .OrderByDescending(row => row.Receipts)
            .Take(8)
            .ToList();

        if (top.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Receipt timeliness by supplier"),
                top.Count < rows.Count(row => row.Receipts > 0)
                    ? UiText.T("Top 8 of {0} suppliers", rows.Count(row => row.Receipts > 0))
                    : top.Count == 1 ? UiText.T("{0} supplier", top.Count) : UiText.T("{0} suppliers", top.Count),
                UiText.T("On time"),
                UiText.T("Late"),
                top.Select(row =>
                {
                    var label = row.Name.Length > 0 ? $"{row.Code} · {row.Name}" : row.Code;
                    var late = Math.Max(0, row.Receipts - row.OnTime);
                    return new ReportPairedPoint(
                        label,
                        $"{row.OnTime}",
                        row.OnTime,
                        $"{late}",
                        late);
                }).ToList(),
                "success",
                "warn");
        }
    }

    private void BuildOpenPurchaseOrdersVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                SupplierCode = TextValue(row, "supplierCode"),
                SupplierName = TextValue(row, "supplierName"),
                State = TextValue(row, "deliveryState"),
                OpenValue = TryGet(row, "openValue", out var openElement) && TryMoney(openElement, out var openAmount, out var openCurrency)
                    ? (Amount: openAmount, Currency: openCurrency)
                    : (Amount: 0m, Currency: ""),
            })
            .ToList();
        var currencies = rows
            .Select(row => row.OpenValue.Currency)
            .Where(currency => currency.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var currency = currencies.Count == 1 ? currencies[0] : currencies.Count == 0 ? _envelope?.Currency : null;
        var overdue = rows.Where(row => row.State == "overdue").ToList();

        if (currency is null)
        {
            _metrics =
            [
                new(UiText.T("Open lines"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Open purchase order lines")),
                new(UiText.T("Overdue lines"), overdue.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Past promised date"), overdue.Count > 0 ? "danger" : null),
                new(UiText.T("Open value"), UiText.T("Multiple currencies"), UiText.T("Select one legal entity")),
            ];
        }
        else
        {
            _metrics =
            [
                new(UiText.T("Open lines"), rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Open purchase order lines")),
                new(UiText.T("Overdue lines"), overdue.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Past promised date"), overdue.Count > 0 ? "danger" : null),
                new(UiText.T("Open value"), FormatMoney(rows.Sum(row => row.OpenValue.Amount), currency), UiText.T("Remaining ordered value")),
                new(UiText.T("Overdue value"), FormatMoney(overdue.Sum(row => row.OpenValue.Amount), currency), UiText.T("Past promised date"), overdue.Count > 0 ? "warn" : null),
            ];
        }

        var states = rows
            .Where(row => row.State.Length > 0)
            .GroupBy(row => row.State)
            .OrderByDescending(group => group.Count())
            .Select(group => new ReportSegment(
                Display.Label(group.Key),
                group.Count(),
                group.Count() == 1 ? UiText.T("{0} line", group.Count()) : UiText.T("{0} lines", group.Count()),
                group.Key switch
                {
                    "overdue" => "danger",
                    "due_today" => "warn",
                    _ => "accent",
                }))
            .ToList();

        if (states.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Open lines by delivery state"), UiText.T("{0} open lines", rows.Count), states);
        }

        if (currency is null)
        {
            return;
        }

        var suppliers = rows
            .GroupBy(row => row.SupplierCode)
            .Select(group => new
            {
                Code = group.Key,
                Name = group.First().SupplierName,
                Value = group.Sum(row => row.OpenValue.Amount),
            })
            .Where(item => item.Value != 0)
            .OrderByDescending(item => item.Value)
            .ToList();

        if (suppliers.Count > 0)
        {
            _rankedItems = suppliers
                .Take(8)
                .Select(item => new RankedBars.Item(item.Name.Length > 0 ? $"{item.Code} · {item.Name}" : item.Code, item.Value))
                .ToList();
            _rankedCaption = suppliers.Count > 8
                ? UiText.T("Open PO value by supplier · top 8 of {0}", suppliers.Count)
                : suppliers.Count == 1 ? UiText.T("Open PO value by supplier · {0} supplier", suppliers.Count) : UiText.T("Open PO value by supplier · {0} suppliers", suppliers.Count);
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

}
