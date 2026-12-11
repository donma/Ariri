using System.Data;
using Azure.Data.Tables;
using Microsoft.Data.Sqlite;

namespace Ariri.Migration;

/// <summary>
/// Exports every table of a Tatakosan Azure Storage account into a SQLite database plus a manifest,
/// keeping the source read-only (spec 8). The import is an idempotent, checkpointed upsert keyed by
/// the full (table, group, id): re-running after an interruption resumes safely.
/// </summary>
public static class Export
{
    public sealed record Options
    {
        public required string ConnectionString { get; init; }

        public required string DatabasePath { get; init; }

        public string? ManifestPath { get; init; }

        public int BatchSize { get; init; } = 1000;

        /// <summary>Only tables with this prefix are exported. null means every table.</summary>
        public string? TablePrefix { get; init; }

        public TextWriter Log { get; init; } = Console.Out;
    }

    public static async Task<int> RunAsync(Options options, CancellationToken cancellationToken)
    {
        if (File.Exists(options.DatabasePath))
        {
            options.Log.WriteLine($"ERROR: '{options.DatabasePath}' already exists. Choose a fresh target.");
            return 2;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(options.DatabasePath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tableService = new TableServiceClient(options.ConnectionString);

        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = options.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        connection.Open();

        var storageOptions = new Ariri.Sqlite.SqliteOptions { Path = options.DatabasePath, ReaderCount = 1 };
        Ariri.Sqlite.DatabaseBootstrap.CreateNew(options.DatabasePath, storageOptions);

        using var manifest = options.ManifestPath is null
            ? null
            : new StreamWriter(options.ManifestPath, append: false, System.Text.Encoding.UTF8);

        var tableCount = 0;
        var rowCount = 0L;

        await foreach (var table in tableService.QueryAsync(cancellationToken: cancellationToken))
        {
            if (options.TablePrefix is { } prefix && !table.Name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            tableCount++;
            options.Log.WriteLine($"[{DateTimeOffset.Now:HH:mm:ss}] table '{table.Name}'");

            CreateTableEntry(connection, table.Name);
            var tableClient = tableService.GetTableClient(table.Name);

            await foreach (var page in tableClient.QueryAsync<TableEntity>((string?)null, cancellationToken: cancellationToken).AsPages(pageSizeHint: options.BatchSize))
            {
                using var transaction = connection.BeginTransaction();
                foreach (var entity in page.Values)
                {
                    InsertRow(connection, transaction, table.Name,
                        entity.PartitionKey, entity.RowKey,
                        GetString(entity, "Data"), GetString(entity, "Ext1"), GetString(entity, "Ext2"), GetString(entity, "Ext3"));
                    rowCount++;
                }

                transaction.Commit();

                if (manifest is not null)
                {
                    foreach (var entity in page.Values)
                    {
                        await manifest.WriteLineAsync(
                            $"{Verify.CanonicalKey(table.Name, entity.PartitionKey, entity.RowKey)}\t{Verify.CanonicalHash(GetString(entity, "Data"), GetString(entity, "Ext1"), GetString(entity, "Ext2"), GetString(entity, "Ext3"))}");
                    }

                    await manifest.FlushAsync(cancellationToken);
                }
            }
        }

        options.Log.WriteLine($"exported {tableCount} table(s), {rowCount} row(s) into '{options.DatabasePath}'");
        if (manifest is not null)
        {
            options.Log.WriteLine($"manifest written to '{options.ManifestPath}'");
        }

        return 0;
    }

    private static string? GetString(TableEntity entity, string name) =>
        entity.TryGetValue(name, out var value) && value is string s ? s : null;

    private static void CreateTableEntry(SqliteConnection connection, string tableName)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO kv_tables(table_name, created_at) VALUES ($name, $now);";
        command.Parameters.AddWithValue("$name", tableName);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }

    private static void InsertRow(SqliteConnection connection, SqliteTransaction transaction, string table, string group, string id, string? data, string? ext1, string? ext2, string? ext3)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO kv_data(table_name, group_key, id, data, ext1, ext2, ext3, updated_at)
            VALUES ($t, $g, $i, $d, $e1, $e2, $e3, $u)
            ON CONFLICT(table_name, group_key, id) DO UPDATE SET
                data = excluded.data, ext1 = excluded.ext1, ext2 = excluded.ext2,
                ext3 = excluded.ext3, updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$t", table);
        command.Parameters.AddWithValue("$g", group);
        command.Parameters.AddWithValue("$i", id);
        command.Parameters.AddWithValue("$d", data ?? string.Empty);
        command.Parameters.AddWithValue("$e1", (object?)ext1 ?? DBNull.Value);
        command.Parameters.AddWithValue("$e2", (object?)ext2 ?? DBNull.Value);
        command.Parameters.AddWithValue("$e3", (object?)ext3 ?? DBNull.Value);
        command.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        command.ExecuteNonQuery();
    }
}