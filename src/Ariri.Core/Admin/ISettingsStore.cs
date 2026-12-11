namespace Ariri.Core.Admin;

/// <summary>
/// Settings that live in the database so an operator can change them from /cp without a restart.
/// Only non-secret configuration belongs here; legacy secrets are handled by <see cref="ILegacySecretStore"/>.
/// </summary>
public static class SettingKeys
{
    /// <summary>Legacy signature token (the value appended to Table+Group+Id before hashing).</summary>
    public const string LegacyHashToken = "legacy.hash_token";

    /// <summary>Legacy ClearPool passphrase.</summary>
    public const string LegacyClearToken = "legacy.clear_token";

    /// <summary>Legacy MD5 salt appended by ToMD5 (upstream default "no2don").</summary>
    public const string LegacySignatureSalt = "legacy.signature_salt";

    /// <summary>
    /// Unix-ms deadline until which the previous legacy secrets are still accepted after a rotation.
    /// Zero / absent means no overlap window.
    /// </summary>
    public const string LegacySecretOverlapUntil = "legacy.overlap_until";

    /// <summary>Previous values kept only while the overlap window is open.</summary>
    public const string LegacyPreviousHashToken = "legacy.previous_hash_token";

    public const string LegacyPreviousClearToken = "legacy.previous_clear_token";

    public const string LegacyPreviousSignatureSalt = "legacy.previous_signature_salt";

    /// <summary>Audit retention in days. 0 disables pruning.</summary>
    public const string AuditRetentionDays = "audit.retention_days";
}

/// <summary>Persistent key/value settings store (authoritative copy lives in the database).</summary>
public interface ISettingsStore
{
    string? Get(string key);

    long? GetInt64(string key);

    void Set(string key, string value);

    void SetMany(IReadOnlyDictionary<string, string?> values);

    IReadOnlyDictionary<string, string> GetAll();
}