using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ReportSegmentBar
{
    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public string? Caption { get; set; }

    [Parameter] public IReadOnlyList<ReportSegment> Segments { get; set; } = [];

    private decimal Total => Segments.Sum(segment => Math.Abs(segment.Value));

    private string AriaLabel =>
        $"{Title}: {string.Join(", ", Segments.Select(segment => $"{segment.Label} {segment.ValueText}"))}";

    private static string ToneClass(string tone) => tone switch
    {
        "success" => "bg-success",
        "warn" => "bg-warn",
        "danger" => "bg-danger",
        "muted" => "bg-muted",
        "ink" => "bg-ink",
        _ => "bg-accent",
    };
}
