using Blazicons;
using static Blazicons.Lucide;
using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ConfirmAction
{
    private bool _confirming;
    private bool _busy;
    private readonly string _promptId = $"confirm-{Guid.NewGuid():N}";
    private ElementReference _cancelButton;

    [Parameter] public string Label { get; set; } = UiText.T("Deactivate");

    [Parameter] public string Variant { get; set; } = "danger";

    [Parameter] public SvgIcon? Icon { get; set; }

    [Parameter] public string Prompt { get; set; } = UiText.T("Deactivate this record?");

    [Parameter] public string ConfirmLabel { get; set; } = UiText.T("Confirm");

    [Parameter] public bool Disabled { get; set; }

    [Parameter] public EventCallback OnConfirm { get; set; }

    private string ButtonClass => Variant switch
    {
        "primary" => "inline-flex items-center justify-center gap-1.5 min-h-control rounded-control border px-4 text-sm font-semibold leading-[1.2] no-underline transition-colors cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed pointer-coarse:min-h-11 border-transparent bg-accent text-accent-ink hover:bg-accent-hover active:bg-accent-active min-h-7 max-sm:min-h-11 px-2.5 text-xs",
        "secondary" => "inline-flex items-center justify-center gap-1.5 min-h-control rounded-control border px-4 text-sm font-semibold leading-[1.2] no-underline transition-colors cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed pointer-coarse:min-h-11 bg-surface border-line-strong text-accent-hover hover:bg-surface-2 min-h-7 max-sm:min-h-11 px-2.5 text-xs",
        _ => "inline-flex items-center justify-center gap-1.5 min-h-control rounded-control border px-4 text-sm font-semibold leading-[1.2] no-underline transition-colors cursor-pointer disabled:opacity-50 disabled:cursor-not-allowed pointer-coarse:min-h-11 bg-surface border-danger-line text-danger-text hover:bg-danger-bg min-h-7 max-sm:min-h-11 px-2.5 text-xs",
    };

    private SvgIcon ActionIcon => Icon ?? Variant switch
    {
        "primary" => Lucide.CircleCheck,
        "secondary" => Lucide.RefreshCw,
        _ => Lucide.X
    };

    private void Start()
    {
        _confirming = true;
    }

    private void Cancel()
    {
        if (_busy)
        {
            return;
        }

        _confirming = false;
    }

    private void OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            Cancel();
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_confirming || _busy)
        {
            return;
        }

        try
        {
            await _cancelButton.FocusAsync();
        }
        catch (InvalidOperationException)
        {
            return;
        }
    }

    private async Task ConfirmAsync()
    {
        _busy = true;
        await OnConfirm.InvokeAsync();
        _busy = false;
        _confirming = false;
    }
}
