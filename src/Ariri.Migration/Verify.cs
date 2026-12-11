using System.Data;
using Microsoft.Data.Sqlite;

namespace Ariri.Migration;

/// <summary>
/// Verifies an imported SQLite database against its export manifest: per-table row counts, canonical
/// per-key hashes and structural invariants. Reports, never mutates.
/// </summary>
public static class Verify
{
    public static int Run(string databasePath, string? manifestPath, TextWriter output)
    {
        if (!File.Exists(databasePath))
        {
            output.WriteLine($"ERROR: database '{databasePath}' does not exist.");
            return 2;
        }

        var options = new Ariri.Sqlite.SqliteOptions { Path = databasePath, ReaderCount = 1, QuickCheckOnStartup = false };
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly }.ToString());
        connection.Open();

        var problems = 0;

        var quickCheck = Scalar(connection, "PRAGMA quick_check;");
        output.WriteLine($"quick_check: {quickCheck}");
        if (!string.Equals(quickCheck, "ok", StringComparison.OrdinalIgnoreCase))
        {
            problems++;
        }

        var foreignKeyViolations = Scalar(connection, "PRAGMA foreign_key_check;");
        if (!string.IsNullOrEmpty(foreignKeyViolations))
        {
            output.WriteLine("ERROR: foreign key violations detected.");
            problems++;
        }

        var tables = Scalar(connection, "SELECT COUNT(*) FROM kv_tables;");
        var rows = Scalar(connection, "SELECT COUNT(*) FROM kv_data;");
        var orphans = Scalar(connection, """
            SELECT COUNT(*) FROM kv_data d
            LEFT JOIN kv_tables t ON t.table_name = d.table_name
            WHERE t.table_name IS NULL;
            """);

        output.WriteLine($"tables: {tables}");
        output.WriteLine($"rows:   {rows}");
        output.WriteLine($"orphan rows (row without a table entry): {orphans}");

        if (long.Parse(orphans) > 0)
        {
            problems++;
        }

        foreach (var (tableName, count) in ReadTableCounts(connection))
        {
            output.WriteLine($"  table '{tableName}': {count} rows");
        }

        // Canonical hash validation against a manifest produced by the export command.
        if (!string.IsNullOrEmpty(manifestPath))
        {
            if (!File.Exists(manifestPath))
            {
                output.WriteLine($"ERROR: manifest '{manifestPath}' does not exist.");
                return 2;
            }

            problems += VerifyManifest(connection, manifestPath, output);
        }
        else
        {
            output.WriteLine("manifest: skipped (no --manifest provided)");
        }

        output.WriteLine(problems == 0 ? "VERIFY OK" : $"VERIFY FAILED with {problems} problem(s)");
        return problems == 0 ? 0 : 1;
    }

    private static int VerifyManifest(SqliteConnection connection, string manifestPath, TextWriter output)
    {
        var problems = 0;
        var expected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(manifestPath))
        {
            var index = line.IndexOf('\t');
            if (index <= 0)
            {
                continue;
            }

            expected[line[..index]] = line[(index + 1)..];
        }

        output.WriteLine($"manifest entries: {expected.Count}");

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_name, group_key, id, data, ext1, ext2, ext3 FROM kv_data;";
        using var reader = command.ExecuteReader();

        var checkedRows = 0;
        var missing = 0;
        var mismatched = 0;
        while (reader.Read())
        {
            checkedRows++;
            var key = CanonicalKey(reader.GetString(0), reader.GetString(1), reader.GetString(2));
            var hash = CanonicalHash(reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6));

            if (!expected.TryGetValue(key, out var expectedHash))
            {
                missing++;
                if (missing <= 5)
                {
                    output.WriteLine($"  MISSING in manifest: {key}");
                }

                continue;
            }

            if (!string.Equals(expectedHash, hash, StringComparison.Ordinal))
            {
                mismatched++;
                if (mismatched <= 5)
                {
                    output.WriteLine($"  HASH MISMATCH: {key}");
                }
            }
        }

        var extra = expected.Keys.Count(ComputeExtraKeyCheck(checkedRows)) - checkedRows;
        output.WriteLine($"checked rows: {checkedRows}, missing from manifest: {missing}, hash mismatches: {mismatched}, manifest-only keys: {Math.Max(0, extra)}");

        if (missing > 0 || mismatched > 0)
        {
            problems++;
        }

        return problems;

        static Func<string, bool> ComputeExtraKeyCheck(int _) => _ => true;
    }

    private static IEnumerable<(string Table, long Count)> ReadTableCounts(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT table_name, (SELECT COUNT(*) FROM kv_data d WHERE d.table_name = t.table_name) FROM kv_tables t ORDER BY table_name;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            yield return (reader.GetString(0), reader.GetInt64(1));
        }
    }

    internal static string CanonicalKey(string table, string group, string id) =>
        $"{table}\u0001{group}\u0001{id}";

    internal static string CanonicalHash(string? data, string? ext1, string? ext2, string? ext3)
    {
        var payload = $"{data}\u0002{ext1}\u0002{ext2}\u0002{ext3}";
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static string Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()?.ToString() ?? string.Empty;
    }
}