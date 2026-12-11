using System.Security.Cryptography;
using System.Text;
using Ariri.Api.Configuration;
using Ariri.Core.Admin;
using Microsoft.Extensions.Options;

namespace Ariri.Api.ControlPlane;

/// <summary>
/// Browser session for the control plane. The cookie carries a random session id only; the server keeps
/// the session payload in memory (and, for restart survival, a short-lived protected ticket is not used:
/// a restart intentionally logs everyone out because this is an admin surface).
///
/// Cookies are HttpOnly + SameSite=Strict, and a per-session CSRF token must be echoed in a header for
/// every mutating request.
/// </summary>
public sealed class AdminSessionService
{
    public const string CookieName = "ariri_cp_session";
    public const string CsrfHeaderName = "X-Ariri-CSRF";

    private readonly Dictionary<string, AdminSession> _sessions = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly TimeSpan _idleTimeout;

    public AdminSessionService(IOptions<LegacyOptions> options)
    {
        _idleTimeout = TimeSpan.FromMinutes(Math.Max(5, options.Value.AdminSessionMinutes));
    }

    public AdminSession Create(string userName)
    {
        var session = new AdminSession(
            SessionId: Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant(),
            UserName: userName,
            CsrfToken: Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant(),
            CreatedAt: DateTimeOffset.UtcNow,
            LastSeen: DateTimeOffset.UtcNow,
            MustChangePassword: false);

        lock (_gate)
        {
            PruneLocked();
            _sessions[session.SessionId] = session;
        }

        return session;
    }

    public AdminSession? Find(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_sessions.TryGetValue(sessionId, out var session))
            {
                return null;
            }

            if (DateTimeOffset.UtcNow - session.LastSeen > _idleTimeout)
            {
                _sessions.Remove(sessionId);
                return null;
            }

            return session with { LastSeen = DateTimeOffset.UtcNow };
        }
    }

    public void Touch(AdminSession session)
    {
        lock (_gate)
        {
            if (_sessions.ContainsKey(session.SessionId))
            {
                _sessions[session.SessionId] = session;
            }
        }
    }

    public void UpdateMustChangePassword(string sessionId, bool mustChange)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(sessionId, out var session))
            {
                _sessions[sessionId] = session with { MustChangePassword = mustChange };
            }
        }
    }

    public void Remove(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        lock (_gate)
        {
            _sessions.Remove(sessionId);
        }
    }

    /// <summary>Drops every session for a user (used after a password change).</summary>
    public void RemoveAllForUser(string userName, string? exceptSessionId = null)
    {
        lock (_gate)
        {
            foreach (var id in _sessions
                         .Where(pair => string.Equals(pair.Value.UserName, userName, StringComparison.Ordinal)
                                        && !string.Equals(pair.Key, exceptSessionId, StringComparison.Ordinal))
                         .Select(pair => pair.Key)
                         .ToArray())
            {
                _sessions.Remove(id);
            }
        }
    }

    private void PruneLocked()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var id in _sessions.Where(pair => now - pair.Value.LastSeen > _idleTimeout).Select(pair => pair.Key).ToArray())
        {
            _sessions.Remove(id);
        }
    }

    /// <summary>Constant-time CSRF comparison.</summary>
    public static bool CsrfMatches(string? provided, string expected) =>
        provided is not null
        && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided),
            Encoding.UTF8.GetBytes(expected));
}

public sealed record AdminSession(
    string SessionId,
    string UserName,
    string CsrfToken,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeen,
    bool MustChangePassword);