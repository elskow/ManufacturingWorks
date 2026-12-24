using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class MessagePage
{
    [Parameter] public SvgIcon Icon { get; set; } = Lucide.TriangleExclamationPoint;

    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public string? Text { get; set; }

    [Parameter] public string Tone { get; set; } = "error";

    [Parameter] public RenderFragment? Actions { get; set; }

    private string ToneClass => Tone switch
    {
        "error" => "bg-danger-bg text-danger",
        "warning" => "bg-warn-bg text-warn",
        "info" => "bg-accent-soft text-accent",
        _ => "bg-surface-2 text-muted"
    };
}
