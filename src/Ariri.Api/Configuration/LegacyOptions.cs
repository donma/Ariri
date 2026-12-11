using Ariri.Core.Admin;

namespace Ariri.Api.Configuration;

/// <summary>
/// Legacy contract settings. Values here are only the *initial* defaults; the authoritative values live
/// in the database and are editable from the control plane (see ILegacySecretStore). They are never
/// written to logs or metrics.
/// </summary>
public sealed class LegacyOptions
{
    public const string SectionName = "Legacy";

    /// <summary>Enables the /api/Op and /api/Qu controllers. Kept for operational switch-off only.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Signature token used when the database has no value yet. Defaults to the upstream sample so a
    /// fresh install behaves exactly like the original; rotate it from the control plane.
    /// </summary>
    public string HashToken { get; set; } = LegacySamples.HashToken;

    /// <summary>ClearPool passphrase used when the database has no value yet.</summary>
    public string ClearToken { get; set; } = LegacySamples.ClearToken;

    /// <summary>
    /// MD5 salt appended by ToMD5 when the database has no value yet. Upstream default is "no2don";
    /// keeping it preserves byte-identical signatures.
    /// </summary>
    public string SignatureSalt { get; set; } = LegacySamples.SignatureSalt;

    /// <summary>Default overlap window (seconds) the control plane offers when rotating secrets.</summary>
    public int SecretRotationOverlapSeconds { get; set; } = 3600;

    /// <summary>Admin session idle timeout in minutes.</summary>
    public int AdminSessionMinutes { get; set; } = 120;

    /// <summary>Failed logins before the account is locked.</summary>
    public int AdminMaxFailedAttempts { get; set; } = 5;

    /// <summary>Lockout duration in seconds once the failed-attempt budget is exhausted.</summary>
    public int AdminLockoutSeconds { get; set; } = 300;

    /// <summary>Maximum accepted request body in bytes. 0 keeps the framework default.</summary>
    public long MaxRequestBodyBytes { get; set; }

    /// <summary>
    /// Enables app.UseHttpsRedirection(). Off by default: the legacy site terminated TLS upstream and
    /// adding the middleware here would emit 307s the old API contract never produced.
    /// </summary>
    public bool UseHttpsRedirection { get; set; }

    /// <summary>
    /// Deployment culture. Legacy ToLower()/ToUpper() are culture sensitive, so this must match the
    /// old site. null keeps the process default.
    /// </summary>
    public string? Culture { get; set; }

    public void Validate()
    {
        if (HashToken is null)
        {
            throw new InvalidOperationException("Legacy:HashToken must not be null.");
        }

        if (ClearToken is null)
        {
            throw new InvalidOperationException("Legacy:ClearToken must not be null.");
        }

        if (SignatureSalt is null)
        {
            throw new InvalidOperationException("Legacy:SignatureSalt must not be null.");
        }

        if (SecretRotationOverlapSeconds < 0)
        {
            throw new InvalidOperationException("Legacy:SecretRotationOverlapSeconds must be >= 0.");
        }

        if (AdminSessionMinutes < 5)
        {
            throw new InvalidOperationException("Legacy:AdminSessionMinutes must be >= 5.");
        }

        if (AdminMaxFailedAttempts < 1)
        {
            throw new InvalidOperationException("Legacy:AdminMaxFailedAttempts must be >= 1.");
        }

        if (AdminLockoutSeconds < 1)
        {
            throw new InvalidOperationException("Legacy:AdminLockoutSeconds must be >= 1.");
        }

        if (MaxRequestBodyBytes < 0)
        {
            throw new InvalidOperationException("Legacy:MaxRequestBodyBytes must be >= 0.");
        }
    }
}
