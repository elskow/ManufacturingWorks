using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class StatusTrack
{
    [Parameter] public IReadOnlyList<string> Steps { get; set; } = [];
    [Parameter] public int CurrentIndex { get; set; } = -1;
    [Parameter] public string AriaLabel { get; set; } = UiText.T("Document progress");
}
