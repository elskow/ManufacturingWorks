namespace ManufacturingWorks.Reporting;

internal sealed record AccountingRead<T>(bool Available, T? Value) where T : class;

internal static class AccountingSource
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal static async Task<AccountingRead<T>> ReadAsync<T>(
        Func<CancellationToken, Task<T>> read,
        CancellationToken cancellationToken) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

        try
        {
            var value = await read(timeout.Token).WaitAsync(timeout.Token);
            return new AccountingRead<T>(true, value);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AccountingRead<T>(false, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new AccountingRead<T>(false, null);
        }
    }
}
