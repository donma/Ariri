namespace Ariri.Core.Admin;

public sealed record AdminUser(
    string UserName,
    bool MustChangePassword,
    long CreatedAtUnixMs,
    long? PasswordChangedAtUnixMs,
    int FailedAttempts,
    long? LockedUntilUnixMs,
    bool Disabled);

/// <summary>Control-plane user store. Passwords are stored only as PBKDF2 hashes.</summary>
public interface IAdminUserStore
{
    /// <summary>Creates the default admin/root account when no user exists. Returns true when created.</summary>
    bool EnsureDefaultUser();

    AdminUser? Find(string userName);

    IReadOnlyList<AdminUser> List();

    /// <summary>Constant-time credential check plus failed-attempt accounting and lockout.</summary>
    LoginResult VerifyPassword(string userName, string password, int maxFailedAttempts, int lockoutSeconds);

    /// <summary>Replaces the password and clears the must-change flag.</summary>
    void ChangePassword(string userName, string newPassword);

    void ResetFailedAttempts(string userName);

    void RecordFailedAttempt(string userName, int maxFailedAttempts, int lockoutSeconds);
}

public enum LoginOutcome
{
    Success,
    InvalidCredentials,
    LockedOut,
    Disabled,
}

public sealed record LoginResult(LoginOutcome Outcome, AdminUser? User, int RemainingAttempts, long? LockedUntilUnixMs);
