using Ariri.Api.Configuration;
using Ariri.Api.ControlPlane;
using Ariri.Core.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Ariri.Api.Controllers;

public sealed record LoginRequest(string? UserName, string? Password);

public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

[Route("api/cp/auth")]
[ApiController]
public sealed class ControlPlaneAuthController : ControllerBase
{
    private readonly AdminAuthService _auth;
    private readonly AdminSessionService _sessions;
    private readonly IAdminUserStore _users;
    private readonly IAuditLog _audit;
    private readonly LegacyOptions _options;

    public ControlPlaneAuthController(
        AdminAuthService auth,
        AdminSessionService sessions,
        IAdminUserStore users,
        IAuditLog audit,
        IOptions<LegacyOptions> options)
    {
        _auth = auth;
        _sessions = sessions;
        _users = users;
        _audit = audit;
        _options = options.Value;
    }

    /// <summary>Session bootstrap for the SPA. Never returns the password hash.</summary>
    [HttpGet("me")]
    public IActionResult Me()
    {
        var session = _sessions.Find(Request.Cookies[AdminSessionService.CookieName]);
        if (session is null)
        {
            return Unauthorized(new { error = "not_authenticated" });
        }

        var user = _users.Find(session.UserName);
        if (user is null)
        {
            return Unauthorized(new { error = "not_authenticated" });
        }

        return Ok(new
        {
            userName = user.UserName,
            mustChangePassword = user.MustChangePassword,
            csrfToken = session.CsrfToken,
        });
    }

    [HttpPost("login")]
    public IActionResult Login([FromBody] LoginRequest request)
    {
        if (string.IsNullOrEmpty(request.UserName) || string.IsNullOrEmpty(request.Password))
        {
            return BadRequest(new { error = "credentials_required" });
        }

        var result = _auth.SignIn(request.UserName, request.Password, HttpContext.SourceIp());

        switch (result.Outcome)
        {
            case LoginOutcome.Success when result.User is not null:
            {
                var session = _sessions.Create(result.User.UserName);
                _sessions.UpdateMustChangePassword(session.SessionId, result.User.MustChangePassword);

                Response.Cookies.Append(AdminSessionService.CookieName, session.SessionId, BuildCookieOptions());

                return Ok(new
                {
                    userName = result.User.UserName,
                    mustChangePassword = result.User.MustChangePassword,
                    csrfToken = session.CsrfToken,
                });
            }

            case LoginOutcome.LockedOut:
                return StatusCode(StatusCodes.Status423Locked, new
                {
                    error = "account_locked",
                    lockedUntilUnixMs = result.LockedUntilUnixMs,
                });

            case LoginOutcome.Disabled:
                return StatusCode(StatusCodes.Status403Forbidden, new { error = "account_disabled" });

            default:
                return Unauthorized(new
                {
                    error = "invalid_credentials",
                    remainingAttempts = result.RemainingAttempts,
                });
        }
    }

    [HttpPost("password")]
    [ControlPlaneAuthorize]
    public IActionResult Password([FromBody] ChangePasswordRequest request)
    {
        var session = _sessions.Find(Request.Cookies[AdminSessionService.CookieName]);
        if (session is null)
        {
            return Unauthorized(new { error = "not_authenticated" });
        }

        // CSRF is enforced by the filter for this mutation; the session must be the cookie one.
        var (ok, error) = _auth.ChangePassword(
            session,
            request.CurrentPassword ?? string.Empty,
            request.NewPassword ?? string.Empty,
            HttpContext.SourceIp());

        return ok
            ? Ok(new { ok = true })
            : BadRequest(new { error = "password_policy", message = error });
    }

    [HttpPost("logout")]
    [ControlPlaneAuthorize]
    public IActionResult Logout()
    {
        var session = _sessions.Find(Request.Cookies[AdminSessionService.CookieName]);
        if (session is not null)
        {
            _auth.SignOut(session, HttpContext.SourceIp());
        }

        Response.Cookies.Delete(AdminSessionService.CookieName, BuildCookieOptions());
        return Ok(new { ok = true });
    }

    private CookieOptions BuildCookieOptions() => new()
    {
        HttpOnly = true,
        Secure = Request.IsHttps,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        MaxAge = TimeSpan.FromMinutes(_options.AdminSessionMinutes),
    };
}
