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

    internal static async Task IgnoreInteropAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception exception) when (exception is JSException or JSDisconnectedException or InvalidOperationException or ObjectDisposedException)
        {
            return;
        }
    }
}
