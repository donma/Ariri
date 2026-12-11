using Ariri.Core.Admin;

namespace Ariri.Sqlite;

/// <summary>
/// In-memory, atomically swapped legacy secrets. Resolution order is
/// database setting → configured/environment value → upstream sample value.
///
/// The legacy request path calls <see cref="MatchesHashToken"/> on every signature check, so this must
/// stay allocation-light and lock-free for reads.
/// </summary>
public sealed class LegacySecretStore : ILegacySecretStore
{
    private readonly ISettingsStore _settings;
    private readonly string _configuredHashToken;
    private readonly string _configuredClearToken;
    private readonly string _configuredSignatureSalt;
    private readonly Lock _writeGate = new();

    private LegacySecretSnapshot _snapshot;

    public LegacySecretStore(
        ISettingsStore settings,
        string configuredHashToken,
        string configuredClearToken,
        string configuredSignatureSalt)
    {
        _settings = settings;
        _configuredHashToken = configuredHashToken;
        _configuredClearToken = configuredClearToken;
        _configuredSignatureSalt = configuredSignatureSalt;
        _snapshot = Load();
    }

    public LegacySecretSnapshot Current => Volatile.Read(ref _snapshot);

    public bool HashTokenIsSample =>
        string.Equals(Current.HashToken, LegacySamples.HashToken, StringComparison.Ordinal);

    public bool ClearTokenIsSample =>
        string.Equals(Current.ClearToken, LegacySamples.ClearToken, StringComparison.Ordinal);

    public bool SignatureSaltIsSample =>
        string.Equals(Current.SignatureSalt, LegacySamples.SignatureSalt, StringComparison.Ordinal);

    public bool MatchesHashToken(string? candidate)
    {
        if (candidate is null)
        {
            return false;
        }

        var snapshot = Volatile.Read(ref _snapshot);
        if (string.Equals(candidate, snapshot.HashToken, StringComparison.Ordinal))
        {
            return true;
        }

        return snapshot.OverlapActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            && snapshot.PreviousHashToken is { } previous
            && string.Equals(candidate, previous, StringComparison.Ordinal);
    }

    public bool MatchesClearToken(string? candidate)
    {
        if (candidate is null)
        {
            return false;
        }

        var snapshot = Volatile.Read(ref _snapshot);
        if (string.Equals(candidate, snapshot.ClearToken, StringComparison.Ordinal))
        {
            return true;
        }

        return snapshot.OverlapActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
            && snapshot.PreviousClearToken is { } previous
            && string.Equals(candidate, previous, StringComparison.Ordinal);
    }

    public void Rotate(string? hashToken, string? clearToken, string? signatureSalt, int overlapSeconds)
    {
        lock (_writeGate)
        {
            var current = Volatile.Read(ref _snapshot);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var nextHash = string.IsNullOrEmpty(hashToken) ? current.HashToken : hashToken;
            var nextClear = string.IsNullOrEmpty(clearToken) ? current.ClearToken : clearToken;
            var nextSalt = string.IsNullOrEmpty(signatureSalt) ? current.SignatureSalt : signatureSalt;

            var hashChanged = !string.Equals(nextHash, current.HashToken, StringComparison.Ordinal);
            var clearChanged = !string.Equals(nextClear, current.ClearToken, StringComparison.Ordinal);
            var saltChanged = !string.Equals(nextSalt, current.SignatureSalt, StringComparison.Ordinal);

            if (!hashChanged && !clearChanged && !saltChanged)
            {
                return;
            }

            var overlapMs = Math.Max(0, overlapSeconds) * 1000L;
            var overlapUntil = overlapMs > 0 ? now + overlapMs : 0;

            // Only keep a previous value for a secret that actually changed; otherwise a stale value
            // would silently remain acceptable.
            var previousHash = hashChanged && overlapMs > 0 ? current.HashToken : null;
            var previousClear = clearChanged && overlapMs > 0 ? current.ClearToken : null;
            var previousSalt = saltChanged && overlapMs > 0 ? current.SignatureSalt : null;

            var next = new LegacySecretSnapshot(
                nextHash,
                nextClear,
                nextSalt,
                previousHash,
                previousClear,
                previousSalt,
                overlapUntil);

            var updates = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [SettingKeys.LegacyHashToken] = nextHash,
                [SettingKeys.LegacyClearToken] = nextClear,
                [SettingKeys.LegacySignatureSalt] = nextSalt,
                [SettingKeys.LegacyPreviousHashToken] = previousHash,
                [SettingKeys.LegacyPreviousClearToken] = previousClear,
                [SettingKeys.LegacyPreviousSignatureSalt] = previousSalt,
                [SettingKeys.LegacySecretOverlapUntil] = overlapUntil > 0
                    ? overlapUntil.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : null,
            };

            _settings.SetMany(updates);
            Volatile.Write(ref _snapshot, next);
        }
    }

    /// <summary>
    /// Ends an open overlap window immediately, retiring the previous values. Distinct from
    /// <see cref="Rotate"/> because rotating to the same values is a no-op and would leave the previous
    /// values acceptable until the deadline: closing the window must always take effect.
    /// </summary>
    public void CloseOverlap()
    {
        lock (_writeGate)
        {
            var current = Volatile.Read(ref _snapshot);
            if (!current.OverlapActive(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))
            {
                return;
            }

            var next = new LegacySecretSnapshot(
                current.HashToken,
                current.ClearToken,
                current.SignatureSalt,
                null,
                null,
                null,
                0);

            _settings.SetMany(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [SettingKeys.LegacyPreviousHashToken] = null,
                [SettingKeys.LegacyPreviousClearToken] = null,
                [SettingKeys.LegacyPreviousSignatureSalt] = null,
                [SettingKeys.LegacySecretOverlapUntil] = null,
            });

            Volatile.Write(ref _snapshot, next);
        }
    }

    /// <summary>
    /// Resolves the initial snapshot. Expired overlaps are dropped on load so a restart does not
    /// resurrect an old secret.
    /// </summary>
    private LegacySecretSnapshot Load()
    {
        var hash = _settings.Get(SettingKeys.LegacyHashToken)
                   ?? (_configuredHashToken.Length > 0 ? _configuredHashToken : LegacySamples.HashToken);
        var clear = _settings.Get(SettingKeys.LegacyClearToken)
                    ?? (_configuredClearToken.Length > 0 ? _configuredClearToken : LegacySamples.ClearToken);
        var salt = _settings.Get(SettingKeys.LegacySignatureSalt)
                   ?? (_configuredSignatureSalt.Length > 0 ? _configuredSignatureSalt : LegacySamples.SignatureSalt);

        var overlapUntil = _settings.GetInt64(SettingKeys.LegacySecretOverlapUntil) ?? 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (overlapUntil <= now)
        {
            return new LegacySecretSnapshot(hash, clear, salt, null, null, null, 0);
        }

        return new LegacySecretSnapshot(
            hash,
            clear,
            salt,
            _settings.Get(SettingKeys.LegacyPreviousHashToken),
            _settings.Get(SettingKeys.LegacyPreviousClearToken),
            _settings.Get(SettingKeys.LegacyPreviousSignatureSalt),
            overlapUntil);
    }
}