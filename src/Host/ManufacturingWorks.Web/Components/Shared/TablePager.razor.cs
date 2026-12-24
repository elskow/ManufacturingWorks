using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class TablePager
{
    [Parameter] public int Page { get; set; } = 1;
    [Parameter] public int PageSize { get; set; } = 20;
    [Parameter] public int Total { get; set; }
    [Parameter] public EventCallback<int> PageChanged { get; set; }
    [Parameter] public EventCallback<int> PageSizeChanged { get; set; }
    [Parameter] public IReadOnlyList<int> PageSizes { get; set; } = [20, 50, 100];

    private int PageCount => Math.Max(1, (int)Math.Ceiling(Total / (double)Math.Max(1, PageSize)));
    private int Start => Total == 0 ? 0 : Math.Min((Page - 1) * PageSize + 1, Total);
    private int End => Math.Min(Page * PageSize, Total);

    private Task HandlePageSize(ChangeEventArgs args) =>
        int.TryParse(args.Value?.ToString(), out var size)
            ? PageSizeChanged.InvokeAsync(size)
            : Task.CompletedTask;
}
