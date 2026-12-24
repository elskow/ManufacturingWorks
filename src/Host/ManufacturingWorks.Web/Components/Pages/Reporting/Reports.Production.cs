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
    private void BuildProductionOutputVisuals()
    {
        var planned = AggregateQuantity("plannedQuantity");
        var output = AggregateQuantity("actualQuantity");
        var scrap = AggregateQuantity("scrapQuantity");
        var yields = _rows
            .Select(row => TryGet(row, "yieldPercentage", out var yield) && TryNumber(yield, out var yieldValue) ? yieldValue : (decimal?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();
        var averageYield = _yieldPercent ?? (yields.Count > 0 ? yields.Average() : (decimal?)null);

        _metrics =
        [
            new(UiText.T("Orders"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Production orders")),
            new(UiText.T("Open orders"), (_openOrders ?? 0).ToString(CultureInfo.InvariantCulture), UiText.T("Orders with no output in period")),
            new(UiText.T("Planned"), QuantityAggregateText(planned), UiText.T("Planned output")),
            new(UiText.T("Actual output"), QuantityAggregateText(output), UiText.T("Good output reported")),
            new(UiText.T("Scrap"), QuantityAggregateText(scrap), _scrapKpi is null ? UiText.T("Scrapped quantity") : UiText.T("{0} v{1}", _scrapKpi.Code, _scrapKpi.Version), scrap.Value is > 0 ? "warn" : null),
            new(UiText.T("Yield"), averageYield is null ? "—" : FormatPercent(averageYield.Value), _kpi is null ? UiText.T("Actual output ÷ actual input") : UiText.T("{0} v{1}", _kpi.Code, _kpi.Version)),
        ];

        var (rows, uom, mixed) = CommonUnitRows("plannedQuantity", "actualQuantity");
        var top = rows
            .OrderByDescending(row => row.Planned)
            .Take(8)
            .ToList();

        if (top.Count > 0)
        {
            _pairedChart = new ReportPairedChartData(
                UiText.T("Planned vs reported output"),
                (mixed ? UiText.T("{0} orders · ", uom) : "") + (rows.Count > 8 ? UiText.T("top 8 of {0} orders", rows.Count) : rows.Count == 1 ? UiText.T("{0} order", rows.Count) : UiText.T("{0} orders", rows.Count)),
                UiText.T("Planned"),
                UiText.T("Output"),
                top.Select(row => new ReportPairedPoint(
                    $"{row.OrderNumber} · {row.ItemCode}",
                    FormatQuantity(row.Planned, uom),
                    row.Planned,
                    FormatQuantity(row.Output, uom),
                    row.Output)).ToList());
        }
    }

    private void BuildProductionVarianceVisuals()
    {
        var planned = AggregateQuantity("plannedOutputQuantity");
        var reported = AggregateQuantity("reportedOutputQuantity");
        var variance = planned.Value is not null && reported.Value is not null && !planned.Mixed && !reported.Mixed && planned.Uom == reported.Uom
            ? reported.Value.Value - planned.Value.Value
            : (decimal?)null;
        var varianceUom = variance is null ? "" : planned.Uom;
        var ordersWithVariance = _rows.Count(row =>
        {
            var material = TryGet(row, "materialVariance", out var materialElement) && TryQuantity(materialElement, out var materialValue, out _) ? materialValue : 0m;
            var output = TryGet(row, "outputVariance", out var outputElement) && TryQuantity(outputElement, out var outputValue, out _) ? outputValue : 0m;
            return material != 0 || output != 0;
        });
        var wip = SumMoney("wipValue");
        var outputValue = SumMoney("outputValue");
        var varianceValue = SumMoney("varianceValue");
        var hasVarianceValue = _rows.Any(row =>
            TryGet(row, "varianceValue", out var valueElement)
            && valueElement.ValueKind != JsonValueKind.Null
            && TryMoney(valueElement, out _, out _));

        _metrics =
        [
            new(UiText.T("Orders"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Production orders")),
            new(UiText.T("WIP value"), MoneyTotalText(wip), UiText.T("Accumulated actual WIP")),
            new(UiText.T("Output value"), MoneyTotalText(outputValue), UiText.T("Output valued at cost")),
            new(UiText.T("Variance value"), hasVarianceValue ? MoneyTotalText(varianceValue) : "—", hasVarianceValue ? UiText.T("WIP minus output at close") : UiText.T("No closed orders in period"), !hasVarianceValue || varianceValue.Currency is null ? null : varianceValue.Amount > 0 ? "danger" : varianceValue.Amount < 0 ? "success" : null),
            new(UiText.T("Output variance"), variance is null ? UiText.T("Multiple units") : SignedQuantity(variance.Value, varianceUom), UiText.T("Reported minus planned"), variance is null || variance == 0 ? null : variance > 0 ? "success" : "danger"),
            new(UiText.T("Orders with variance"), ordersWithVariance.ToString(CultureInfo.InvariantCulture), UiText.T("Material or output variance")),
        ];

        var (rows, uom, mixed) = CommonUnitRows("plannedOutputQuantity", "reportedOutputQuantity");
        var varying = rows
            .Where(row => row.OutputVariance != 0)
            .OrderByDescending(row => Math.Abs(row.OutputVariance))
            .ToList();
        var points = varying.Take(8).ToList();

        if (points.Count > 0 && uom.Length > 0)
        {
            _rankedItems = points
                .Select(row => new RankedBars.Item(row.OrderNumber, row.OutputVariance))
                .ToList();
            _rankedCaption = UiText.T("Output variance by order · reported minus planned")
                + (mixed ? UiText.T(" · {0} orders", uom) : "")
                + (varying.Count > 8 ? UiText.T(" · top 8 of {0} orders", varying.Count) : varying.Count == 1 ? UiText.T(" · {0} order", varying.Count) : UiText.T(" · {0} orders", varying.Count));
            _rankedFormat = value => SignedQuantity(value, uom);
            _rankedToneBySign = true;
        }
    }

    private void BuildProductionScrapVisuals()
    {
        var records = _rows.Sum(row => IntValue(row, "recordCount"));
        var orders = _rows
            .Select(row => TextValue(row, "orderNumber"))
            .Where(number => number.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var reasons = _rows
            .Select(row => TextValue(row, "reasonCode"))
            .Where(reason => reason.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var quantity = AggregateQuantity("quantity");
        var rates = _rows
            .Select(row => TryGet(row, "ratePercentage", out var rate) && TryNumber(rate, out var rateValue) ? rateValue : (decimal?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToList();
        var averageRate = rates.Count > 0 ? rates.Average() : (decimal?)null;

        _metrics =
        [
            new(UiText.T("Records"), records.ToString(CultureInfo.InvariantCulture), UiText.T("Scrap and loss records")),
            new(UiText.T("Quantity"), QuantityAggregateText(quantity), UiText.T("Total scrapped or lost")),
            new(UiText.T("Orders"), orders.ToString(CultureInfo.InvariantCulture), UiText.T("Production orders affected")),
            new(UiText.T("Reasons"), reasons.ToString(CultureInfo.InvariantCulture), UiText.T("Distinct reason codes")),
            new(UiText.T("Avg rate"), averageRate is null ? "—" : FormatPercent(averageRate.Value), _kpi is null ? UiText.T("Scrap ÷ planned output") : UiText.T("{0} v{1}", _kpi.Code, _kpi.Version)),
        ];

        var kinds = _rows
            .Where(row => TextValue(row, "kind").Length > 0)
            .GroupBy(row => TextValue(row, "kind"))
            .OrderByDescending(group => group.Sum(row => IntValue(row, "recordCount")))
            .Select(group =>
            {
                var count = group.Sum(row => IntValue(row, "recordCount"));
                return new ReportSegment(
                    Display.Label(group.Key),
                    count,
                    count == 1 ? UiText.T("{0} record", count) : UiText.T("{0} records", count),
                    group.Key == "loss" ? "danger" : "warn");
            })
            .ToList();

        if (kinds.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Scrap and loss records by kind"), UiText.T("{0} records", records), kinds);
        }

        var byReasonCount = _rows
            .Where(row => TextValue(row, "reasonCode").Length > 0)
            .GroupBy(row => TextValue(row, "reasonCode"))
            .Select(group => new
            {
                Reason = group.Key,
                Records = group.Sum(row => IntValue(row, "recordCount")),
                Quantity = group
                    .Select(row => TryGet(row, "quantity", out var element) && TryQuantity(element, out var value, out _) ? value : 0m)
                    .Sum(),
            })
            .ToList();

        if (byReasonCount.Count == 0)
        {
            return;
        }

        if (quantity.Value is not null && !quantity.Mixed && quantity.Uom.Length > 0)
        {
            var ranked = byReasonCount
                .OrderByDescending(item => item.Quantity)
                .Take(8)
                .Select(item => new RankedBars.Item(item.Reason, item.Quantity))
                .ToList();
            _rankedItems = ranked;
            _rankedCaption = UiText.T("Quantity by scrap reason · top 8");
            _rankedFormat = value => FormatQuantity(value, quantity.Uom);
        }
        else
        {
            var ranked = byReasonCount
                .OrderByDescending(item => item.Records)
                .Take(8)
                .Select(item => new RankedBars.Item(item.Reason, item.Records))
                .ToList();
            _rankedItems = ranked;
            _rankedCaption = UiText.T("Records by scrap reason · top 8");
            _rankedFormat = value => Display.Number(value);
        }
    }

    private void ToggleVariance(string orderNumber) =>
        _expandedVarianceOrder = _expandedVarianceOrder == orderNumber ? null : orderNumber;

}
