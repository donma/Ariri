using Ariri.Core.Keys;

namespace Ariri.Core.Caching;

/// <summary>Read-only view of one cached entry, for the control plane.</summary>
public sealed record CacheEntryView(
    string Table,
    string Group,
    string Id,
    int DataLength,
    int EstimatedBytes,
    long LastAccessAgeSeconds,
    long ExpiresInSeconds);

/// <summary>
/// Control-plane view of the L1 cache. Deliberately read-only plus single-key invalidation: the
/// mirror must never be writable independently of the database, or cache and storage could disagree.
/// </summary>
public interface ICacheInspector
{
    bool Enabled { get; }

    int Count { get; }

    long EstimatedBytes { get; }

    /// <summary>Page through cached entries without materialising the whole cache.</summary>
    (IReadOnlyList<CacheEntryView> Entries, int Scanned) List(int skip, int take, string? tableFilter);

    /// <summary>True when a live positive entry exists for the key.</summary>
    ValueTask<bool> ContainsAsync(ValueKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Invalidates one key. Returns true when an entry was removed. The next read reloads from SQLite,
    /// so this can never fabricate data.
    /// </summary>
    ValueTask<bool> InvalidateAsync(ValueKey key, CancellationToken cancellationToken);

    /// <summary>Invalidates every entry for one logical table. Returns the number removed.</summary>
    ValueTask<int> InvalidateTableAsync(string table, CancellationToken cancellationToken);

    CacheMetricsSnapshot Snapshot();
}
