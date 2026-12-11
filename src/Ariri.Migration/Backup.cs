using Microsoft.Data.Sqlite;

namespace Ariri.Migration;

/// <summary>
/// Online backup using SQLite's backup API through Microsoft.Data.Sqlite: produces a consistent
/// snapshot of a live database without stopping the writer, including everything already committed to
/// WAL. Copying the .db file alone would miss WAL contents; this tool never does that.
/// </summary>
public static class Backup
{
    public static int Run(string sourcePath, string targetPath, TextWriter output)
    {
        if (!File.Exists(sourcePath))
        {
            output.WriteLine($"ERROR: source database '{sourcePath}' does not exist.");
            return 2;
        }

        if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("ERROR: source and target must be different files.");
            return 2;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var source = new SqliteConnectionStringBuilder { DataSource = sourcePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        var target = new SqliteConnectionStringBuilder { DataSource = targetPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();

        using var sourceConnection = new SqliteConnection(source);
        using var targetConnection = new SqliteConnection(target);
        sourceConnection.Open();
        targetConnection.Open();

        // A read-only connection cannot start the recovery a WAL-mode database may need before its
        // backup API call, so verify readability directly with a cheap read first.
        using (var probe = sourceConnection.CreateCommand())
        {
            probe.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
            probe.ExecuteScalar();
        }

        sourceConnection.BackupDatabase(targetConnection);

        // The source is opened read-only: never checkpoint a live server's WAL from here. The running
        // Ariri process owns the WAL lifecycle; PASSIVE checkpointing from a second connection on a
        // read-only handle is what produced SQLITE_IOERR disk I/O errors.
        using (var verify = targetConnection.CreateCommand())
        {
            verify.CommandText = "PRAGMA quick_check;";
            var result = verify.ExecuteScalar()?.ToString();
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
            {
                output.WriteLine($"ERROR: backup failed quick_check: {result}");
                return 1;
            }
        }

        output.WriteLine($"backup written to '{targetPath}' ({new FileInfo(targetPath).Length} bytes), quick_check ok");
        return 0;
    }

    /// <summary>Restores a backup to a live path and verifies integrity (used in restore drills).</summary>
    public static int Restore(string backupPath, string targetPath, TextWriter output)
    {
        if (!File.Exists(backupPath))
        {
            output.WriteLine($"ERROR: backup '{backupPath}' does not exist.");
            return 2;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var stale = targetPath + suffix;
            if (File.Exists(stale))
            {
                File.Delete(stale);
            }
        }

        File.Copy(backupPath, targetPath);

        var result = Ariri.Sqlite.DatabaseBootstrap.IntegrityCheck(targetPath, new Ariri.Sqlite.SqliteOptions { Path = targetPath, ReaderCount = 1, QuickCheckOnStartup = false });
        if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine($"ERROR: restored database failed integrity_check: {result}");
            return 1;
        }

        output.WriteLine($"restored '{backupPath}' to '{targetPath}', integrity_check ok");
        return 0;
    }
}