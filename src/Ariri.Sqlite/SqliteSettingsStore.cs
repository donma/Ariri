using Ariri.Core.Admin;
using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>
/// SQLite-backed settings store. Values are small key/value pairs used by the control plane; they are
/// written synchronously on this dedicated connection because control-plane traffic is low and must be
/// immediately durable (a lost admin password or secret rotation would be operationally severe).
/// </summary>
public sealed class SqliteSettingsStore : ISettingsStore, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private int _disposed;

    public SqliteSettingsStore(string path, SqliteOptions options)
    {
        _connection = SqliteConnectionFactory.Open(path, options, verifyJournalMode: false);
        Reload();
    }

    public string? Get(string key)
    {
        lock (_gate)
        {
            return _cache.TryGetValue(key, out var value) ? value : null;
        }
    }

    public long? GetInt64(string key)
    {
        var raw = Get(key);
        return long.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    public void Set(string key, string value) =>
        SetMany(new Dictionary<string, string?>(StringComparer.Ordinal) { [key] = value });

    public void SetMany(IReadOnlyDictionary<string, string?> values)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

            using var transaction = _connection.BeginTransaction();
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            foreach (var pair in values)
            {
                if (pair.Value is null)
                {
                    using var delete = _connection.CreateCommand();
                    delete.Transaction = transaction;
                    delete.CommandText = "DELETE FROM ariri_settings WHERE key = $k;";
                    delete.Parameters.AddWithValue("$k", pair.Key);
                    delete.ExecuteNonQuery();
                    _cache.Remove(pair.Key);
                    continue;
                }

                using var upsert = _connection.CreateCommand();
                upsert.Transaction = transaction;
                upsert.CommandText = """
                    INSERT INTO ariri_settings(key, value, updated_at) VALUES ($k, $v, $t)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
                    """;
                upsert.Parameters.AddWithValue("$k", pair.Key);
                upsert.Parameters.AddWithValue("$v", pair.Value);
                upsert.Parameters.AddWithValue("$t", now);
                upsert.ExecuteNonQuery();
                _cache[pair.Key] = pair.Value;
            }

            transaction.Commit();
        }
    }

    public IReadOnlyDictionary<string, string> GetAll()
    {
        lock (_gate)
        {
            return new Dictionary<string, string>(_cache, StringComparer.Ordinal);
        }
    }

    private void Reload()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM ariri_settings;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            _cache[reader.GetString(0)] = reader.GetString(1);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        lock (_gate)
        {
            _connection.Dispose();
        }
    }
}