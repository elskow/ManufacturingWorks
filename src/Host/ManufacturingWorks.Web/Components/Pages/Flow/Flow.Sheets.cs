using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ManufacturingWorks.Web.Services;

namespace ManufacturingWorks.Web.Components.Pages.Flow;

public partial class Flow
{
    private async Task CompleteShipAsync(string message)
    {
        _shipOrder = null;
        await LoadBoardAsync();
        ShowToast(message, null);
    }

    private void CloseShipSheet() => _shipOrder = null;

    private async Task CompleteReceiveAsync(string message)
    {
        _receiveOrder = null;
        await LoadBoardAsync();
        ShowToast(message, null);
    }

    private void CloseReceiveSheet() => _receiveOrder = null;

    private async Task CompleteRunAsync(string message)
    {
        _runOrder = null;
        await LoadBoardAsync();
        ShowToast(message, null);
    }

    private void CloseRunSheet() => _runOrder = null;

}
