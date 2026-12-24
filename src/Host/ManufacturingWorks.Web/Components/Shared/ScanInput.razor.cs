using ManufacturingWorks.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace ManufacturingWorks.Web.Components.Shared;

public partial class ScanInput
{
    private readonly string _inputId = $"scan-{Guid.NewGuid():N}";
    private string _code = "";
    private bool _busy;
    private string? _problem;

    [Inject] private ApiClient Api { get; set; } = default!;

    [Parameter] public string Label { get; set; } = UiText.T("Scan barcode");

    [Parameter] public string Placeholder { get; set; } = UiText.T("Scan or type item barcode / code");

    [Parameter] public string ScanLabel { get; set; } = UiText.T("Find");

    [Parameter] public string? Class { get; set; }

    [Parameter] public bool Disabled { get; set; }

    [Parameter] public EventCallback<ItemScanMatch> OnResolved { get; set; }

    private async Task OnKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Enter")
        {
            await ResolveAsync();
        }
    }

    private async Task ResolveAsync()
    {
        var code = _code.Trim();

        if (code.Length == 0 || _busy || Disabled)
        {
            return;
        }

        _busy = true;
        _problem = null;

        var result = await Api.GetAsync<ItemScanMatch>($"item-scan?code={Uri.EscapeDataString(code)}");

        _busy = false;

        if (!result.Ok || result.Value is null)
        {
            _problem = result.Problem?.Detail ?? UiText.T("No active item matches that barcode or code.");
            return;
        }

        _code = "";
        await OnResolved.InvokeAsync(result.Value);
    }

    public void ClearProblem() => _problem = null;
}
