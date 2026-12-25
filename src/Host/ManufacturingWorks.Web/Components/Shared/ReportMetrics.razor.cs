using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ReportMetrics
{
    [Parameter] public IReadOnlyList<ReportMetric> Items { get; set; } = [];

    private static string ToneClass(string? tone) => tone switch
    {
        "success" => "text-success",
        "warn" => "text-warn-text",
        "danger" => "text-danger-text",
        "accent" => "text-accent",
        "muted" => "text-muted",
        _ => "text-ink"
    };
}
