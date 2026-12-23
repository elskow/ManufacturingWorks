using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ManufacturingWorks.Reporting;

internal readonly record struct ReportParameter(string Name, object? Value);

internal static class ReportingQuery
{
    internal static async Task<List<T>> ReadAsync<T>(
        ReportingDbContext database,
        string sql,
        IReadOnlyCollection<ReportParameter> parameters,
        Func<NpgsqlDataReader, T> map,
        CancellationToken cancellationToken)
    {
        var connection = database.Database.GetDbConnection();
        var close = connection.State != ConnectionState.Open;

        if (close)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;

            foreach (var parameter in parameters)
            {
                command.Parameters.Add(new NpgsqlParameter(parameter.Name.TrimStart('@', ':'), parameter.Value ?? DBNull.Value));
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var rows = new List<T>();

            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(map((NpgsqlDataReader)reader));
            }

            return rows;
        }
        finally
        {
            if (close)
            {
                await connection.CloseAsync();
            }
        }
    }

    internal static async Task<decimal> ScalarAsync(
        ReportingDbContext database,
        string sql,
        IReadOnlyCollection<ReportParameter> parameters,
        CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            database,
            sql,
            parameters,
            reader => reader.GetDecimal(0),
            cancellationToken);

        return rows.Count == 0 ? 0m : rows[0];
    }

    internal static async Task<bool> ExistsAsync(
        ReportingDbContext database,
        string sql,
        IReadOnlyCollection<ReportParameter> parameters,
        CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(
            database,
            sql,
            parameters,
            reader => reader.GetBoolean(0),
            cancellationToken);

        return rows.Count != 0 && rows[0];
    }
}

internal static class ReportReader
{
    internal static Guid Identifier(this NpgsqlDataReader reader, int ordinal) =>
        reader.GetGuid(ordinal);

    internal static Guid? OptionalIdentifier(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);

    internal static string Text(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal);

    internal static string? OptionalText(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    internal static decimal Number(this NpgsqlDataReader reader, int ordinal) =>
        reader.GetDecimal(ordinal);

    internal static decimal? OptionalNumber(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetDecimal(ordinal);

    internal static int Integer(this NpgsqlDataReader reader, int ordinal) =>
        reader.GetInt32(ordinal);

    internal static int? OptionalInteger(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetInt32(ordinal);

    internal static DateOnly Date(this NpgsqlDataReader reader, int ordinal) =>
        reader.GetFieldValue<DateOnly>(ordinal);

    internal static DateTimeOffset Timestamp(this NpgsqlDataReader reader, int ordinal) =>
        reader.GetFieldValue<DateTimeOffset>(ordinal);

    internal static DateTimeOffset? OptionalTimestamp(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);
}
