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
    private void BuildQualityMetricsVisuals()
    {
        var rows = _rows
            .Select(row => new
            {
                Code = TextValue(row, "itemCode"),
                Name = TextValue(row, "itemName"),
                Inspections = IntValue(row, "inspectionCount"),
                Passed = IntValue(row, "passedInspectionCount"),
                Failed = IntValue(row, "failedInspectionCount"),
                OpenInspections = IntValue(row, "openInspectionCount"),
                OpenNcrs = IntValue(row, "openNonconformanceCount"),
                OverdueCapas = IntValue(row, "overdueCorrectiveActionCount"),
            })
            .ToList();
        var passed = rows.Sum(row => row.Passed);
        var failed = rows.Sum(row => row.Failed);
        var openInspections = rows.Sum(row => row.OpenInspections);
        var totalInspections = rows.Sum(row => row.Inspections);
        var completed = passed + failed;
        var passRate = completed > 0 ? 100m * passed / completed : (decimal?)null;
        var openNcrs = rows.Sum(row => row.OpenNcrs);
        var overdueCapas = rows.Sum(row => row.OverdueCapas);

        _metrics =
        [
            new(UiText.T("Inspections"), totalInspections.ToString(CultureInfo.InvariantCulture), rows.Count == 1 ? UiText.T("{0} item", rows.Count) : UiText.T("{0} items", rows.Count)),
            new(UiText.T("Pass rate"), passRate is null ? "—" : FormatPercent(passRate.Value), passRate is null ? UiText.T("No completed inspections") : UiText.T("{0} passed · {1} failed", passed, failed), passRate is null ? null : passRate >= 95m ? "success" : "warn"),
            new(UiText.T("Open inspections"), openInspections.ToString(CultureInfo.InvariantCulture), UiText.T("Pending or in progress")),
            new(UiText.T("Open NCRs"), openNcrs.ToString(CultureInfo.InvariantCulture), UiText.T("Nonconformances awaiting disposition"), openNcrs > 0 ? "warn" : null),
            new(UiText.T("Overdue CAPAs"), overdueCapas.ToString(CultureInfo.InvariantCulture), UiText.T("Open corrective actions past due"), overdueCapas > 0 ? "danger" : null),
        ];

        var segments = new List<ReportSegment>();
        if (passed > 0)
        {
            segments.Add(new ReportSegment(UiText.T("Passed"), passed, passed == 1 ? UiText.T("{0} inspection", passed) : UiText.T("{0} inspections", passed), "success"));
        }

        if (failed > 0)
        {
            segments.Add(new ReportSegment(UiText.T("Failed"), failed, failed == 1 ? UiText.T("{0} inspection", failed) : UiText.T("{0} inspections", failed), "danger"));
        }

        if (openInspections > 0)
        {
            segments.Add(new ReportSegment(UiText.T("Status.Open"), openInspections, openInspections == 1 ? UiText.T("{0} inspection", openInspections) : UiText.T("{0} inspections", openInspections), "warn"));
        }

        if (segments.Count > 0)
        {
            _segmentChart = new ReportSegmentChartData(UiText.T("Inspections by outcome"), UiText.T("{0} inspections", totalInspections), segments);
        }

        var openNcrItems = rows
            .Where(row => row.OpenNcrs > 0)
            .OrderByDescending(row => row.OpenNcrs)
            .ThenBy(row => row.Code, StringComparer.Ordinal)
            .ToList();

        if (openNcrItems.Count > 0)
        {
            _rankedItems = openNcrItems
                .Take(8)
                .Select(item => new RankedBars.Item(item.Name.Length > 0 ? $"{item.Code} · {item.Name}" : item.Code, item.OpenNcrs))
                .ToList();
            _rankedCaption = openNcrItems.Count > 8
                ? UiText.T("Open NCRs by item · top 8 of {0}", openNcrItems.Count)
                : openNcrItems.Count == 1 ? UiText.T("Open NCRs by item · {0} item", openNcrItems.Count) : UiText.T("Open NCRs by item · {0} items", openNcrItems.Count);
            _rankedFormat = value => value.ToString("0", CultureInfo.InvariantCulture);
        }
    }

}
