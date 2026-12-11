using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>
/// Applies the documented PRAGMA set to every connection and verifies what the engine actually
/// accepted. journal_mode is persistent; the rest are per connection and re-applied every time.
/// </summary>
internal static class SqliteConnectionFactory
{
    public static SqliteConnection Open(string path, SqliteOptions options, bool verifyJournalMode)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Default,
            Pooling = false,
            DefaultTimeout = Math.Max(1, options.BusyTimeoutMs / 1000),
        };

        var connection = new SqliteConnection(builder.ToString());
        connection.Open();
        ApplyPragmas(connection, options, verifyJournalMode);
        return connection;
    }

    public static void ApplyPragmas(SqliteConnection connection, SqliteOptions options, bool verifyJournalMode)
    {
        Execute(connection, "PRAGMA foreign_keys = ON;");
        Execute(connection, $"PRAGMA busy_timeout = {options.BusyTimeoutMs};");
        Execute(connection, $"PRAGMA cache_size = -{options.PageCacheKiB};");
        Execute(connection, "PRAGMA temp_store = DEFAULT;");
        Execute(connection, $"PRAGMA mmap_size = {options.MmapSize};");

        var durability = string.Equals(options.Durability, "NORMAL", StringComparison.OrdinalIgnoreCase)
            ? "NORMAL"
            : "FULL";
        Execute(connection, $"PRAGMA synchronous = {durability};");

        if (verifyJournalMode)
        {
            var mode = ExecuteScalarString(connection, "PRAGMA journal_mode = WAL;");
            if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"SQLite did not accept journal_mode=WAL (got '{mode}'). WAL is required; refusing to start.");
            }
        }

        if (ExecuteScalarLong(connection, "PRAGMA foreign_keys;") != 1)
        {
            throw new InvalidOperationException("SQLite did not accept foreign_keys=ON.");
        }

        var journal = ExecuteScalarString(connection, "PRAGMA journal_mode;");
        if (!string.Equals(journal, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unexpected journal_mode '{journal}'; WAL is required.");
        }
    }

    public static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public static string? ExecuteScalarString(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString();
    }

    public static long ExecuteScalarLong(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var result = command.ExecuteScalar();
        return result is null or DBNull ? 0 : Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }
}
