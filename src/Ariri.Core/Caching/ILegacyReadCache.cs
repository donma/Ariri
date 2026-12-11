using Ariri.Core.Keys;
using Ariri.Core.Model;

namespace Ariri.Core.Caching;

/// <summary>
/// Read-through view used by the legacy query endpoints. Implementations must report cache state
/// honestly: a cache miss is never reported as a hit, and with L1 disabled the state is always a miss
/// (spec 2.3 / 6.2).
/// </summary>
public interface ILegacyReadCache
{
    /// <summary>Number of live positive entries, surfaced by GET /api/Op and GET /api/Qu.</summary>
    int Count { get; }

    /// <summary>True only when a live, positive value is currently cached.</summary>
    ValueTask<bool> IsCachedAsync(ValueKey key, CancellationToken cancellationToken);

    /// <summary>Cache-first read; falls back to the authoritative store on miss.</summary>
    ValueTask<DataRecord?> GetCachedAsync(ValueKey key, CancellationToken cancellationToken);

    /// <summary>ClearPool: atomically discards every entry and invalidates in-flight fills.</summary>
    ValueTask ClearAsync(CancellationToken cancellationToken);
}
