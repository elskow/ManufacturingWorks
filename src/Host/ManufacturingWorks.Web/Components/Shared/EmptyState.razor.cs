using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class EmptyState
{
    [Parameter] public RenderFragment? Actions { get; set; }
    [Parameter] public SvgIcon Icon { get; set; } = Lucide.Inbox;

    [Parameter, EditorRequired] public string Title { get; set; } = "";

    [Parameter] public string? Description { get; set; }

    [Parameter] public string? Href { get; set; }

    [Parameter] public string? LinkLabel { get; set; }
}
