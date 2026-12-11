namespace Ariri.Core.Keys;

/// <summary>
/// Immutable logical key for the KV store. Equality is ordinal (StringComparer.Ordinal semantics)
/// and the key is never built by concatenating strings: the legacy "table|group|id" pool key is
/// only reproduced for diagnostics, never for identity.
/// </summary>
public readonly record struct ValueKey(string Table, string Group, string Id)
{
    /// <summary>Total character count of all key parts. Used by conservative size accounting.</summary>
    public int TotalChars => (Table?.Length ?? 0) + (Group?.Length ?? 0) + (Id?.Length ?? 0);

    /// <summary>Stable, process independent FNV-1a hash. Not used for equality, only striping.</summary>
    public ulong StableHash()
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        hash = Mix(hash, 0x1F);
        foreach (var c in Table ?? string.Empty) hash = (hash ^ c) * prime;
        hash = Mix(hash, 0x1E);
        foreach (var c in Group ?? string.Empty) hash = (hash ^ c) * prime;
        hash = Mix(hash, 0x1D);
        foreach (var c in Id ?? string.Empty) hash = (hash ^ c) * prime;
        return hash ^ (hash >> 32);

        static ulong Mix(ulong h, int separator) => (h ^ (uint)separator) * 1099511628211UL;
    }

    /// <summary>Diagnostics only (mirrors the legacy pool key shape). Do not use for identity.</summary>
    public override string ToString() => $"{Table}|{Group}|{Id}";
}
