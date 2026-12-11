namespace Ariri.Core.Admin;

/// <summary>
/// Holds the legacy signing material in memory so the hot legacy request path never touches the
/// database. Three independent values are configurable from the control plane:
///   * HashToken      — the token concatenated into the signed payload;
///   * SignatureSalt  — the value appended by ToMD5 (upstream default "no2don");
///   * ClearToken     — the ClearPool passphrase (not a signature, compared directly).
///
/// Rotation semantics:
///   * a rotation installs the new value immediately and keeps the previous value acceptable until
///     the overlap deadline, so clients can migrate one by one without downtime;
///   * a deadline of zero disables the overlap; the previous values are dropped at once;
///   * the snapshot is immutable and swapped atomically, so verification always sees a consistent set.
/// </summary>
public interface ILegacySecretStore
{
    /// <summary>True when the hash token is still the public sample value from upstream.</summary>
    bool HashTokenIsSample { get; }

    /// <summary>True when the clear token is still the public sample value from upstream.</summary>
    bool ClearTokenIsSample { get; }

    /// <summary>True when the MD5 salt is still the public sample value from upstream.</summary>
    bool SignatureSaltIsSample { get; }

    /// <summary>Verified signature token. True when the candidate matches current or previous.</summary>
    bool MatchesHashToken(string? candidate);

    /// <summary>Verified ClearPool token. True when the candidate matches current or previous.</summary>
    bool MatchesClearToken(string? candidate);

    /// <summary>Current values, for the control plane to display (masked by the caller).</summary>
    LegacySecretSnapshot Current { get; }

    /// <summary>
    /// Installs new secrets. Null or empty leaves a value unchanged. <paramref name="overlapSeconds"/>
    /// keeps the previous values acceptable for that long; 0 drops them immediately.
    /// </summary>
    void Rotate(string? hashToken, string? clearToken, string? signatureSalt, int overlapSeconds);

    /// <summary>
    /// Retires any still-accepted previous values immediately. Separate from <see cref="Rotate"/> because
    /// rotating to the current values is a no-op, so it cannot be used to close a window.
    /// </summary>
    void CloseOverlap();
}

/// <summary>Immutable view of the legacy secrets, including any still-accepted previous values.</summary>
public sealed record LegacySecretSnapshot(
    string HashToken,
    string ClearToken,
    string SignatureSalt,
    string? PreviousHashToken,
    string? PreviousClearToken,
    string? PreviousSignatureSalt,
    long OverlapUntilUnixMs)
{
    public bool OverlapActive(long nowUnixMs) =>
        OverlapUntilUnixMs > nowUnixMs
        && (!string.IsNullOrEmpty(PreviousHashToken)
            || !string.IsNullOrEmpty(PreviousClearToken)
            || !string.IsNullOrEmpty(PreviousSignatureSalt));

    /// <summary>
    /// All (token, salt) pairs a request signature may legitimately have been produced with.
    /// The current pair is always first. Previous combinations are included only while the overlap
    /// window is open, so an old secret can never outlive its rotation.
    /// </summary>
    public IEnumerable<(string HashToken, string Salt)> SignatureCandidates(long nowUnixMs)
    {
        yield return (HashToken, SignatureSalt);

        if (!OverlapActive(nowUnixMs))
        {
            yield break;
        }

        var previousHash = PreviousHashToken;
        var previousSalt = PreviousSignatureSalt;

        // Independent fallbacks: only the value that actually changed has a previous entry, so these
        // combinations cover "only salt rotated", "only token rotated" and "both rotated".
        if (previousHash is not null)
        {
            yield return (previousHash, SignatureSalt);

            if (previousSalt is not null)
            {
                yield return (previousHash, previousSalt);
            }
        }

        if (previousSalt is not null)
        {
            yield return (HashToken, previousSalt);
        }
    }
}

/// <summary>Upstream sample values. Kept only so the UI can warn that they must be replaced.</summary>
public static class LegacySamples
{
    public const string HashToken = "TATAKOSAN";

    public const string ClearToken = "token";

    public const string SignatureSalt = "no2don";
}