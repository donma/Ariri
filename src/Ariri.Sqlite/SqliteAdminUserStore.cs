using Ariri.Core.Admin;
using Ariri.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>SQLite implementation of the control-plane user store.</summary>
public sealed class SqliteAdminUserStore : IAdminUserStore, IDisposable
{
    private const string SelectColumns =
        "user_name, must_change_password, created_at, password_changed_at, failed_attempts, locked_until, disabled";

    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();
    private int _disposed;

    public SqliteAdminUserStore(string path, SqliteOptions options)
    {
        _connection = SqliteConnectionFactory.Open(path, options, verifyJournalMode: false);
    }

    public bool EnsureDefaultUser()
    {
        lock (_gate)
        {
            using var countCommand = _connection.CreateCommand();
            countCommand.CommandText = "SELECT COUNT(*) FROM ariri_admin_user;";
            var existing = Convert.ToInt64(countCommand.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            if (existing > 0)
            {
                return false;
            }

            var hash = PasswordHasher.Hash(PasswordPolicy.DefaultPassword);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            using var insert = _connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO ariri_admin_user(
                    user_name, password_hash, password_salt, password_iterations,
                    must_change_password, created_at, password_changed_at, failed_attempts, locked_until, disabled)
                VALUES ($u, $h, $s, $i, 1, $now, NULL, 0, NULL, 0);
                """;
            insert.Parameters.AddWithValue("$u", PasswordPolicy.DefaultUserName);
            insert.Parameters.AddWithValue("$h", hash.Hash);
            insert.Parameters.AddWithValue("$s", hash.Salt);
            insert.Parameters.AddWithValue("$i", hash.Iterations);
            insert.Parameters.AddWithValue("$now", now);
            insert.ExecuteNonQuery();
            return true;
        }
    }

    public AdminUser? Find(string userName)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = $"SELECT {SelectColumns} FROM ariri_admin_user WHERE user_name = $u;";
            command.Parameters.AddWithValue("$u", userName);
            using var reader = command.ExecuteReader();
            return reader.Read() ? Map(reader) : null;
        }
    }

    public IReadOnlyList<AdminUser> List()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = $"SELECT {SelectColumns} FROM ariri_admin_user ORDER BY user_name;";
            using var reader = command.ExecuteReader();
            var result = new List<AdminUser>();
            while (reader.Read())
            {
                result.Add(Map(reader));
            }

            return result;
        }
    }

    public LoginResult VerifyPassword(string userName, string password, int maxFailedAttempts, int lockoutSeconds)
    {
        lock (_gate)
        {
            var user = QueryWithSecrets(userName);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            if (user is null)
            {
                // Always pay the hashing cost so a missing user is not distinguishable by timing.
                PasswordHasher.Verify(password, Convert.ToBase64String(new byte[32]), Convert.ToBase64String(new byte[16]), PasswordHasher.DefaultIterations);
                return new LoginResult(LoginOutcome.InvalidCredentials, null, maxFailedAttempts, null);
            }

            if (user.Public.Disabled)
            {
                return new LoginResult(LoginOutcome.Disabled, user.Public, 0, null);
            }

            if (user.Public.LockedUntilUnixMs is { } lockedUntil && lockedUntil > now)
            {
                return new LoginResult(LoginOutcome.LockedOut, user.Public, 0, lockedUntil);
            }

            if (!PasswordHasher.Verify(password, user.Hash, user.Salt, user.Iterations))
            {
                var attempts = user.Public.FailedAttempts + 1;
                long? lockUntil = null;
                if (maxFailedAttempts > 0 && attempts >= maxFailedAttempts)
                {
                    lockUntil = now + (Math.Max(1, lockoutSeconds) * 1000L);
                    attempts = 0;
                }

                using var update = _connection.CreateCommand();
                update.CommandText = "UPDATE ariri_admin_user SET failed_attempts = $a, locked_until = $l WHERE user_name = $u;";
                update.Parameters.AddWithValue("$a", attempts);
                update.Parameters.AddWithValue("$l", (object?)lockUntil ?? DBNull.Value);
                update.Parameters.AddWithValue("$u", userName);
                update.ExecuteNonQuery();

                return lockUntil is { } until
                    ? new LoginResult(LoginOutcome.LockedOut, user.Public, 0, until)
                    : new LoginResult(LoginOutcome.InvalidCredentials, user.Public, Math.Max(0, maxFailedAttempts - attempts), null);
            }

            using (var reset = _connection.CreateCommand())
            {
                reset.CommandText = "UPDATE ariri_admin_user SET failed_attempts = 0, locked_until = NULL WHERE user_name = $u;";
                reset.Parameters.AddWithValue("$u", userName);
                reset.ExecuteNonQuery();
            }

            return new LoginResult(LoginOutcome.Success, user.Public, maxFailedAttempts, null);
        }
    }

    public void ChangePassword(string userName, string newPassword)
    {
        lock (_gate)
        {
            var hash = PasswordHasher.Hash(newPassword);
            using var update = _connection.CreateCommand();
            update.CommandText = """
                UPDATE ariri_admin_user
                SET password_hash = $h, password_salt = $s, password_iterations = $i,
                    must_change_password = 0, password_changed_at = $now,
                    failed_attempts = 0, locked_until = NULL
                WHERE user_name = $u;
                """;
            update.Parameters.AddWithValue("$h", hash.Hash);
            update.Parameters.AddWithValue("$s", hash.Salt);
            update.Parameters.AddWithValue("$i", hash.Iterations);
            update.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            update.Parameters.AddWithValue("$u", userName);
            if (update.ExecuteNonQuery() == 0)
            {
                throw new StorageException("The admin user no longer exists.");
            }
        }
    }

    public void ResetFailedAttempts(string userName)
    {
        lock (_gate)
        {
            using var update = _connection.CreateCommand();
            update.CommandText = "UPDATE ariri_admin_user SET failed_attempts = 0, locked_until = NULL WHERE user_name = $u;";
            update.Parameters.AddWithValue("$u", userName);
            update.ExecuteNonQuery();
        }
    }

    public void RecordFailedAttempt(string userName, int maxFailedAttempts, int lockoutSeconds)
    {
        // Covered by VerifyPassword, which owns the atomic accounting under the same lock.
        _ = userName;
        _ = maxFailedAttempts;
        _ = lockoutSeconds;
    }

    private sealed record UserWithSecrets(AdminUser Public, string Hash, string Salt, int Iterations);

    private UserWithSecrets? QueryWithSecrets(string userName)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"""
            SELECT {SelectColumns}, password_hash, password_salt, password_iterations
            FROM ariri_admin_user WHERE user_name = $u;
            """;
        command.Parameters.AddWithValue("$u", userName);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var publicUser = Map(reader);
        return new UserWithSecrets(publicUser, reader.GetString(7), reader.GetString(8), reader.GetInt32(9));
    }

    private static AdminUser Map(Microsoft.Data.Sqlite.SqliteDataReader reader) => new(
        UserName: reader.GetString(0),
        MustChangePassword: reader.GetInt64(1) != 0,
        CreatedAtUnixMs: reader.GetInt64(2),
        PasswordChangedAtUnixMs: reader.IsDBNull(3) ? null : reader.GetInt64(3),
        FailedAttempts: reader.GetInt32(4),
        LockedUntilUnixMs: reader.IsDBNull(5) ? null : reader.GetInt64(5),
        Disabled: reader.GetInt64(6) != 0);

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