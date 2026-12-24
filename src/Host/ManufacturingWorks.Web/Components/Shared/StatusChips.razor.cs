using Microsoft.AspNetCore.Components;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class StatusChips
{
    [Parameter] public IReadOnlyList<(string Status, int Count)> Groups { get; set; } = [];
    [Parameter] public int Total { get; set; }
    [Parameter] public string? Value { get; set; }
    [Parameter] public EventCallback<string?> ValueChanged { get; set; }
    [Parameter] public string AriaLabel { get; set; } = UiText.T("Filter by status");
}
