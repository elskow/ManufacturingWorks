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
    private void BuildInventoryBalancesVisuals()
    {
        var totalCurrency = _envelope?.Currency;
        var totalValue = 0m;

        if (_totalValue is { } element && TryMoney(element, out var totalAmount, out var totalMoneyCurrency))
        {
            totalValue = totalAmount;
            if (!string.IsNullOrWhiteSpace(totalMoneyCurrency))
            {
                totalCurrency = totalMoneyCurrency;
            }
        }
        else
        {
            totalValue = _rows.Sum(row => TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m);
        }

        var statusGroups = ArrayOf(_totalsByStatus)
            .Select(status =>
            {
                var name = TextValue(status, "status");
                var count = TryGet(status, "rowCount", out var countElement) && TryNumber(countElement, out var countValue) ? (int)countValue : 0;
                var value = TryGet(status, "value", out var valueElement) && TryMoney(valueElement, out var amount, out _) ? amount : 0m;
                return (Name: name, Count: count, Value: value);
            })
            .ToList();

        if (statusGroups.Count == 0)
        {
            statusGroups = _rows
                .Select(row => new
                {
                    Name = TextValue(row, "stockStatus"),
                    Value = TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
                })
                .GroupBy(row => row.Name)
                .Select(group => (Name: group.Key, Count: group.Count(), Value: group.Sum(row => row.Value)))
                .ToList();
        }

        var available = statusGroups.FirstOrDefault(group => group.Name == "available");
        var nonAvailable = statusGroups.Where(group => group.Name != "available").ToList();
        var nonAvailableValue = nonAvailable.Sum(group => group.Value);
        var nonAvailableNames = string.Join(", ", nonAvailable.Select(group => Display.Label(group.Name)));
        var itemCount = _rows.Select(row => TextValue(row, "itemCode")).Where(code => code.Length > 0).Distinct().Count();
        var reconciled = false;
        var difference = 0m;
        var hasReconciliation = false;

        if (_reconciliation is { } reconciliationElement)
        {
            hasReconciliation = true;
            reconciled = TryGet(reconciliationElement, "reconciled", out var reconciledValue)
                && reconciledValue.ValueKind == JsonValueKind.True;

            if (TryGet(reconciliationElement, "difference", out var differenceElement)
                && TryMoney(differenceElement, out var differenceAmount, out _))
            {
                difference = differenceAmount;
            }
        }

        _metrics =
        [
            new(UiText.T("Inventory value"), FormatMoney(totalValue, totalCurrency), UiText.T("{0} stock keys", _rows.Count)),
            new(UiText.T("Available"), FormatMoney(available.Value, totalCurrency), UiText.T("{0} rows", available.Count)),
            new(UiText.T("Non-available"), FormatMoney(nonAvailableValue, totalCurrency), nonAvailableNames.Length > 0 ? nonAvailableNames : UiText.T("None"), nonAvailableValue > 0 ? "warn" : null),
            new(UiText.T("Tracked items"), itemCount.ToString(CultureInfo.InvariantCulture), UiText.T("Items with balance")),
            new(UiText.T("Reconciliation"), !hasReconciliation ? "—" : reconciled ? UiText.T("Reconciled") : FormatMoney(difference, totalCurrency), !hasReconciliation ? UiText.T("No control balance") : reconciled ? UiText.T("Matches Accounting control") : UiText.T("Differs from Accounting control"), !hasReconciliation ? null : reconciled ? "success" : "danger"),
        ];

        var availableRows = _rows
            .Where(row => TextValue(row, "stockStatus") == "available")
            .Select(row => new
            {
                Code = TextValue(row, "itemCode"),
                Name = TextValue(row, "itemName"),
                Value = TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
            })
            .Where(row => row.Code.Length > 0)
            .GroupBy(row => row.Code)
            .Select(group => new
            {
                group.First().Code,
                Name = group.First().Name,
                Value = group.Sum(row => row.Value),
            })
            .Where(group => group.Value != 0)
            .OrderByDescending(group => group.Value)
            .ToList();

        var top = availableRows.Take(8).ToList();

        if (top.Count > 0)
        {
            _rankedItems = top.Select(group => new RankedBars.Item($"{group.Code} · {group.Name}", group.Value)).ToList();
            _rankedCaption = availableRows.Count > 8
                ? UiText.T("Available stock value · top 8 of {0} items", availableRows.Count)
                : availableRows.Count == 1
                    ? UiText.T("Available stock value · {0} item", availableRows.Count)
                    : UiText.T("Available stock value · {0} items", availableRows.Count);
            _rankedFormat = value => FormatMoney(value, totalCurrency);
        }
    }

    private void BuildInventoryMovementsVisuals()
    {
        var valueTotal = _rows.Sum(row => TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? Math.Abs(amount) : 0m);
        var documents = _rows.Select(row => TextValue(row, "documentNumber")).Where(number => number.Length > 0).Distinct().Count();
        var items = _rows.Select(row => TextValue(row, "itemCode")).Where(code => code.Length > 0).Distinct().Count();

        _metrics =
        [
            new(UiText.T("Movements"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Posted stock movements")),
            new(UiText.T("Value moved"), FormatMoney(valueTotal, _envelope?.Currency), UiText.T("Absolute posting value")),
            new(UiText.T("Documents"), documents.ToString(CultureInfo.InvariantCulture), UiText.T("Source documents")),
            new(UiText.T("Items"), items.ToString(CultureInfo.InvariantCulture), UiText.T("Items moved")),
        ];

        var zone = ResolveZone(CurrentTimezone);
        var dates = new List<DateTime>();
        foreach (var row in _rows)
        {
            if ((TryGet(row, "occurredAt", out var occurred) || TryGet(row, "postedAt", out occurred))
                && occurred.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(occurred.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
            {
                dates.Add(TimeZoneInfo.ConvertTime(timestamp, zone).DateTime);
            }
        }

        if (dates.Count == 0)
        {
            return;
        }

        var first = DateOnly.FromDateTime(dates.Min());
        var last = DateOnly.FromDateTime(dates.Max());
        var span = last.DayNumber - first.DayNumber;

        List<ReportColumnPoint> points;
        string bucketLabel;

        if (span <= 31)
        {
            bucketLabel = UiText.T("day");
            points = dates
                .GroupBy(date => DateOnly.FromDateTime(date))
                .OrderBy(group => group.Key)
                .Select(group => new ReportColumnPoint(
                    group.Key.ToString("MM-dd", CultureInfo.InvariantCulture),
                    group.Count(),
                    group.Count().ToString(CultureInfo.InvariantCulture)))
                .ToList();
        }
        else if (span <= 180)
        {
            bucketLabel = UiText.T("week");
            points = dates
                .GroupBy(date =>
                {
                    var day = DateOnly.FromDateTime(date);
                    var offset = ((int)day.DayOfWeek + 6) % 7;
                    return day.AddDays(-offset);
                })
                .OrderBy(group => group.Key)
                .Select(group => new ReportColumnPoint(
                    group.Key.ToString("MM-dd", CultureInfo.InvariantCulture),
                    group.Count(),
                    group.Count().ToString(CultureInfo.InvariantCulture)))
                .ToList();
        }
        else
        {
            bucketLabel = UiText.T("month");
            points = dates
                .GroupBy(date => new DateOnly(date.Year, date.Month, 1))
                .OrderBy(group => group.Key)
                .Select(group => new ReportColumnPoint(
                    group.Key.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                    group.Count(),
                    group.Count().ToString(CultureInfo.InvariantCulture)))
                .ToList();
        }

        _columnChart = new ReportColumnChartData(
            UiText.T("Movements over time"),
            UiText.T("Posted movements by {0} · {1} total", bucketLabel, _rows.Count),
            points);
    }

    private void BuildStockAgingVisuals()
    {
        var currency = _envelope?.Currency;
        var valuation = 0m;
        var control = 0m;
        var difference = 0m;
        var reconciled = false;
        var hasReconciliation = false;
        string? reconciliationDetail = null;

        if (_reconciliation is { } reconciliationElement && reconciliationElement.ValueKind == JsonValueKind.Object)
        {
            hasReconciliation = true;
            if (TryGet(reconciliationElement, "valuationTotal", out var valuationElement) && TryMoney(valuationElement, out var valuationAmount, out var valuationCurrency))
            {
                valuation = valuationAmount;
                currency = string.IsNullOrWhiteSpace(valuationCurrency) ? currency : valuationCurrency;
            }

            if (TryGet(reconciliationElement, "controlBalance", out var controlElement) && TryMoney(controlElement, out var controlAmount, out _))
            {
                control = controlAmount;
            }

            if (TryGet(reconciliationElement, "difference", out var differenceElement) && TryMoney(differenceElement, out var differenceAmount, out _))
            {
                difference = differenceAmount;
            }

            reconciled = TryGet(reconciliationElement, "reconciled", out var reconciledElement)
                && reconciledElement.ValueKind == JsonValueKind.True;
            reconciliationDetail = reconciled ? UiText.T("Valuation matches control") : UiText.T("Valuation does not match control");
        }

        var buckets = ArrayOf(_buckets)
            .Select(bucket => new
            {
                Key = TextValue(bucket, "bucket"),
                Value = TryGet(bucket, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
                Keys = TryGet(bucket, "stockKeyCount", out var keyCount) && TryNumber(keyCount, out var keyValue) ? (int)keyValue : 0,
            })
            .ToList();

        if (buckets.Count == 0)
        {
            buckets = _rows
                .Select(row => new
                {
                    Key = TextValue(row, "bucket"),
                    Value = TryGet(row, "value", out var value) && TryMoney(value, out var amount, out _) ? amount : 0m,
                    Keys = 1,
                })
                .GroupBy(row => row.Key)
                .Select(group => new { Key = group.Key, Value = group.Sum(row => row.Value), Keys = group.Sum(row => row.Keys) })
                .ToList();
        }

        if (hasReconciliation)
        {
            _metrics =
            [
                new(UiText.T("Valuation total"), FormatMoney(valuation, currency), UiText.T("Stock ledger valuation")),
                new(UiText.T("Control balance"), FormatMoney(control, currency), UiText.T("Accounting control account")),
                new(UiText.T("Difference"), reconciled ? UiText.T("Reconciled") : FormatMoney(difference, currency), reconciliationDetail ?? (reconciled ? UiText.T("Valuation matches control") : UiText.T("Valuation does not match control")), reconciled ? "success" : "danger"),
                new(UiText.T("Stock keys"), buckets.Sum(bucket => bucket.Keys).ToString(CultureInfo.InvariantCulture), UiText.T("Across aging buckets")),
            ];
        }
        else
        {
            _metrics =
            [
                new(UiText.T("Stock keys"), _rows.Count.ToString(CultureInfo.InvariantCulture), UiText.T("Aged stock keys")),
                new(UiText.T("Valuation total"), FormatMoney(buckets.Sum(bucket => bucket.Value), currency), UiText.T("Across aging buckets")),
            ];
        }

        if (buckets.Count > 0)
        {
            _rankedItems = buckets
                .Select(bucket => new RankedBars.Item(BucketLabel(bucket.Key), bucket.Value))
                .ToList();
            _rankedCaption = UiText.T("Value by aging bucket · {0} buckets", buckets.Count);
            _rankedFormat = value => FormatMoney(value, currency);
        }
    }

}
