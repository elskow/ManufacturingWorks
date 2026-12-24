using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class LoadingState
{
    [Parameter] public string Label { get; set; } = UiText.T("Loading…");
    [Parameter] public bool Inline { get; set; }
}
