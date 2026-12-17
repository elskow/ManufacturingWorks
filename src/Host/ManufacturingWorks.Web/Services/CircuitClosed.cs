using Microsoft.JSInterop;

namespace ManufacturingWorks.Web;

internal static class CircuitClosed
{
    internal static async Task IgnoreAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is ObjectDisposedException or JSDisconnectedException)
        {
            return;
        }
    }
}
