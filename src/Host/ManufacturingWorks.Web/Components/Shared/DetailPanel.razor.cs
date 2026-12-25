using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class DetailPanel
{
    [Parameter, EditorRequired] public string Eyebrow { get; set; } = "";
    [Parameter, EditorRequired] public string Title { get; set; } = "";
    [Parameter] public string? Status { get; set; }
    [Parameter] public ApiProblem? Problem { get; set; }
    [Parameter] public string? Notice { get; set; }
    [Parameter] public RenderFragment? Actions { get; set; }
    [Parameter] public RenderFragment? Facts { get; set; }
    [Parameter] public RenderFragment? ChildContent { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public EventCallback OnPrevious { get; set; }
    [Parameter] public EventCallback OnNext { get; set; }
    [Parameter] public bool HasPrevious { get; set; }
    [Parameter] public bool HasNext { get; set; }
    [Parameter] public string? Position { get; set; }

    private readonly string _titleId = $"detail-title-{Guid.NewGuid():N}";
    private bool _copied;

    private async Task CopyTitleAsync()
    {
        if (string.IsNullOrWhiteSpace(Title))
        {
            return;
        }

        _copied = await Js.InvokeAsync<bool>("mwShell.copyText", Title);

        if (!_copied)
        {
            return;
        }

        StateHasChanged();
        await Task.Delay(1600);
        _copied = false;
        StateHasChanged();
    }

    private Task CloseAsync() => OnClose.InvokeAsync();
}
