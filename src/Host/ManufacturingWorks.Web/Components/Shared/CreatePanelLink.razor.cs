using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class CreatePanelLink
{
    [Parameter, EditorRequired] public string PanelId { get; set; } = "";

    [Parameter, EditorRequired] public string Label { get; set; } = UiText.T("New");

    [Parameter] public SvgIcon Icon { get; set; } = Lucide.Plus;
}
