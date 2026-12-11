using Ariri.Api.Configuration;
using Ariri.Core.Admin;
using Ariri.Sqlite;
using Microsoft.Extensions.Options;

namespace Ariri.Api.ControlPlane;

/// <summary>
/// Orchestrates control-plane authentication: credential verification, session creation, forced
/// password change and audit logging.
/// </summary>
public sealed class AdminAuthService
{
    private readonly IAdminUserStore _users;
    private readonly AdminSessionService _sessions;
    private readonly IAuditLog _audit;
    private readonly LegacyOptions _options;

    public AdminAuthService(
        IAdminUserStore users,
        AdminSessionService sessions,
        IAuditLog audit,
        IOptions<LegacyOptions> options)
    {
        _users = users;
        _sessions = sessions;
        _audit = audit;
        _options = options.Value;
    }

    public LoginResult SignIn(string userName, string password, string? sourceIp)
    {
        var result = _users.VerifyPassword(
            userName,
            password,
            _options.AdminMaxFailedAttempts,
            _options.AdminLockoutSeconds);

        switch (result.Outcome)
        {
            case LoginOutcome.Success when result.User is not null:
                _audit.Write(userName, "cp.login", "success", sourceIp: sourceIp);
                return result;

            case LoginOutcome.LockedOut:
                _audit.Write(userName, "cp.login", "locked", detail: "too many failed attempts", sourceIp: sourceIp);
                return result;

            case LoginOutcome.Disabled:
                _audit.Write(userName, "cp.login", "disabled", sourceIp: sourceIp);
                return result;

            default:
                _audit.Write(userName, "cp.login", "invalid", detail: "invalid credentials", sourceIp: sourceIp);
                return result;
        }
    }

    public (bool Ok, string Error) ChangePassword(
        AdminSession session,
        string currentPassword,
        string newPassword,
        string? sourceIp)
    {
        if (!PasswordPolicy.TryValidate(session.UserName, newPassword, out var error))
        {
            _audit.Write(session.UserName, "cp.password", "rejected", detail: error, sourceIp: sourceIp);
            return (false, error);
        }

        var check = _users.VerifyPassword(
            session.UserName,
            currentPassword,
            _options.AdminMaxFailedAttempts,
            _options.AdminLockoutSeconds);

        if (check.Outcome != LoginOutcome.Success)
        {
            _audit.Write(session.UserName, "cp.password", "rejected", detail: "current password incorrect", sourceIp: sourceIp);
            return (false, "目前密碼不正確。");
        }

        if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
        {
            return (false, "新密碼不可與目前密碼相同。");
        }

        _users.ChangePassword(session.UserName, newPassword);
        _sessions.UpdateMustChangePassword(session.SessionId, false);
        _sessions.RemoveAllForUser(session.UserName, session.SessionId);

        _audit.Write(session.UserName, "cp.password", "success", sourceIp: sourceIp);
        return (true, string.Empty);
    }

    public void SignOut(AdminSession session, string? sourceIp)
    {
        _sessions.Remove(session.SessionId);
        _audit.Write(session.UserName, "cp.logout", "success", sourceIp: sourceIp);
    }
}
