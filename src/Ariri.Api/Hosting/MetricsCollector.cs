using System.Diagnostics;
using System.Runtime;
using Ariri.Api.Hosting;
using Ariri.Sqlite;

namespace Ariri.Api.Hosting;

/// <summary>
/// Lightweight metrics: counters and latency snapshots. Deliberately never records Data, Sign or
/// Token values, and never changes the legacy response payload.
/// </summary>
public sealed class MetricsCollector
{
    private readonly StorageRuntime _runtime;
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    private readonly LatencyWindow _requests = new();

    public MetricsCollector(StorageRuntime runtime)
    {
        _runtime = runtime;
    }

    public void RecordRequest(double elapsedMs, bool failed) => _requests.Add(elapsedMs, failed);

    public object Snapshot()
    {
        var cache = _runtime.CacheMetrics;
        var writer = _runtime.Engine.Writer.Metrics;
        var readers = _runtime.Engine.Readers;

        return new
        {
            uptimeSeconds = (long)((Stopwatch.GetTimestamp() - _startedAt) / (double)Stopwatch.Frequency),
            process = new
            {
                workingSetBytes = Environment.WorkingSet,
                gcHeapBytes = GC.GetTotalMemory(false),
                gen0 = GC.CollectionCount(0),
                gen1 = GC.CollectionCount(1),
                gen2 = GC.CollectionCount(2),
                threadPoolThreads = ThreadPool.ThreadCount,
                threadPoolPending = ThreadPool.PendingWorkItemCount,
                timers = Timer.ActiveCount,
                serverGC = GCSettings.IsServerGC,
            },
            requests = _requests.Snapshot(),
            storage = new
            {
                databasePath = _runtime.DatabasePath,
                readerConnections = readers.Count,
                walBytes = WalSize(),
                writerQueueDepth = writer.QueueDepth,
                writerQueueBytes = writer.QueueBytes,
                writerBatches = writer.CommittedBatches,
                writerFailedBatches = writer.FailedBatches,
                writerItems = writer.CommittedItems,
                writerLastBatchCount = writer.LastBatchCount,
                writerLastBatchBytes = writer.LastBatchBytes,
                writerLastCommitMs = writer.LastCommitLatencyMs,
                writerMaxCommitMs = writer.MaxCommitLatencyMs,
                writerStopped = writer.Stopped,
                writerLastError = writer.LastFatalError,
            },
            cache = new
            {
                enabled = cache.Enabled,
                entries = cache.EntryCount,
                estimatedBytes = cache.EstimatedBytes,
                hits = cache.Hits,
                misses = cache.Misses,
                expired = cache.Expired,
                evictions = cache.Evictions,
                refusedInserts = cache.RefusedInserts,
                staleFillDiscards = cache.StaleFillDiscards,
                singleFlightJoins = cache.SingleFlightJoins,
                singleFlightOverflow = cache.SingleFlightOverflow,
                negativeHits = cache.NegativeHits,
                inFlightKeys = cache.InFlightKeys,
                clears = cache.Clears,
            },
        };
    }

    private long WalSize()
    {
        try
        {
            var wal = _runtime.DatabasePath + "-wal";
            return File.Exists(wal) ? new FileInfo(wal).Length : 0;
        }
        catch (IOException)
        {
            return -1;
        }
    }
}

/// <summary>Fixed-size latency window (ring buffer) for P50/P95/P99 without unbounded memory.</summary>
public sealed class LatencyWindow
{
    private readonly long[] _samples;
    private readonly Lock _gate = new();
    private int _index;
    private int _filled;
    private long _total;
    private long _failures;

    public LatencyWindow(int capacity = 4096)
    {
        _samples = new long[capacity];
    }

    public void Add(double elapsedMs, bool failed)
    {
        lock (_gate)
        {
            _samples[_index] = (long)(elapsedMs * 1000);
            _index++;
            if (_index == _samples.Length)
            {
                _index = 0;
            }

            if (_filled < _samples.Length)
            {
                _filled++;
            }

            _total++;
            if (failed)
            {
                _failures++;
            }
        }
    }

    public object Snapshot()
    {
        long[] copy;
        long total;
        long failures;
        lock (_gate)
        {
            copy = _samples[.._filled];
            total = _total;
            failures = _failures;
        }

        if (copy.Length == 0)
        {
            return new { total, failures, p50Ms = 0d, p95Ms = 0d, p99Ms = 0d };
        }

        Array.Sort(copy);
        double Percentile(double p)
        {
            var idx = (int)Math.Min(copy.Length - 1, Math.Ceiling(p * copy.Length) - 1);
            return copy[Math.Max(0, idx)] / 1000.0;
        }

        return new
        {
            total,
            failures,
            p50Ms = Percentile(0.50),
            p95Ms = Percentile(0.95),
            p99Ms = Percentile(0.99),
        };
    }
}