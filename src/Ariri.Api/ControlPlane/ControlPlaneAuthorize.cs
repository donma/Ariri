using Ariri.Api.ControlPlane;
using Ariri.Core.Admin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Ariri.Api.ControlPlane;

/// <summary>
/// Resolves the caller for /api/cp from the browser session cookie, requiring a CSRF header on mutations.
/// Writes 401/403 directly so action code never has to.
///
/// API tokens were removed from this product: the control plane is a browser-only admin surface, and an
/// unused credential path is an unnecessary attack surface. The test console exercises the API through
/// the operator's own session instead.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ControlPlaneAuthorizeAttribute : TypeFilterAttribute
{
    public ControlPlaneAuthorizeAttribute(string requiredScope = ControlPlaneScopes.Read)
        : base(typeof(ControlPlaneAuthorizeFilter))
    {
        RequiredScope = requiredScope;
    }

    public string RequiredScope { get; }
}

public sealed class ControlPlaneAuthorizeFilter : IAsyncAuthorizationFilter
{
    private static readonly string[] MutationMethods = ["POST", "PUT", "PATCH", "DELETE"];

    private readonly AdminSessionService _sessions;
    private readonly IAdminUserStore _users;

    public ControlPlaneAuthorizeFilter(AdminSessionService sessions, IAdminUserStore users)
    {
        _sessions = sessions;
        _users = users;
    }

    public Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;

        var session = _sessions.Find(http.Request.Cookies[AdminSessionService.CookieName]);
        if (session is null)
        {
            context.Result = new UnauthorizedObjectResult(new { error = "not_authenticated" });
            return Task.CompletedTask;
        }

        // A user that must change their password can only reach the password endpoints.
        var user = _users.Find(session.UserName);
        if (user is null || user.Disabled)
        {
            _sessions.Remove(session.SessionId);
            context.Result = new UnauthorizedObjectResult(new { error = "not_authenticated" });
            return Task.CompletedTask;
        }

        if (user.MustChangePassword)
        {
            var path = http.Request.Path.Value ?? string.Empty;
            if (!path.EndsWith("/api/cp/auth/password", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith("/api/cp/auth/me", StringComparison.OrdinalIgnoreCase)
                && !path.EndsWith("/api/cp/auth/logout", StringComparison.OrdinalIgnoreCase))
            {
                context.Result = new ObjectResult(new { error = "password_change_required" })
                {
                    StatusCode = StatusCodes.Status428PreconditionRequired,
                };
                return Task.CompletedTask;
            }
        }

        // CSRF: every mutating request must echo the per-session token.
        if (MutationMethods.Contains(http.Request.Method, StringComparer.OrdinalIgnoreCase))
        {
            var provided = http.Request.Headers[AdminSessionService.CsrfHeaderName].ToString();
            if (!AdminSessionService.CsrfMatches(provided, session.CsrfToken))
            {
                context.Result = new ObjectResult(new { error = "csrf_failed" })
                {
                    StatusCode = StatusCodes.Status403Forbidden,
                };
                return Task.CompletedTask;
            }
        }

        _sessions.Touch(session);
        http.Items[ControlPlaneContext.Actor] = session.UserName;
        http.Items[ControlPlaneContext.Session] = session;
        return Task.CompletedTask;
    }
}

/// <summary>
/// Scope names for the admin endpoints. Every caller is a signed-in administrator, so these now only
/// distinguish "reads" from "changes" for readability; they no longer gate token permissions.
/// </summary>
public static class ControlPlaneScopes
{
    public const string Read = "read";
    public const string Write = "write";
    public const string Admin = "admin";
}

/// <summary>HttpContext.Items keys shared by the filter and controllers.</summary>
public static class ControlPlaneContext
{
    public const string Actor = "ariri.cp.actor";
    public const string Session = "ariri.cp.session";
}

public static class ControlPlaneHttpContextExtensions
{
    public static string Actor(this HttpContext context) =>
        context.Items.TryGetValue(ControlPlaneContext.Actor, out var value) ? value as string ?? "unknown" : "unknown";

    public static AdminSession? Session(this HttpContext context) =>
        context.Items.TryGetValue(ControlPlaneContext.Session, out var value) ? value as AdminSession : null;

    public static string? SourceIp(this HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString();
}