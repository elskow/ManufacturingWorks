using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace ManufacturingWorks.SharedKernel;

public static class AdvisoryLocks
{
    public static async Task<bool> TryRunExclusiveAsync(
        DatabaseFacade database,
        string lockKey,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken)
    {
        var connectionString = database.GetConnectionString();

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            await action(cancellationToken);
            return true;
        }

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using (var lockCommand = new NpgsqlCommand(
            "SELECT pg_try_advisory_lock(hashtextextended(@key, 0))",
            connection))
        {
            lockCommand.Parameters.AddWithValue("key", lockKey);
            var acquired = await lockCommand.ExecuteScalarAsync(cancellationToken) is true;

            if (!acquired)
            {
                return false;
            }
        }

        try
        {
            await action(cancellationToken);
            return true;
        }
        finally
        {
            await using var unlockCommand = new NpgsqlCommand(
                "SELECT pg_advisory_unlock(hashtextextended(@key, 0))",
                connection);
            unlockCommand.Parameters.AddWithValue("key", lockKey);
            await unlockCommand.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }
}
