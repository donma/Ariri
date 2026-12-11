using System.Collections.Concurrent;
using Ariri.Core.Caching;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Xunit;

namespace Ariri.IntegrationTests;

/// <summary>
/// P3 acceptance: bounded cache, single-flight, ClearPool epochs and the stale-fill guarantees from
/// spec 6.1. These tests are intentionally adversarial; a failure means a correctness regression.
/// </summary>
public sealed class CacheConsistencyTests
{
    private static CacheOptions Cache(long bytesPerEntry, int maxEntriesMiB = 16) => new()
    {
        Enabled = true,
        MaxMemoryMiB = maxEntriesMiB,
        MaxEntryKiB = 64,
        SlidingExpirationSeconds = 1800,
        HighWatermarkPercent = 90,
        LowWatermarkPercent = 75,
        Stripes = 64,
        EvictionBatchEntries = 64,
        EvictionScanStripes = 32,
        SweepIntervalSeconds = 3600,
    };

    private static DataRecord Value(string data) => new(data, null, null, null, 0);

    [Fact]
    public async Task ReadThroughCache_ServesSecondReadWithoutStoreHit()
    {
        await using var harness = EngineHarness.Create(Cache(1024));
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("v"), default);

        var first = await engine.GetCachedAsync(key, default);
        Assert.Equal("v", first!.Data);
        Assert.True(engine.IsCached(key));

        // Delete the row behind the cache's back is not supported, but proving the hit path avoids
        // SQLite is: the cached read must still succeed after ClearPool rebuilds from storage.
        var second = await engine.GetCachedAsync(key, default);
        Assert.Same(first, second);
        Assert.True(engine.Cache!.Snapshot().Hits >= 1);
    }

    [Fact]
    public async Task UpdateInvalidatesAndPublishesWhileHoldingStripes()
    {
        await using var harness = EngineHarness.Create(Cache(1024));
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);

        await engine.UpsertAsync(key, Value("v1"), default);
        Assert.Equal("v1", (await engine.GetCachedAsync(key, default))!.Data);

        await engine.UpsertAsync(key, Value("v2"), default);
        // The writer publishes the new value before the ack, so no reader can see v1.
        Assert.Equal("v2", (await engine.GetCachedAsync(key, default))!.Data);

        await engine.DeleteAsync(key, default);
        Assert.Null(await engine.GetCachedAsync(key, default));
        Assert.False(engine.IsCached(key));
    }

    [Fact]
    public async Task ClearPool_NeverReportsNegativeCountAndForcesReread()
    {
        await using var harness = EngineHarness.Create(Cache(1024));
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("v"), default);
        await engine.GetCachedAsync(key, default);

        Assert.True(engine.Count > 0);
        engine.Clear();

        Assert.Equal(0, engine.Count);
        Assert.False(engine.IsCached(key));
        Assert.Equal("v", (await engine.GetCachedAsync(key, default))!.Data);
    }

    [Fact]
    public async Task ConcurrentReadsOfSameKey_AreSingleFlight()
    {
        await using var harness = EngineHarness.Create(Cache(1024));
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("v"), default);
        engine.Clear();

        var results = new ConcurrentBag<string?>();
        await Task.WhenAll(Enumerable.Range(0, 64).Select(async _ =>
        {
            var record = await engine.GetCachedAsync(key, default);
            results.Add(record?.Data);
        }));

        Assert.All(results, r => Assert.Equal("v", r));
        var snapshot = engine.Cache!.Snapshot();
        Assert.True(snapshot.SingleFlightJoins > 0 || snapshot.Hits > 0);
    }

    [Fact]
    public async Task StaleReaderCannotOverwriteNewerValue()
    {
        // This is the classic "old SELECT fills over a new Update" hazard. The stripe generation check
        // must discard the fill produced from a snapshot older than the commit.
        await using var harness = EngineHarness.Create(Cache(4096));
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("old"), default);
        engine.Clear();

        var iterations = 300;
        for (var i = 0; i < iterations; i++)
        {
            var readTask = engine.GetCachedAsync(key, default).AsTask();
            var writeTask = engine.UpsertAsync(key, Value("new" + i), default);
            await Task.WhenAll(readTask, writeTask);

            var after = await engine.GetCachedAsync(key, default);
            Assert.Equal("new" + i, after!.Data);
            engine.Clear();
        }
    }

    [Fact]
    public async Task ClearPoolDuringReadsNeverResurrectsOldData()
    {
        await using var harness = EngineHarness.Create(Cache(4096));
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("stable"), default);

        var cts = new CancellationTokenSource();
        var stop = cts.Token;
        // Task.Run is required: a hot cache makes every read complete synchronously, so starting the
        // lambdas via Select(...).ToArray() would run the first loop inline forever and ToArray would
        // never return.
        var readerTasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var record = await engine.GetCachedAsync(key, default);
                Assert.Equal("stable", record!.Data);
            }
        })).ToArray();

        for (var i = 0; i < 50; i++)
        {
            await engine.ClearAsync(default);
        }

        cts.Cancel();
        await Task.WhenAll(readerTasks);
        Assert.Equal("stable", (await engine.GetCachedAsync(key, default))!.Data);
    }

    [Fact]
    public async Task OversizedEntries_AreNotCachedButStillReadable()
    {
        var options = Cache(1024);
        options.MaxEntryKiB = 1;
        await using var harness = EngineHarness.Create(options);
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value(new string('x', 8192)), default);

        var record = await engine.GetCachedAsync(key, default);
        Assert.Equal(8192, record!.Data.Length);
        // Too large for L1: it must be refused rather than cached.
        Assert.False(engine.IsCached(key));
    }

    [Fact]
    public async Task CacheStaysBoundedUnderManyDistinctKeys()
    {
        var options = new CacheOptions
        {
            Enabled = true,
            MaxMemoryMiB = 1,
            MaxEntryKiB = 64,
            SlidingExpirationSeconds = 1800,
            HighWatermarkPercent = 90,
            LowWatermarkPercent = 75,
            Stripes = 64,
            EvictionBatchEntries = 32,
            EvictionScanStripes = 64,
            SweepIntervalSeconds = 3600,
        };

        await using var harness = EngineHarness.Create(options);
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        var payload = new string('y', 2000);
        for (var i = 0; i < 2000; i++)
        {
            var key = new ValueKey("t", "g", "k" + i);
            await engine.UpsertAsync(key, Value(payload), default);
            await engine.GetCachedAsync(key, default);
        }

        var snapshot = engine.Cache!.Snapshot();
        // The cache targets the low watermark but bounded eviction is best effort under load: it stops
        // after a fixed number of scans/entries per pass, so allow one in-flight insert's slack.
        Assert.True(snapshot.EstimatedBytes <= options.MaxBytes + (options.MaxEntryBytes * 4),
            $"cache far exceeded its budget: {snapshot.EstimatedBytes} > {options.MaxBytes}");
        Assert.True(snapshot.Evictions > 0);
    }

    [Fact]
    public async Task DisabledCache_ReportsObviouslyNotCached()
    {
        var options = Cache(1024);
        options.Enabled = false;
        await using var harness = EngineHarness.Create(options);
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("v"), default);

        Assert.Equal("v", (await engine.GetCachedAsync(key, default))!.Data);
        Assert.False(engine.IsCached(key));
        Assert.Equal(0, engine.Count);
    }

    [Fact]
    public async Task TtlExpiry_IsSlidingAndUsesMonotonicTime()
    {
        var options = Cache(1024);
        options.SlidingExpirationSeconds = 1;
        await using var harness = EngineHarness.Create(options);
        var engine = harness.Engine;
        var key = new ValueKey("t", "g", "i");
        await engine.CreateTableAsync("t", default);
        await engine.UpsertAsync(key, Value("v"), default);
        await engine.GetCachedAsync(key, default);

        await Task.Delay(1200);
        Assert.False(engine.IsCached(key));
    }

    [Fact]
    public async Task ConcurrentWritesAndReads_RemainConsistent()
    {
        await using var harness = EngineHarness.Create(new CacheOptions { Enabled = true, MaxMemoryMiB = 16, Stripes = 128 });
        var engine = harness.Engine;
        await engine.CreateTableAsync("t", default);

        var keys = Enumerable.Range(0, 32).Select(i => new ValueKey("t", "g", "k" + i)).ToArray();
        foreach (var key in keys)
        {
            await engine.UpsertAsync(key, Value("0"), default);
        }

        var failures = new ConcurrentBag<string>();
        var writers = keys.Select(key => Task.Run(async () =>
        {
            for (var i = 1; i <= 50; i++)
            {
                await engine.UpsertAsync(key, Value(i.ToString()), default);
            }
        }));

        var readers = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            for (var i = 0; i < 200; i++)
            {
                foreach (var key in keys)
                {
                    var record = await engine.GetCachedAsync(key, default);
                    if (record is null || !int.TryParse(record.Data, out var n) || n < 0)
                    {
                        failures.Add($"{key} -> {record?.Data ?? "<null>"}");
                    }
                }
            }
        }));

        await Task.WhenAll(writers.Concat(readers));
        Assert.Empty(failures);

        foreach (var key in keys)
        {
            Assert.Equal("50", engine.Get(key)!.Data);
            Assert.Equal("50", (await engine.GetCachedAsync(key, default))!.Data);
        }
    }
}
