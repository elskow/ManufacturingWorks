using System.Globalization;
using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ReportPairedBars
{
    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public string? Caption { get; set; }

    [Parameter, EditorRequired] public string FirstLabel { get; set; } = "";

    [Parameter, EditorRequired] public string SecondLabel { get; set; } = "";

    [Parameter] public IReadOnlyList<ReportPairedPoint> Points { get; set; } = [];

    [Parameter] public string FirstTone { get; set; } = "accent";

    [Parameter] public string SecondTone { get; set; } = "success";

    private decimal Max => Points.Count == 0 ? 0 : Points.Max(point => Math.Max(Math.Abs(point.First), Math.Abs(point.Second)));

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
