using System.Data;
using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace ManufacturingWorks.SharedKernel;

public static class TenantSnapshotExport
{
    public const string SchemaName = "manufacturingworks.tenant-export.v1";

    public static IReadOnlyList<string> RedactedColumns { get; } =
    [
        "password_hash",
        "totp_secret",
        "token_hash",
        "code_hash",
        "refresh_token_hash",
        "key_hash",
        "secret",
        "credentials_protected",
        "callback_secret_protected",
    ];

    public static async Task WriteTablesAsync(
        DbContext database,
        Guid tenantId,
        string module,
        ITenantJsonExportSink sink,
        IReadOnlySet<string>? excludedTables,
        CancellationToken cancellationToken)
    {
        var tables = TableDefinitions(database)
            .Where(table => string.Equals(table.Schema, module, StringComparison.Ordinal))
            .Where(table => excludedTables is null || !excludedTables.Contains(table.Name))
            .Where(table => table.Columns.Contains("tenant_id"))
            .OrderBy(table => table.Name, StringComparer.Ordinal)
            .ToList();

        if (tables.Count == 0)
        {
            return;
        }

        var connection = database.Database.GetDbConnection();
        await database.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await using var transaction = await database.Database.BeginTransactionAsync(
                IsolationLevel.RepeatableRead,
                cancellationToken);

            foreach (var table in tables)
            {
                var redacted = RedactedColumns.Where(table.Columns.Contains).ToArray();
                var projection = redacted.Length == 0
                    ? "to_jsonb(t)"
                    : $"to_jsonb(t) - ARRAY[{string.Join(", ", redacted.Select(column => $"'{column}'"))}]::text[]";
                var order = table.PrimaryKey.Count == 0
                    ? ""
                    : " ORDER BY " + string.Join(", ", table.PrimaryKey.Select(column => $"t.{Quote(column)}"));
                var sql = $"SELECT ({projection})::text FROM {Quote(table.Schema)}.{Quote(table.Name)} AS t WHERE t.{Quote("tenant_id")} = @tenantId{order}";
                await WriteQueryCoreAsync(
                    connection,
                    transaction.GetDbTransaction(),
                    sql,
                    tenantId,
                    $"{module}/{table.Name}.ndjson",
                    sink,
                    cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
    }

    public static async Task WriteQueryAsync(
        DbContext database,
        Guid tenantId,
        string path,
        string sql,
        ITenantJsonExportSink sink,
        CancellationToken cancellationToken)
    {
        var connection = database.Database.GetDbConnection();
        await database.Database.OpenConnectionAsync(cancellationToken);

        try
        {
            await WriteQueryCoreAsync(connection, null, sql, tenantId, path, sink, cancellationToken);
        }
        finally
        {
            await database.Database.CloseConnectionAsync();
        }
    }

    public static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static async Task WriteQueryCoreAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        Guid tenantId,
        string path,
        ITenantJsonExportSink sink,
        CancellationToken cancellationToken)
    {
        await using var stream = await sink.CreateEntryAsync(path, cancellationToken);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536, leaveOpen: false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;

        if (sql.Contains("@tenantId", StringComparison.Ordinal))
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@tenantId";
            parameter.Value = tenantId;
            command.Parameters.Add(parameter);
        }
        await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            await writer.WriteLineAsync(reader.GetString(0).AsMemory(), cancellationToken);
        }

        await writer.FlushAsync(cancellationToken);
    }

    private static IReadOnlyList<TableDefinition> TableDefinitions(DbContext database)
    {
        var tables = new Dictionary<(string Schema, string Name), (HashSet<string> Columns, List<string> PrimaryKey)>();

        foreach (var entityType in database.Model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();

            if (string.IsNullOrWhiteSpace(tableName))
            {
                continue;
            }

            var schema = entityType.GetSchema()
                ?? database.Model.GetDefaultSchema()
                ?? "public";
            var key = (schema, tableName);

            if (!tables.TryGetValue(key, out var definition))
            {
                definition = (new HashSet<string>(StringComparer.Ordinal), new List<string>());
                tables[key] = definition;
            }

            foreach (var property in entityType.GetProperties())
            {
                definition.Columns.Add(property.GetColumnName());
            }

            foreach (var property in entityType.FindPrimaryKey()?.Properties ?? [])
            {
                var column = property.GetColumnName();

                if (!definition.PrimaryKey.Contains(column, StringComparer.Ordinal))
                {
                    definition.PrimaryKey.Add(column);
                }
            }
        }

        return tables
            .Select(pair => new TableDefinition(pair.Key.Schema, pair.Key.Name, pair.Value.Columns, pair.Value.PrimaryKey))
            .ToList();
    }

    private sealed record TableDefinition(
        string Schema,
        string Name,
        HashSet<string> Columns,
        List<string> PrimaryKey);
}

public interface ITenantJsonExportSink
{
    Task<Stream> CreateEntryAsync(string path, CancellationToken cancellationToken);

    void AddWarning(string message);
}
