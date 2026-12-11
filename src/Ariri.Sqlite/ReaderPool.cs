using System.Collections.Concurrent;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>
/// Pool of reader connections.
///
/// SQLite IO is synchronous, but *waiting for a free connection must not block a thread pool thread*:
/// under load that starves the pool, which in turn prevents the writer loop and the request pipeline
/// from running (a self-inflicted deadlock). Therefore the slot wait is async and the synchronous
/// SQLite call happens only once a slot is already owned, for the short duration of one query.
/// </summary>
public sealed class ReaderPool : IAsyncDisposable, IDisposable
{
    private const string GetSql =
        "SELECT data, ext1, ext2, ext3, updated_at FROM kv_data WHERE table_name = $t AND group_key = $g AND id = $i;";

    private const string ExistsSql =
        "SELECT 1 FROM kv_data WHERE table_name = $t AND group_key = $g AND id = $i LIMIT 1;";

    private const string TableExistsSql =
        "SELECT 1 FROM kv_tables WHERE table_name = $t LIMIT 1;";

    private const string TableSummariesSql = """
        SELECT t.table_name, t.created_at,
               (SELECT COUNT(*) FROM kv_data d WHERE d.table_name = t.table_name)
        FROM kv_tables t
        ORDER BY t.table_name;
        """;

    private readonly ConcurrentBag<SqliteConnection> _connections;
    private readonly SemaphoreSlim _slots;
    private readonly SqliteOptions _options;
    private int _disposed;

    public ReaderPool(string path, SqliteOptions options)
    {
        _options = options;
        _connections = new ConcurrentBag<SqliteConnection>();
        _slots = new SemaphoreSlim(options.ReaderCount, options.ReaderCount);

        try
        {
            for (var i = 0; i < options.ReaderCount; i++)
            {
                _connections.Add(SqliteConnectionFactory.Open(path, options, verifyJournalMode: i == 0));
            }
        }
        catch
        {
            foreach (var connection in _connections)
            {
                connection.Dispose();
            }

            throw;
        }
    }

    public int Count => _options.ReaderCount;

    /// <summary>Full row read by composite primary key. Returns null when absent.</summary>
    public async ValueTask<DataRecord?> GetAsync(ValueKey key, CancellationToken cancellationToken)
    {
        var lease = await RentAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var command = lease.Connection.CreateCommand();
            command.CommandText = GetSql;
            command.Parameters.AddWithValue("$t", key.Table);
            command.Parameters.AddWithValue("$g", key.Group);
            command.Parameters.AddWithValue("$i", key.Id);

            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            return new DataRecord(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetInt64(4));
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>
    /// Existence probe that never reads the data column. A missing logical table raises
    /// <see cref="Ariri.Core.Storage.TableNotFoundException"/>, mirroring Azure Table.
    /// </summary>
    public async ValueTask<bool> ExistsAsync(ValueKey key, CancellationToken cancellationToken)
    {
        var lease = await RentAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureTableExists(lease.Connection, key.Table);

            using var command = lease.Connection.CreateCommand();
            command.CommandText = ExistsSql;
            command.Parameters.AddWithValue("$t", key.Table);
            command.Parameters.AddWithValue("$g", key.Group);
            command.Parameters.AddWithValue("$i", key.Id);
            return command.ExecuteScalar() is not null;
        }
        finally
        {
            lease.Dispose();
        }
    }

    public async ValueTask<bool> TableExistsAsync(string table, CancellationToken cancellationToken)
    {
        var lease = await RentAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var command = lease.Connection.CreateCommand();
            command.CommandText = TableExistsSql;
            command.Parameters.AddWithValue("$t", table);
            return command.ExecuteScalar() is not null;
        }
        finally
        {
            lease.Dispose();
        }
    }

    private void EnsureTableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = TableExistsSql;
        command.Parameters.AddWithValue("$t", table);
        if (command.ExecuteScalar() is null)
        {
            throw new Ariri.Core.Storage.TableNotFoundException(table);
        }
    }

    // ---------------------------------------------------------------- control plane queries

    public IReadOnlyList<TableSummary> QueryTableSummaries()
    {
        var lease = RentAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
        try
        {
            using var command = lease.Connection.CreateCommand();
            command.CommandText = TableSummariesSql;
            using var reader = command.ExecuteReader();
            var result = new List<TableSummary>();
            while (reader.Read())
            {
                result.Add(new TableSummary(reader.GetString(0), reader.GetInt64(2), reader.GetInt64(1)));
            }

            return result;
        }
        catch (SqliteException ex)
        {
            throw SqliteErrorMapper.Map(ex);
        }
        finally
        {
            lease.Dispose();
        }
    }

    /// <summary>
    /// Counts rows for a table with optional prefix filters. Prefix (not substring) matching keeps the
    /// query index-friendly on the composite primary key.
    /// </summary>
    public int CountRows(string table, string? groupPrefix, string? idPrefix)
    {
        var lease = RentAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
        try
        {
            using var command = lease.Connection.CreateCommand();
            var (where, parameters) = BuildRowFilter(table, groupPrefix, idPrefix);
            command.CommandText = "SELECT COUNT(*) FROM kv_data WHERE " + where + ";";
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            return Convert.ToInt32(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (SqliteException ex)
        {
            throw SqliteErrorMapper.Map(ex);
        }
        finally
        {
            lease.Dispose();
        }
    }

    public IReadOnlyList<RowSummary> QueryRows(string table, string? groupPrefix, string? idPrefix, int skip, int take)
    {
        take = Math.Clamp(take, 1, 200);
        skip = Math.Max(0, skip);

        var lease = RentAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult();
        try
        {
            using var command = lease.Connection.CreateCommand();
            var (where, parameters) = BuildRowFilter(table, groupPrefix, idPrefix);
            command.CommandText = $"""
                SELECT group_key, id, LENGTH(data), updated_at,
                       CASE WHEN ext1 IS NULL AND ext2 IS NULL AND ext3 IS NULL THEN 0 ELSE 1 END
                FROM kv_data
                WHERE {where}
                ORDER BY group_key, id
                LIMIT $take OFFSET $skip;
                """;
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            command.Parameters.AddWithValue("$take", take);
            command.Parameters.AddWithValue("$skip", skip);

            using var reader = command.ExecuteReader();
            var result = new List<RowSummary>(take);
            while (reader.Read())
            {
                result.Add(new RowSummary(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt64(3),
                    reader.GetInt64(4) != 0));
            }

            return result;
        }
        catch (SqliteException ex)
        {
            throw SqliteErrorMapper.Map(ex);
        }
        finally
        {
            lease.Dispose();
        }
    }

    private static (string Where, List<(string Name, object Value)> Parameters) BuildRowFilter(
        string table,
        string? groupPrefix,
        string? idPrefix)
    {
        var parameters = new List<(string, object)> { ("$t", table) };
        var where = new System.Text.StringBuilder("table_name = $t");

        // LIKE with an escaped prefix. The escape character is applied to user input so that a literal
        // '%' or '_' in a key cannot turn into a wildcard.
        if (!string.IsNullOrEmpty(groupPrefix))
        {
            where.Append(" AND group_key LIKE $g ESCAPE '\\'");
            parameters.Add(("$g", EscapeLike(groupPrefix) + "%"));
        }

        if (!string.IsNullOrEmpty(idPrefix))
        {
            where.Append(" AND id LIKE $i ESCAPE '\\'");
            parameters.Add(("$i", EscapeLike(idPrefix) + "%"));
        }

        return (where.ToString(), parameters);
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("%", "\\%", StringComparison.Ordinal)
             .Replace("_", "\\_", StringComparison.Ordinal);

    private async ValueTask<Lease> RentAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        // Async wait: guarantees no thread pool thread is parked while a connection is busy.
        await _slots.WaitAsync(cancellationToken).ConfigureAwait(false);

        if (_connections.TryTake(out var connection))
        {
            return new Lease(this, connection);
        }

        _slots.Release();
        throw new InvalidOperationException("Reader connection accounting is inconsistent.");
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return ValueTask.CompletedTask;
        }

        while (_connections.TryTake(out var connection))
        {
            connection.Dispose();
        }

        _slots.Dispose();
        return ValueTask.CompletedTask;
    }

    private sealed class Lease : IDisposable
    {
        private readonly ReaderPool _pool;
        private SqliteConnection? _connection;

        public Lease(ReaderPool pool, SqliteConnection connection)
        {
            _pool = pool;
            _connection = connection;
        }

        public SqliteConnection Connection => _connection
            ?? throw new ObjectDisposedException(nameof(Lease));

        public void Dispose()
        {
            var connection = Interlocked.Exchange(ref _connection, null);
            if (connection is null)
            {
                return;
            }

            _pool._connections.Add(connection);
            try
            {
                _pool._slots.Release();
            }
            catch (ObjectDisposedException)
            {
                // Pool shut down while a lease was outstanding.
            }
        }
    }
}