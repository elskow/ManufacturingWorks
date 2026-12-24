using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ReportColumnChart
{
    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public string? Caption { get; set; }

    [Parameter] public IReadOnlyList<ReportColumnPoint> Points { get; set; } = [];

    private decimal Max => Points.Count == 0 ? 0 : Points.Max(point => Math.Max(0, point.Value));

    private string MaxLabel => Display.Number(Max);

    private string MidLabel => Display.Number(Max / 2);

    private int LabelEvery => Points.Count > 10 ? (int)Math.Ceiling(Points.Count / 6.0) : 1;

    private string AriaLabel =>
        $"{Title}: {string.Join(", ", Points.Select(point => $"{point.Label} {point.ValueText}"))}";
}
