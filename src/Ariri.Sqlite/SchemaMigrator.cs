using Ariri.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>
/// Creates and upgrades the schema inside a transaction and records the version with
/// PRAGMA user_version.
///
///   v1 : legacy KV tables (kv_tables, kv_data). Never modified by later versions.
///   v2 : control-plane tables (ariri_settings, ariri_admin_user, ariri_api_token, ariri_admin_audit).
///        Purely additive: the legacy KV schema and its semantics are untouched.
///
/// The legacy logical table "maindata" is created on first initialisation.
/// </summary>
public static class SchemaMigrator
{
    public const string LegacyDefaultTable = "maindata";

    public const int CurrentVersion = 2;

    public static void EnsureSchema(SqliteConnection connection, SqliteOptions options)
    {
        var version = SqliteConnectionFactory.ExecuteScalarLong(connection, "PRAGMA user_version;");

        if (version == CurrentVersion)
        {
            return;
        }

        if (version > CurrentVersion)
        {
            throw new StorageException(
                $"Database schema version {version} is newer than this build supports ({CurrentVersion}). Refusing to start.");
        }

        if (version == 0)
        {
            CreateLegacySchema(connection);
            version = 1;
        }

        if (version == 1)
        {
            CreateControlPlaneSchema(connection);
        }

        _ = options;
    }

    private static void CreateLegacySchema(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS kv_tables (
              table_name TEXT COLLATE BINARY PRIMARY KEY NOT NULL,
              created_at INTEGER NOT NULL
            ) WITHOUT ROWID;
            """);

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS kv_data (
              table_name TEXT COLLATE BINARY NOT NULL,
              group_key TEXT COLLATE BINARY NOT NULL,
              id TEXT COLLATE BINARY NOT NULL,
              data TEXT NOT NULL,
              ext1 TEXT, ext2 TEXT, ext3 TEXT,
              updated_at INTEGER NOT NULL,
              PRIMARY KEY(table_name, group_key, id),
              FOREIGN KEY(table_name) REFERENCES kv_tables(table_name)
            ) WITHOUT ROWID;
            """);

        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT OR IGNORE INTO kv_tables(table_name, created_at) VALUES ($name, $now);";
            insert.Parameters.AddWithValue("$name", LegacyDefaultTable);
            insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            insert.ExecuteNonQuery();
        }

        // v1 keeps its historical value so a downgrade would still find what it expects.
        Execute(connection, transaction, "PRAGMA user_version = 1;");
        transaction.Commit();
    }

    /// <summary>
    /// Additive control-plane schema. These tables are never read by the legacy request path.
    /// </summary>
    private static void CreateControlPlaneSchema(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS ariri_settings (
              key TEXT COLLATE BINARY PRIMARY KEY NOT NULL,
              value TEXT NOT NULL,
              updated_at INTEGER NOT NULL
            ) WITHOUT ROWID;
            """);

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS ariri_admin_user (
              user_name TEXT COLLATE BINARY PRIMARY KEY NOT NULL,
              password_hash TEXT NOT NULL,
              password_salt TEXT NOT NULL,
              password_iterations INTEGER NOT NULL,
              must_change_password INTEGER NOT NULL DEFAULT 1,
              created_at INTEGER NOT NULL,
              password_changed_at INTEGER,
              failed_attempts INTEGER NOT NULL DEFAULT 0,
              locked_until INTEGER,
              disabled INTEGER NOT NULL DEFAULT 0
            ) WITHOUT ROWID;
            """);

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS ariri_api_token (
              token_id TEXT COLLATE BINARY PRIMARY KEY NOT NULL,
              name TEXT NOT NULL,
              token_hash TEXT NOT NULL,
              scopes TEXT NOT NULL,
              created_at INTEGER NOT NULL,
              created_by TEXT NOT NULL,
              expires_at INTEGER,
              last_used_at INTEGER,
              revoked_at INTEGER
            ) WITHOUT ROWID;
            """);

        Execute(connection, transaction, """
            CREATE UNIQUE INDEX IF NOT EXISTS ix_ariri_api_token_hash ON ariri_api_token(token_hash);
            """);

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS ariri_admin_audit (
              audit_id INTEGER PRIMARY KEY AUTOINCREMENT,
              at_unix_ms INTEGER NOT NULL,
              actor TEXT NOT NULL,
              action TEXT NOT NULL,
              target_table TEXT,
              target_group TEXT,
              target_id TEXT,
              detail TEXT,
              result TEXT NOT NULL,
              source_ip TEXT
            );
            """);

        Execute(connection, transaction, """
            CREATE INDEX IF NOT EXISTS ix_ariri_admin_audit_at ON ariri_admin_audit(at_unix_ms DESC);
            """);

        Execute(connection, transaction, $"PRAGMA user_version = {CurrentVersion};");
        transaction.Commit();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
