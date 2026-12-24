using AntDesign;
using Blazicons;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class DocumentFlow
{
    [Parameter] public IReadOnlyList<Step> Steps { get; set; } = [];
    [Parameter] public int CurrentIndex { get; set; } = -1;
    [Parameter] public string AriaLabel { get; set; } = UiText.T("Document flow");

    private ElementReference _flow;
    private string? _lastScrollKey;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (Steps.Count == 0)
        {
            return;
        }

        var key = string.Join('|', Steps.Select(step => $"{step.Label}:{step.Value}:{step.Current}"));

        if (key == _lastScrollKey)
        {
            return;
        }

        _lastScrollKey = key;
        await JS.InvokeVoidAsync("mwShell.scrollProcessStrip", _flow);
    }

    private int CurrentStepIndex
    {
        get
        {
            for (var index = 0; index < Steps.Count; index++)
            {
                if (Steps[index].Current || index == CurrentIndex)
                {
                    return index;
                }
            }

            return Steps.Count - 1;
        }
    }

    private StepsStatus StepStatus(Step step, int index) =>
        step.Current || index == CurrentIndex ? StepsStatus.Process
        : step.Muted ? StepsStatus.Wait
        : StepsStatus.Finish;

    public sealed record Step(
        string Label,
        string Value,
        SvgIcon Icon,
        string? Status = null,
        string? Href = null,
        bool Current = false,
        bool Muted = false);
}
