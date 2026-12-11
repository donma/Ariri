using System.Collections.Concurrent;
using System.Diagnostics;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Core.Storage;

namespace Ariri.Core.Caching;

/// <summary>
/// Bounded L1 value cache with striped locks, per-stripe generations and single-flight loads.
///
/// Consistency model (spec 6.1):
///   * every mutation of a stripe's entries happens while that stripe is locked;
///   * a reader captures the stripe generation under the lock before touching storage and validates
///     it again under the lock before installing the value, so a fill produced from a snapshot older
///     than a concurrent commit is discarded instead of overwriting the newer value;
///   * the writer locks all affected stripes (ascending stripe index) before the SQLite COMMIT and
///     publishes new values / invalidations before releasing them;
///   * ClearPool increments the generation of every stripe in ascending order, so old in-flight fills
///     can never land in the new generation.
///
/// Threading rule: no public member of this class ever blocks a thread while waiting for a stripe.
/// Request-path members acquire the gate asynchronously; only the writer lease (which runs on the
/// dedicated writer thread) blocks, and that is intentional.
/// </summary>
public sealed class L1Cache : IWriteObserver, ICacheInspector, IDisposable
{
    private static readonly IEqualityComparer<ValueKey> KeyComparer = EqualityComparer<ValueKey>.Default;

    private readonly CacheOptions _options;
    private readonly Stripe[] _stripes;
    private readonly ConcurrentDictionary<ValueKey, long> _negative;
    private readonly CacheStatistics _stats = new();
    private readonly Timer _sweeper;

    private long _bytes;
    private long _entries;
    private long _inflightEntries;
    private long _inflightBytes;
    private long _evictCursor;
    private int _disposed;

    public L1Cache(CacheOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();

        _stripes = new Stripe[options.Stripes];
        for (var i = 0; i < _stripes.Length; i++)
        {
            _stripes[i] = new Stripe();
        }

        _negative = new ConcurrentDictionary<ValueKey, long>(KeyComparer);
        _sweeper = new Timer(
            static state => ((L1Cache)state!).SweepExpired(),
            this,
            TimeSpan.FromSeconds(options.SweepIntervalSeconds),
            TimeSpan.FromSeconds(options.SweepIntervalSeconds));
    }

    public CacheOptions Options => _options;

    public bool Enabled => _options.Enabled;

    /// <summary>Legacy pool count semantics: number of live positive entries. Lock free.</summary>
    public int Count => (int)Interlocked.Read(ref _entries);

    public long EstimatedBytes => Interlocked.Read(ref _bytes);

    // ---------------------------------------------------------------- control plane inspection

    /// <summary>
    /// Pages through cached entries. Only the stripe being scanned is locked, and only briefly, so a
    /// large cache cannot stall request traffic. Pages in stripe order for stable paging.
    /// </summary>
    public (IReadOnlyList<CacheEntryView> Entries, int Scanned) List(int skip, int take, string? tableFilter)
    {
        take = Math.Clamp(take, 1, 200);
        skip = Math.Max(0, skip);

        var result = new List<CacheEntryView>(take);
        var seen = 0;
        var scanned = 0;
        var now = Stopwatch.GetTimestamp();
        var ttlMs = _options.SlidingExpirationSeconds * 1000L;

        for (var i = 0; i < _stripes.Length; i++)
        {
            var stripe = _stripes[i];

            // Non-blocking: a busy stripe is skipped, so the control plane never contends with reads.
            if (!stripe.Gate.Wait(0))
            {
                continue;
            }

            try
            {
                foreach (var pair in stripe.Map)
                {
                    scanned++;

                    if (tableFilter is not null
                        && !string.Equals(pair.Key.Table, tableFilter, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (seen++ < skip)
                    {
                        continue;
                    }

                    if (result.Count >= take)
                    {
                        return (result, scanned);
                    }

                    var ageMs = StopwatchClock.Milliseconds(pair.Value.LastAccessTicks, now);
                    result.Add(new CacheEntryView(
                        pair.Key.Table,
                        pair.Key.Group,
                        pair.Key.Id,
                        pair.Value.Value.Data.Length,
                        pair.Value.Cost,
                        ageMs / 1000,
                        Math.Max(0, (ttlMs - ageMs) / 1000)));
                }
            }
            finally
            {
                stripe.Gate.Release();
            }
        }

        return (result, scanned);
    }

    public ValueTask<bool> ContainsAsync(ValueKey key, CancellationToken cancellationToken) =>
        IsCachedAsync(key, cancellationToken);

    /// <summary>
    /// Removes one entry. This only drops the mirror; readers reload from SQLite on the next request, so
    /// invalidation can never fabricate or resurrect data.
    /// </summary>
    public async ValueTask<bool> InvalidateAsync(ValueKey key, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return false;
        }

        var stripe = StripeFor(key);
        await stripe.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!stripe.Map.TryGetValue(key, out var entry))
            {
                return false;
            }

            RemoveLocked(stripe, key, entry);
            // Bump the generation so an in-flight fill from before this invalidation is discarded.
            stripe.Generation++;
            RemoveNegative(key);
            return true;
        }
        finally
        {
            stripe.Gate.Release();
        }
    }

    /// <summary>Removes every entry for one table, bumping each touched stripe's generation.</summary>
    public async ValueTask<int> InvalidateTableAsync(string table, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return 0;
        }

        var removed = 0;

        // Ascending stripe order, the same order the writer uses, so this cannot deadlock against it.
        for (var i = 0; i < _stripes.Length; i++)
        {
            var stripe = _stripes[i];
            await stripe.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                List<ValueKey>? victims = null;
                foreach (var pair in stripe.Map)
                {
                    if (string.Equals(pair.Key.Table, table, StringComparison.Ordinal))
                    {
                        (victims ??= new List<ValueKey>(4)).Add(pair.Key);
                    }
                }

                if (victims is null)
                {
                    continue;
                }

                foreach (var key in victims)
                {
                    if (stripe.Map.TryGetValue(key, out var entry))
                    {
                        RemoveLocked(stripe, key, entry);
                        removed++;
                    }
                }

                stripe.Generation++;
            }
            finally
            {
                stripe.Gate.Release();
            }
        }

        return removed;
    }

    /// <summary>
    /// True only for a live positive entry. Negative entries never report a hit. Asynchronous because
    /// the stripe gate must never be waited on synchronously from the request path.
    /// </summary>
    public async ValueTask<bool> IsCachedAsync(ValueKey key, CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return false;
        }

        var stripe = StripeFor(key);
        var now = Stopwatch.GetTimestamp();

        await stripe.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!stripe.Map.TryGetValue(key, out var entry))
            {
                return false;
            }

            if (IsExpired(entry, now))
            {
                RemoveLocked(stripe, key, entry);
                Interlocked.Increment(ref _stats.Expired);
                return false;
            }

            return true;
        }
        finally
        {
            stripe.Gate.Release();
        }
    }

    /// <summary>
    /// Read-through lookup. The loader runs at most once per key for a stable generation, always
    /// outside the stripe lock. Loader exceptions are never cached.
    /// </summary>
    public async ValueTask<DataRecord?> GetOrLoadAsync(
        ValueKey key,
        Func<ValueKey, CancellationToken, ValueTask<DataRecord?>> loader,
        CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return await loader(key, cancellationToken).ConfigureAwait(false);
        }

        var stripe = StripeFor(key);
        TaskCompletionSource<DataRecord?>? leader = null;
        TaskCompletionSource<DataRecord?>? follower = null;
        var generation = 0L;
        var now = Stopwatch.GetTimestamp();

        await stripe.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            generation = stripe.Generation;

            if (stripe.Map.TryGetValue(key, out var entry))
            {
                if (!IsExpired(entry, now))
                {
                    entry.LastAccessTicks = now;
                    Interlocked.Increment(ref _stats.Hits);
                    return entry.Value;
                }

                RemoveLocked(stripe, key, entry);
                Interlocked.Increment(ref _stats.Expired);
            }

            if (TryNegativeHit(key, now))
            {
                Interlocked.Increment(ref _stats.NegativeHits);
                return null;
            }

            if (stripe.InFlight.TryGetValue(key, out var existing) && existing.Generation == generation)
            {
                follower = existing.Completion;
                Interlocked.Increment(ref _stats.SingleFlightJoins);
            }
            else
            {
                var tcs = new TaskCompletionSource<DataRecord?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var reserve = EstimateCost(key, null);
                if (Interlocked.Read(ref _inflightEntries) >= _options.MaxInFlightKeys
                    || Interlocked.Read(ref _inflightBytes) + reserve > _options.MaxInFlightBytes)
                {
                    // Budget exhausted: load without joining the map, so the map stays bounded.
                    Interlocked.Increment(ref _stats.SingleFlightOverflow);
                }
                else
                {
                    stripe.InFlight[key] = new InFlight(tcs, generation, reserve);
                    Interlocked.Increment(ref _inflightEntries);
                    Interlocked.Add(ref _inflightBytes, reserve);
                    leader = tcs;
                }
            }
        }
        finally
        {
            stripe.Gate.Release();
        }

        if (follower is not null)
        {
            return await follower.Task.ConfigureAwait(false);
        }

        if (leader is null)
        {
            Interlocked.Increment(ref _stats.Misses);
            return await loader(key, cancellationToken).ConfigureAwait(false);
        }

        Interlocked.Increment(ref _stats.Misses);
        DataRecord? value;
        try
        {
            value = await loader(key, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await CompleteLeaderAsync(stripe, key, generation, null, ex).ConfigureAwait(false);
            leader.TrySetException(ex);
            throw;
        }

        await CompleteLeaderAsync(stripe, key, generation, value, null).ConfigureAwait(false);
        leader.TrySetResult(value);
        return value;
    }

    private async ValueTask CompleteLeaderAsync(Stripe stripe, ValueKey key, long generation, DataRecord? value, Exception? error)
    {
        await stripe.Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (stripe.InFlight.TryGetValue(key, out var inflight))
            {
                stripe.InFlight.Remove(key);
                Interlocked.Decrement(ref _inflightEntries);
                Interlocked.Add(ref _inflightBytes, -inflight.ReservedBytes);
            }

            if (error is null)
            {
                if (stripe.Generation != generation)
                {
                    Interlocked.Increment(ref _stats.StaleFillDiscards);
                }
                else if (value is null)
                {
                    SetNegative(key);
                    if (stripe.Map.TryGetValue(key, out var stale))
                    {
                        RemoveLocked(stripe, key, stale);
                    }
                }
                else
                {
                    var cost = EstimateCost(key, value);
                    if (cost > _options.MaxEntryBytes)
                    {
                        if (stripe.Map.TryGetValue(key, out var tooLarge))
                        {
                            RemoveLocked(stripe, key, tooLarge);
                        }

                        Interlocked.Increment(ref _stats.RefusedInserts);
                    }
                    else
                    {
                        InsertLocked(stripe, key, value, cost);
                    }
                }
            }
            else if (stripe.Map.TryGetValue(key, out var existing))
            {
                // A failed refresh must not leave a possibly stale value behind.
                RemoveLocked(stripe, key, existing);
            }
        }
        finally
        {
            stripe.Gate.Release();
        }

        MaybeEvict();
    }

    /// <summary>ClearPool: bumps every stripe generation and empties the cache in ascending order.</summary>
    public async ValueTask ClearAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < _stripes.Length; i++)
        {
            var stripe = _stripes[i];
            await stripe.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                stripe.Map.Clear();
                stripe.Generation++;
            }
            finally
            {
                stripe.Gate.Release();
            }
        }

        _negative.Clear();
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _entries, 0);
        Interlocked.Increment(ref _stats.Clears);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _sweeper.Dispose();
    }

    // ---------------------------------------------------------------- write observer (writer thread)

    /// <summary>
    /// Acquires every affected stripe in ascending order. Called only from the dedicated writer
    /// thread, so the blocking Wait() here cannot starve the thread pool.
    /// </summary>
    public IWriteLease Lock(IReadOnlyList<ValueKey> keys)
    {
        if (keys.Count == 0 || !_options.Enabled)
        {
            return NullLease.Instance;
        }

        var indexes = new int[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            indexes[i] = StripeIndex(keys[i]);
        }

        Array.Sort(indexes);

        var acquired = new List<Stripe>(Math.Min(indexes.Length, 64));
        var lastIndex = -1;
        foreach (var index in indexes)
        {
            if (index == lastIndex)
            {
                continue;
            }

            lastIndex = index;
            var stripe = _stripes[index];
            stripe.Gate.Wait();
            acquired.Add(stripe);
        }

        return new Lease(this, acquired);
    }

    private sealed class Lease : IWriteLease
    {
        private readonly L1Cache _owner;
        private readonly List<Stripe> _stripes;
        private bool _disposed;

        public Lease(L1Cache owner, List<Stripe> stripes)
        {
            _owner = owner;
            _stripes = stripes;
        }

        public void Committed(IReadOnlyList<WriteCommit> commits)
        {
            foreach (var stripe in _stripes)
            {
                stripe.Generation++;
            }

            var now = Stopwatch.GetTimestamp();
            foreach (var commit in commits)
            {
                var stripe = _owner.StripeFor(commit.Key);
                if (commit.Value is null)
                {
                    if (stripe.Map.TryGetValue(commit.Key, out var existing))
                    {
                        _owner.RemoveLocked(stripe, commit.Key, existing);
                    }

                    _owner.RemoveNegative(commit.Key);
                    continue;
                }

                var cost = _owner.EstimateCost(commit.Key, commit.Value);
                if (cost > _owner._options.MaxEntryBytes)
                {
                    if (stripe.Map.TryGetValue(commit.Key, out var tooLarge))
                    {
                        _owner.RemoveLocked(stripe, commit.Key, tooLarge);
                    }

                    Interlocked.Increment(ref _owner._stats.RefusedInserts);
                }
                else if (_owner.InterlockedReadBytes() + cost > _owner._options.MaxBytes)
                {
                    // Hard budget: never exceed MaxBytes, even for freshly committed values. The
                    // database stays authoritative and the next read reloads from SQLite (spec 6:
                    // refuse to cache rather than refuse to read).
                    if (stripe.Map.TryGetValue(commit.Key, out var existing))
                    {
                        _owner.RemoveLocked(stripe, commit.Key, existing);
                    }

                    Interlocked.Increment(ref _owner._stats.RefusedInserts);
                }
                else
                {
                    _owner.InsertLocked(stripe, commit.Key, commit.Value, cost, now);
                }

                _owner.RemoveNegative(commit.Key);
            }

            // The writer thread is allowed to block: bring the cache back under the low watermark
            // before releasing the stripes, so the request path never pays for our overflow.
            _owner.EvictToLowWatermark();
        }

        public void Failed(IReadOnlyList<ValueKey> keys)
        {
            // A failed batch must not leave an optimistic value behind.
            foreach (var stripe in _stripes)
            {
                stripe.Generation++;
            }

            foreach (var key in keys)
            {
                var stripe = _owner.StripeFor(key);
                if (stripe.Map.TryGetValue(key, out var existing))
                {
                    _owner.RemoveLocked(stripe, key, existing);
                }

                _owner.RemoveNegative(key);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (var i = _stripes.Count - 1; i >= 0; i--)
            {
                _stripes[i].Gate.Release();
            }
        }
    }

    private sealed class NullLease : IWriteLease
    {
        public static readonly NullLease Instance = new();

        public void Committed(IReadOnlyList<WriteCommit> commits)
        {
        }

        public void Failed(IReadOnlyList<ValueKey> keys)
        {
        }

        public void Dispose()
        {
        }
    }

    // ---------------------------------------------------------------- internals

    private void InsertLocked(Stripe stripe, ValueKey key, DataRecord value, int cost, long? accessTicks = null)
    {
        if (stripe.Map.TryGetValue(key, out var existing))
        {
            stripe.Map.Remove(key);
            Interlocked.Add(ref _bytes, -existing.Cost);
            Interlocked.Decrement(ref _entries);
        }

        stripe.Map[key] = new Entry(value, cost, accessTicks ?? Stopwatch.GetTimestamp());
        Interlocked.Add(ref _bytes, cost);
        Interlocked.Increment(ref _entries);
    }

    private void RemoveLocked(Stripe stripe, ValueKey key, Entry entry)
    {
        if (stripe.Map.Remove(key))
        {
            Interlocked.Add(ref _bytes, -entry.Cost);
            Interlocked.Decrement(ref _entries);
        }
    }

    private bool IsExpired(Entry entry, long now) =>
        StopwatchClock.Milliseconds(entry.LastAccessTicks, now) > _options.SlidingExpirationSeconds * 1000L;

    private Stripe StripeFor(in ValueKey key) => _stripes[StripeIndex(key)];

    private int StripeIndex(in ValueKey key) => (int)(key.StableHash() & (ulong)(_stripes.Length - 1));

    /// <summary>Conservative size estimate in bytes (UTF-16 chars + object/dictionary overhead).</summary>
    private int EstimateCost(in ValueKey key, DataRecord? value)
    {
        const int objectOverhead = 256;
        var chars = key.TotalChars + (value?.TotalChars ?? 0);
        return objectOverhead + (chars * 2);
    }

    private void SetNegative(in ValueKey key)
    {
        if (_options.NegativeCacheSeconds <= 0)
        {
            return;
        }

        if (_negative.Count >= _options.NegativeCacheMaxEntries)
        {
            SweepNegative();
            if (_negative.Count >= _options.NegativeCacheMaxEntries)
            {
                _negative.Clear();
            }
        }

        _negative[key] = Stopwatch.GetTimestamp() + (_options.NegativeCacheSeconds * (long)Stopwatch.Frequency);
    }

    private bool TryNegativeHit(in ValueKey key, long now)
    {
        if (_options.NegativeCacheSeconds <= 0)
        {
            return false;
        }

        if (!_negative.TryGetValue(key, out var expiry))
        {
            return false;
        }

        if (now >= expiry)
        {
            _negative.TryRemove(key, out _);
            return false;
        }

        return true;
    }

    private void RemoveNegative(in ValueKey key)
    {
        if (_options.NegativeCacheSeconds > 0)
        {
            _negative.TryRemove(key, out _);
        }
    }

    private void SweepNegative()
    {
        if (_options.NegativeCacheSeconds <= 0)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        foreach (var pair in _negative)
        {
            if (now >= pair.Value)
            {
                _negative.TryRemove(pair.Key, out _);
            }
        }
    }

    private void SweepExpired()
    {
        if (!_options.Enabled || Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var ttlMs = _options.SlidingExpirationSeconds * 1000L;
        var budget = _options.EvictionBatchEntries * 4;

        for (var i = 0; i < _stripes.Length && budget > 0; i++)
        {
            var stripe = _stripes[i];

            // Never block the timer callback: skip a busy stripe and revisit on the next sweep.
            if (!stripe.Gate.Wait(0))
            {
                continue;
            }

            try
            {
                List<ValueKey>? expired = null;
                foreach (var pair in stripe.Map)
                {
                    if (budget-- <= 0)
                    {
                        break;
                    }

                    if (StopwatchClock.Milliseconds(pair.Value.LastAccessTicks, now) > ttlMs)
                    {
                        (expired ??= new List<ValueKey>(4)).Add(pair.Key);
                    }
                }

                if (expired is null)
                {
                    continue;
                }

                foreach (var key in expired)
                {
                    if (stripe.Map.TryGetValue(key, out var entry))
                    {
                        RemoveLocked(stripe, key, entry);
                        Interlocked.Increment(ref _stats.Expired);
                    }
                }
            }
            finally
            {
                stripe.Gate.Release();
            }
        }

        SweepNegative();
    }

    internal long InterlockedReadBytes() => Interlocked.Read(ref _bytes);

    internal void EvictToLowWatermark()
    {
        if (!_options.Enabled || Interlocked.Read(ref _bytes) <= _options.LowWatermarkBytes)
        {
            return;
        }

        var scans = 0;
        var removed = 0;
        var cursor = Interlocked.Increment(ref _evictCursor);

        while (Interlocked.Read(ref _bytes) > _options.LowWatermarkBytes
               && scans < _options.EvictionScanStripes * 4
               && removed < _options.EvictionBatchEntries * 4)
        {
            scans++;
            var stripe = _stripes[(int)(((ulong)cursor + (ulong)scans) & (ulong)(_stripes.Length - 1))];
            if (!stripe.Gate.Wait(0))
            {
                continue;
            }

            try
            {
                var now = Stopwatch.GetTimestamp();

                List<ValueKey>? expired = null;
                foreach (var pair in stripe.Map)
                {
                    if (IsExpired(pair.Value, now))
                    {
                        (expired ??= new List<ValueKey>(4)).Add(pair.Key);
                    }
                }

                if (expired is not null)
                {
                    foreach (var key in expired)
                    {
                        if (stripe.Map.TryGetValue(key, out var entry))
                        {
                            RemoveLocked(stripe, key, entry);
                            Interlocked.Increment(ref _stats.Evictions);
                            removed++;
                        }
                    }

                    continue;
                }

                ValueKey? oldestKey = null;
                var oldestTicks = long.MaxValue;
                foreach (var pair in stripe.Map)
                {
                    if (pair.Value.LastAccessTicks < oldestTicks)
                    {
                        oldestTicks = pair.Value.LastAccessTicks;
                        oldestKey = pair.Key;
                    }
                }

                if (oldestKey is { } victim && stripe.Map.TryGetValue(victim, out var victimEntry))
                {
                    RemoveLocked(stripe, victim, victimEntry);
                    Interlocked.Increment(ref _stats.Evictions);
                    removed++;
                }
            }
            finally
            {
                stripe.Gate.Release();
            }
        }
    }

    private void MaybeEvict()
    {
        if (!_options.Enabled || Interlocked.Read(ref _bytes) <= _options.HighWatermarkBytes)
        {
            return;
        }

        var scans = 0;
        var removed = 0;
        var cursor = Interlocked.Increment(ref _evictCursor);

        while (Interlocked.Read(ref _bytes) > _options.LowWatermarkBytes
               && scans < _options.EvictionScanStripes
               && removed < _options.EvictionBatchEntries)
        {
            scans++;
            var stripe = _stripes[(int)(((ulong)cursor + (ulong)scans) & (ulong)(_stripes.Length - 1))];

            // Bounded, non-blocking: a busy stripe is skipped rather than awaited.
            if (!stripe.Gate.Wait(0))
            {
                continue;
            }

            try
            {
                var now = Stopwatch.GetTimestamp();

                List<ValueKey>? expired = null;
                foreach (var pair in stripe.Map)
                {
                    if (IsExpired(pair.Value, now))
                    {
                        (expired ??= new List<ValueKey>(4)).Add(pair.Key);
                    }
                }

                if (expired is not null)
                {
                    foreach (var key in expired)
                    {
                        if (stripe.Map.TryGetValue(key, out var entry))
                        {
                            RemoveLocked(stripe, key, entry);
                            Interlocked.Increment(ref _stats.Evictions);
                            removed++;
                        }
                    }

                    continue;
                }

                ValueKey? oldestKey = null;
                var oldestTicks = long.MaxValue;
                var inspected = 0;
                foreach (var pair in stripe.Map)
                {
                    if (pair.Value.LastAccessTicks < oldestTicks)
                    {
                        oldestTicks = pair.Value.LastAccessTicks;
                        oldestKey = pair.Key;
                    }

                    if (++inspected >= _options.EvictionBatchEntries)
                    {
                        break;
                    }
                }

                if (oldestKey is { } victim && stripe.Map.TryGetValue(victim, out var victimEntry))
                {
                    RemoveLocked(stripe, victim, victimEntry);
                    Interlocked.Increment(ref _stats.Evictions);
                    removed++;
                }
            }
            finally
            {
                stripe.Gate.Release();
            }
        }
    }

    public CacheMetricsSnapshot Snapshot() => new(
        Enabled: _options.Enabled,
        EntryCount: Interlocked.Read(ref _entries),
        EstimatedBytes: Interlocked.Read(ref _bytes),
        Hits: Interlocked.Read(ref _stats.Hits),
        Misses: Interlocked.Read(ref _stats.Misses),
        Expired: Interlocked.Read(ref _stats.Expired),
        Evictions: Interlocked.Read(ref _stats.Evictions),
        RefusedInserts: Interlocked.Read(ref _stats.RefusedInserts),
        StaleFillDiscards: Interlocked.Read(ref _stats.StaleFillDiscards),
        SingleFlightJoins: Interlocked.Read(ref _stats.SingleFlightJoins),
        SingleFlightOverflow: Interlocked.Read(ref _stats.SingleFlightOverflow),
        NegativeHits: Interlocked.Read(ref _stats.NegativeHits),
        InFlightKeys: Interlocked.Read(ref _inflightEntries),
        Clears: Interlocked.Read(ref _stats.Clears));

    private sealed class Stripe
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public readonly Dictionary<ValueKey, Entry> Map = new(KeyComparer);
        public readonly Dictionary<ValueKey, InFlight> InFlight = new(KeyComparer);
        public long Generation;
    }

    private sealed class Entry
    {
        public Entry(DataRecord value, int cost, long lastAccessTicks)
        {
            Value = value;
            Cost = cost;
            LastAccessTicks = lastAccessTicks;
        }

        public DataRecord Value { get; }

        public int Cost { get; }

        public long LastAccessTicks;
    }

    private readonly record struct InFlight(TaskCompletionSource<DataRecord?> Completion, long Generation, int ReservedBytes);
}

public readonly record struct CacheMetricsSnapshot(
    bool Enabled,
    long EntryCount,
    long EstimatedBytes,
    long Hits,
    long Misses,
    long Expired,
    long Evictions,
    long RefusedInserts,
    long StaleFillDiscards,
    long SingleFlightJoins,
    long SingleFlightOverflow,
    long NegativeHits,
    long InFlightKeys,
    long Clears);