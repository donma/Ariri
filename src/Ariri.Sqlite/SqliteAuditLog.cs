using Ariri.Core.Admin;
using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>SQLite audit trail for the control plane. Payloads and secret values are never stored.</summary>
public sealed class SqliteAuditLog : IAuditLog, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();
    private int _disposed;

    public SqliteAuditLog(string path, SqliteOptions options)
    {
        _connection = SqliteConnectionFactory.Open(path, options, verifyJournalMode: false);
    }

    public void Write(
        string actor,
        string action,
        string result,
        string? targetTable = null,
        string? targetGroup = null,
        string? targetId = null,
        string? detail = null,
        string? sourceIp = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

            using var command = _connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ariri_admin_audit(at_unix_ms, actor, action, target_table, target_group, target_id, detail, result, source_ip)
                VALUES ($at, $actor, $action, $t, $g, $i, $detail, $result, $ip);
                """;
            command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$actor", actor);
            command.Parameters.AddWithValue("$action", action);
            command.Parameters.AddWithValue("$t", (object?)targetTable ?? DBNull.Value);
            command.Parameters.AddWithValue("$g", (object?)targetGroup ?? DBNull.Value);
            command.Parameters.AddWithValue("$i", (object?)targetId ?? DBNull.Value);
            command.Parameters.AddWithValue("$detail", (object?)detail ?? DBNull.Value);
            command.Parameters.AddWithValue("$result", result);
            command.Parameters.AddWithValue("$ip", (object?)sourceIp ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<AuditEntry> Query(int limit, long? beforeUnixMs, string? action)
    {
        limit = Math.Clamp(limit, 1, 1000);

        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = """
                SELECT audit_id, at_unix_ms, actor, action, target_table, target_group, target_id, detail, result, source_ip
                FROM ariri_admin_audit
                WHERE ($before IS NULL OR at_unix_ms < $before)
                  AND ($action IS NULL OR action = $action)
                ORDER BY audit_id DESC
                LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$before", (object?)beforeUnixMs ?? DBNull.Value);
            command.Parameters.AddWithValue("$action", (object?)action ?? DBNull.Value);
            command.Parameters.AddWithValue("$limit", limit);

            using var reader = command.ExecuteReader();
            var result = new List<AuditEntry>();
            while (reader.Read())
            {
                result.Add(new AuditEntry(
                    AuditId: reader.GetInt64(0),
                    AtUnixMs: reader.GetInt64(1),
                    Actor: reader.GetString(2),
                    Action: reader.GetString(3),
                    TargetTable: reader.IsDBNull(4) ? null : reader.GetString(4),
                    TargetGroup: reader.IsDBNull(5) ? null : reader.GetString(5),
                    TargetId: reader.IsDBNull(6) ? null : reader.GetString(6),
                    Detail: reader.IsDBNull(7) ? null : reader.GetString(7),
                    Result: reader.GetString(8),
                    SourceIp: reader.IsDBNull(9) ? null : reader.GetString(9)));
            }

            return result;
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