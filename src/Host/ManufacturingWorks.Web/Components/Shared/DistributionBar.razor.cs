using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class DistributionBar
{
    [Parameter] public IReadOnlyList<Segment> Segments { get; set; } = [];

    [Parameter] public bool ShowLegend { get; set; } = true;

    [Parameter] public string AriaLabel { get; set; } = "";

    [Parameter] public Func<decimal, string>? ValueFormat { get; set; }

    private IReadOnlyList<Segment> Visible => Segments.Where(segment => segment.Count > 0).ToArray();

    private decimal Total => Segments.Sum(segment => segment.Count);

    private string Format(decimal value) =>
        ValueFormat is not null ? ValueFormat(value) : value.ToString("0.##", CultureInfo.InvariantCulture);

    public static string DotClass(string tone) => tone switch
    {
        "ok" => "bg-success",
        "accent" => "bg-accent",
        "warn" => "bg-warn",
        "danger" => "bg-danger",
        "muted" => "bg-line-strong",
        _ => ""
    };

    private static string SegmentClass(string tone) => tone switch
    {
        "ok" => "fill-success",
        "accent" => "fill-accent",
        "warn" => "fill-warn",
        "danger" => "fill-danger",
        "muted" => "fill-line-strong",
        _ => ""
    };

    public sealed record Segment(string Label, decimal Count, string Tone);
}
