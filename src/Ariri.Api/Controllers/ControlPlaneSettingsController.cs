using Ariri.Api.ControlPlane;
using Ariri.Api.Legacy;
using Ariri.Core.Admin;
using Ariri.Sqlite;
using Microsoft.AspNetCore.Mvc;

namespace Ariri.Api.Controllers;

public sealed record RotateSecretsRequest(
    string? HashToken,
    string? ClearToken,
    string? SignatureSalt,
    int? OverlapSeconds);

public sealed record SignatureRequest(string? Kind, string? Table, string? Group, string? Id);

[Route("api/cp")]
[ApiController]
[ControlPlaneAuthorize(ControlPlaneScopes.Admin)]
public sealed class ControlPlaneSettingsController : ControllerBase
{
    private readonly ILegacySecretStore _secrets;
    private readonly IAuditLog _audit;

    public ControlPlaneSettingsController(ILegacySecretStore secrets, IAuditLog audit)
    {
        _secrets = secrets;
        _audit = audit;
    }

    /// <summary>Masked view of the legacy signing material plus rotation state.</summary>
    [HttpGet("secrets")]
    public IActionResult Secrets()
    {
        var snapshot = _secrets.Current;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        return Ok(new
        {
            hashToken = SecretMask.Mask(snapshot.HashToken),
            clearToken = SecretMask.Mask(snapshot.ClearToken),
            signatureSalt = SecretMask.Mask(snapshot.SignatureSalt),
            hashTokenIsSample = _secrets.HashTokenIsSample,
            clearTokenIsSample = _secrets.ClearTokenIsSample,
            signatureSaltIsSample = _secrets.SignatureSaltIsSample,
            overlapActive = snapshot.OverlapActive(now),
            overlapUntilUnixMs = snapshot.OverlapUntilUnixMs > now ? snapshot.OverlapUntilUnixMs : (long?)null,
            previousHashToken = snapshot.PreviousHashToken is null ? null : SecretMask.Mask(snapshot.PreviousHashToken),
            previousClearToken = snapshot.PreviousClearToken is null ? null : SecretMask.Mask(snapshot.PreviousClearToken),
            previousSignatureSalt = snapshot.PreviousSignatureSalt is null ? null : SecretMask.Mask(snapshot.PreviousSignatureSalt),
        });
    }

    /// <summary>
    /// Rotates the signing material at runtime. Every client must switch to the new values; the overlap
    /// window keeps the previous values acceptable for the given number of seconds so the migration can
    /// be done without downtime.
    /// </summary>
    [HttpPost("secrets/rotate")]
    public IActionResult Rotate([FromBody] RotateSecretsRequest request)
    {
        if (string.IsNullOrEmpty(request.HashToken)
            && string.IsNullOrEmpty(request.ClearToken)
            && string.IsNullOrEmpty(request.SignatureSalt))
        {
            return BadRequest(new { error = "nothing_to_rotate" });
        }

        var overlap = request.OverlapSeconds ?? 0;
        if (overlap < 0)
        {
            return BadRequest(new { error = "invalid_overlap" });
        }

        var before = _secrets.Current;
        _secrets.Rotate(request.HashToken, request.ClearToken, request.SignatureSalt, overlap);
        var after = _secrets.Current;

        // Audit masked values only: the full secret must never be recoverable from the audit trail.
        var detail = new List<string>();
        if (!string.Equals(before.HashToken, after.HashToken, StringComparison.Ordinal))
        {
            detail.Add($"hashToken {SecretMask.Mask(before.HashToken)} -> {SecretMask.Mask(after.HashToken)}");
        }

        if (!string.Equals(before.ClearToken, after.ClearToken, StringComparison.Ordinal))
        {
            detail.Add($"clearToken {SecretMask.Mask(before.ClearToken)} -> {SecretMask.Mask(after.ClearToken)}");
        }

        if (!string.Equals(before.SignatureSalt, after.SignatureSalt, StringComparison.Ordinal))
        {
            detail.Add($"signatureSalt {SecretMask.Mask(before.SignatureSalt)} -> {SecretMask.Mask(after.SignatureSalt)}");
        }

        _audit.Write(
            HttpContext.Actor(),
            "cp.secrets.rotate",
            "success",
            detail: $"{string.Join("; ", detail)}; overlapSeconds={overlap}",
            sourceIp: HttpContext.SourceIp());

        return Ok(new
        {
            ok = true,
            overlapActive = after.OverlapActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            overlapUntilUnixMs = after.OverlapUntilUnixMs,
        });
    }

    /// <summary>
    /// Reveals one unmasked secret for the operator to inspect or copy, on demand.
    ///
    /// Deliberate limits: one field per call (never the whole set), admin scope only, and every reveal
    /// is written to the audit trail. The audit records *which* field was revealed and its masked form,
    /// never the value, so the trail itself cannot leak a secret.
    /// </summary>
    [HttpGet("secrets/reveal")]
    public IActionResult Reveal([FromQuery] string? name)
    {
        var snapshot = _secrets.Current;
        string? value;
        string canonical;

        switch (name?.Trim().ToLowerInvariant())
        {
            case "hashtoken":
                canonical = "hashToken";
                value = snapshot.HashToken;
                break;
            case "signaturesalt":
                canonical = "signatureSalt";
                value = snapshot.SignatureSalt;
                break;
            case "cleartoken":
                canonical = "clearToken";
                value = snapshot.ClearToken;
                break;
            default:
                return BadRequest(new { error = "unknown_secret", allowed = new[] { "hashToken", "signatureSalt", "clearToken" } });
        }

        _audit.Write(
            HttpContext.Actor(),
            "cp.secrets.reveal",
            "success",
            detail: $"{canonical} revealed (was {SecretMask.Mask(value)})",
            sourceIp: HttpContext.SourceIp());

        // A revealed secret must never land in a shared cache or the back/forward cache.
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, private";
        Response.Headers.Pragma = "no-cache";

        return Ok(new { name = canonical, value });
    }

    /// <summary>
    /// Computes a legacy signature server-side so the test console never needs the raw secrets.
    ///
    /// This keeps the operator's browser from holding the signing material at all: the console sends the
    /// payload parts it wants signed and gets back only the MD5. The endpoint requires the admin session,
    /// and the result is not audited because it reveals nothing an admin could not already compute with
    /// the reveal endpoint.
    /// </summary>
    [HttpPost("secrets/sign")]
    public IActionResult Sign([FromBody] SignatureRequest request)
    {
        if (string.IsNullOrEmpty(request.Kind))
        {
            return BadRequest(new { error = "kind_required", allowed = new[] { "data", "table" } });
        }

        var snapshot = _secrets.Current;
        var salt = snapshot.SignatureSalt;
        var hashToken = snapshot.HashToken;

        string payload;
        switch (request.Kind.Trim().ToLowerInvariant())
        {
            case "data":
                payload = LegacySign.DataSignPayload(request.Table, request.Group, request.Id, hashToken);
                break;
            case "table":
                payload = LegacySign.TableSignPayload(request.Table, hashToken);
                break;
            default:
                return BadRequest(new { error = "unknown_kind", allowed = new[] { "data", "table" } });
        }

        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate, private";
        return Ok(new { sign = payload.ToMd5(salt) });
    }

    /// <summary>Closes an open overlap window immediately, retiring the previous values.</summary>
    [HttpPost("secrets/overlap/close")]
    public IActionResult CloseOverlap()
    {
        var before = _secrets.Current;
        if (!before.OverlapActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
        {
            return Ok(new { ok = true, changed = false });
        }

        _secrets.CloseOverlap();

        _audit.Write(HttpContext.Actor(), "cp.secrets.overlap.close", "success", sourceIp: HttpContext.SourceIp());
        return Ok(new { ok = true, changed = true });
    }
}