using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>Diagnostics captured while opening and validating the database file.</summary>
public sealed record DatabaseDiagnostics(string Path, string JournalMode, string Synchronous, string QuickCheck);

/// <summary>
/// Public bootstrap entry point: verifies the file, applies the schema and the required PRAGMAs, and
/// runs an optional integrity check. Used by the API host and by the migration/tooling projects.
/// </summary>
public static class DatabaseBootstrap
{
    /// <summary>
    /// Opens the existing database file (never creates a new one implicitly), verifies WAL is active,
    /// applies the schema inside a transaction and validates integrity when requested.
    /// </summary>
    public static DatabaseDiagnostics Initialize(string path, SqliteOptions options)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Database file '{path}' was not found. Refusing to create an empty database implicitly.", path);
        }

        using var connection = SqliteConnectionFactory.Open(path, options, verifyJournalMode: true);

        SchemaMigrator.EnsureSchema(connection, options);

        var quickCheck = "skipped";
        if (options.QuickCheckOnStartup)
        {
            quickCheck = SqliteConnectionFactory.ExecuteScalarString(connection, "PRAGMA quick_check;") ?? "unknown";
            if (!string.Equals(quickCheck, "ok", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"PRAGMA quick_check failed for '{path}': {quickCheck}. Restore from a known-good backup.");
            }
        }

        var journal = SqliteConnectionFactory.ExecuteScalarString(connection, "PRAGMA journal_mode;") ?? "unknown";
        var synchronous = SqliteConnectionFactory.ExecuteScalarString(connection, "PRAGMA synchronous;") ?? "unknown";
        return new DatabaseDiagnostics(path, journal, synchronous, quickCheck);
    }

    /// <summary>Creates a brand-new database file and applies the schema. Explicit, first-time use only.</summary>
    public static DatabaseDiagnostics CreateNew(string path, SqliteOptions options)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
               {
                   DataSource = path,
                   Mode = SqliteOpenMode.ReadWriteCreate,
                   Pooling = false,
               }.ToString()))
        {
            connection.Open();
            SqliteConnectionFactory.Execute(connection, "PRAGMA journal_mode = WAL;");
        }

        return Initialize(path, options);
    }

    /// <summary>Runs PRAGMA integrity_check (slow; for restore verification, not every startup).</summary>
    public static string IntegrityCheck(string path, SqliteOptions options)
    {
        using var connection = SqliteConnectionFactory.Open(path, options, verifyJournalMode: true);
        return SqliteConnectionFactory.ExecuteScalarString(connection, "PRAGMA integrity_check;") ?? "unknown";
    }
}