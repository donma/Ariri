using System.Diagnostics;

namespace Ariri.Core.Caching;

/// <summary>Monotonic clock. Expiration must never depend on wall-clock adjustments.</summary>
public interface IMonotonicClock
{
    long Timestamp { get; }
}

public sealed class StopwatchClock : IMonotonicClock
{
    public static readonly StopwatchClock Instance = new();

    public long Timestamp => Stopwatch.GetTimestamp();

    public static long Milliseconds(long from, long to) =>
        (long)((to - from) * 1000.0 / Stopwatch.Frequency);
}

/// <summary>Counters surfaced through metrics. Never carries payload data.</summary>
public sealed class CacheStatistics
{
    public long Hits;
    public long Misses;
    public long Expired;
    public long Evictions;
    public long RefusedInserts;
    public long StaleFillDiscards;
    public long SingleFlightJoins;
    public long SingleFlightOverflow;
    public long NegativeHits;
    public long Clears;

    public long EstimateBytes;
    public long EntryCount;
}
