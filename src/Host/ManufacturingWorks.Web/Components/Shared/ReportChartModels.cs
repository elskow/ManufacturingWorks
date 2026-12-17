namespace ManufacturingWorks.Web.Components.Shared;

public sealed record ReportMetric(string Label, string Value, string? Detail = null, string? Tone = null);

public sealed record ReportColumnPoint(string Label, decimal Value, string ValueText);

public sealed record ReportColumnChartData(string Title, string? Caption, IReadOnlyList<ReportColumnPoint> Points);

public sealed record ReportPairedPoint(string Label, string FirstText, decimal First, string SecondText, decimal Second);

public sealed record ReportPairedChartData(
    string Title,
    string? Caption,
    string FirstLabel,
    string SecondLabel,
    IReadOnlyList<ReportPairedPoint> Points,
    string FirstTone = "accent",
    string SecondTone = "success");

public sealed record ReportSegment(string Label, decimal Value, string ValueText, string Tone = "accent");

public sealed record ReportSegmentChartData(string Title, string? Caption, IReadOnlyList<ReportSegment> Segments);
