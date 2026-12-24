using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class CursorPagerBar
{
    [Parameter] public int PageNumber { get; set; } = 1;
    [Parameter] public int PageSize { get; set; } = 50;
    [Parameter] public int RowCount { get; set; }
    [Parameter] public bool HasPrevious { get; set; }
    [Parameter] public bool HasNext { get; set; }
    [Parameter] public EventCallback Previous { get; set; }
    [Parameter] public EventCallback Next { get; set; }
    [Parameter] public EventCallback<int> PageSizeChanged { get; set; }
    [Parameter] public IReadOnlyList<int> PageSizes { get; set; } = [20, 50, 100, 200];

    private Task HandlePageSize(ChangeEventArgs args) =>
        int.TryParse(args.Value?.ToString(), out var size)
            ? PageSizeChanged.InvokeAsync(size)
            : Task.CompletedTask;
}
