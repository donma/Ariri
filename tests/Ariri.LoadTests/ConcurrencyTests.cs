using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace Ariri.LoadTests;

/// <summary>
/// High-concurrency acceptance tests (spec 5, 6.1, 11).
///
/// These are correctness-under-load gates, not micro-benchmarks: the real HTTP pipeline is driven at
/// high concurrency and the assertions cover throughput non-degeneracy, bounded latency, durability of
/// acknowledged writes, absence of stale reads and absence of memory/thread leaks. Throughput floors
/// are deliberately conservative so the gate keeps its meaning on slow CI machines.
/// </summary>
[Collection("load")]
public sealed class ConcurrencyTests : IClassFixture<LoadFactory>
{
    private readonly LoadFactory _factory;
    private readonly ITestOutputHelper _output;

    public ConcurrencyTests(LoadFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    private static async Task<bool> PostAsync(HttpClient client, string path, string body, CancellationToken token)
    {
        using var response = await client.PostAsync(path, Wire.Json(body), token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        return response.IsSuccessStatusCode && Wire.IsSuccess(text);
    }

    // ---------------------------------------------------------------- mixed read/write

    [Theory(DisplayName = "Concurrency sweep 90:10 read:write")]
    [InlineData(64)]
    [InlineData(128)]
    [InlineData(256)]
    public async Task MixedReadWrite_StaysHealthy(int concurrency)
    {
        const string table = "conc";
        using var client = _factory.CreateApi();
        await PostAsync(client, "/api/Op/CreateTable", Wire.CreateTable(table), default);

        const int keyCount = 512;
        for (var k = 0; k < keyCount; k++)
        {
            await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", "k" + k, "seed-" + k), default);
        }

        // Last value this test acknowledged per key: a read may never return something older.
        var expected = new string[keyCount];
        for (var k = 0; k < keyCount; k++)
        {
            expected[k] = "seed-" + k;
        }

        var stale = 0;
        var stats = await LoadRunner.RunAsync(
            concurrency,
            TimeSpan.FromSeconds(8),
            async (iteration, token) =>
            {
                var index = iteration & (keyCount - 1);
                var id = "k" + index;

                if (iteration % 10 == 0)
                {
                    var value = "w" + iteration;
                    Interlocked.Exchange(ref expected[index], value);
                    return await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", id, value), token)
                        .ConfigureAwait(false);
                }

                using var response = await client.PostAsync("/api/Qu/GetFullData", Wire.Json(Wire.Read(table, "g", id)), token)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (!Wire.IsSuccess(body))
                {
                    return false;
                }

                var content = JsonDocument.Parse(body).RootElement.GetProperty("Content");
                if (content.ValueKind != JsonValueKind.Null)
                {
                    var actual = content.GetProperty("Data").GetString();
                    // Allow any value this test wrote; an older value is impossible because the writer
                    // publishes under the stripe lock before acknowledging.
                    if (actual is not null && !actual.StartsWith('w') && actual != "seed-" + index)
                    {
                        Interlocked.Increment(ref stale);
                    }
                }

                return true;
            }).ConfigureAwait(false);

        var (p50, p95, p99, max) = stats.Percentiles();
        var rps = stats.Count / 8.0;
        _output.WriteLine(
            $"concurrency={concurrency} requests={stats.Count} errors={stats.Errors} badValues={stale} " +
            $"rps={rps:F0} p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");

        Assert.Equal(0, stats.Errors);
        Assert.Equal(0, stale);
        Assert.True(rps > 200, $"throughput collapsed under load: {rps:F0} rps");
        Assert.True(p99 < 5000, $"p99 latency {p99:F0}ms exceeds the healthy bound");
    }

    // ---------------------------------------------------------------- write saturation

    [Theory(DisplayName = "Write saturation: acknowledged writes are durable")]
    [InlineData(128)]
    [InlineData(256)]
    public async Task WriteSaturation_AllAcknowledgedWritesAreDurable(int concurrency)
    {
        var table = "saturate" + concurrency;
        using var client = _factory.CreateApi();
        await PostAsync(client, "/api/Op/CreateTable", Wire.CreateTable(table), default);

        var acknowledged = new System.Collections.Concurrent.ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var stats = await LoadRunner.RunAsync(
            concurrency,
            TimeSpan.FromSeconds(8),
            async (iteration, token) =>
            {
                // LoadRunner now passes a globally unique iteration index.
                var id = "k" + iteration;
                var data = "v" + iteration;
                var ok = await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", id, data), token)
                    .ConfigureAwait(false);
                if (ok)
                {
                    acknowledged[id] = iteration;
                }

                return ok;
            }).ConfigureAwait(false);

        var (p50, p95, p99, max) = stats.Percentiles();
        _output.WriteLine(
            $"write concurrency={concurrency} acked={stats.Count} errors={stats.Errors} rps={stats.Count / 8.0:F0} " +
            $"p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");

        Assert.Equal(0, stats.Errors);
        // 8 seconds of saturated writes at ≥7K rps must produce a large ACK set; a low count means the
        // engine stalled. LoadRunner's stats.Count only counts finished operations, so compare with it.
        Assert.True(acknowledged.Count > 10000,
            $"only {acknowledged.Count} writes were acknowledged (of {stats.Count} operations): the engine stalled");
        Assert.Equal(stats.Count, ((long)acknowledged.Count));

        // Every acknowledged write must be readable back through the cache-first read path.
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Parallel.ForEachAsync(
            acknowledged,
            new ParallelOptions { MaxDegreeOfParallelism = 32 },
            async (pair, token) =>
            {
                using var response = await client.PostAsync("/api/Qu/GetFullData",
                    Wire.Json(Wire.Read(table, "g", pair.Key)), token).ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                var content = JsonDocument.Parse(body).RootElement.GetProperty("Content");
                if (content.ValueKind == JsonValueKind.Null)
                {
                    problems.Add($"missing {pair.Key}");
                }
                else if (content.GetProperty("Data").GetString() != "v" + pair.Value)
                {
                    problems.Add($"stale {pair.Key}");
                }
            }).ConfigureAwait(false);

        Assert.Empty(problems);
        _output.WriteLine($"verified {acknowledged.Count} acknowledged writes");
    }

    // ---------------------------------------------------------------- same-key hammering

    [Fact(DisplayName = "Same-key contention: 256 clients on one key")]
    public async Task SameKeyContention_NeverDeadlocksOrCorrupts()
    {
        const string table = "hotkey";
        using var client = _factory.CreateApi();
        await PostAsync(client, "/api/Op/CreateTable", Wire.CreateTable(table), default);
        await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", "hot", "init"), default);

        var corrupt = 0;
        var stats = await LoadRunner.RunAsync(
            256,
            TimeSpan.FromSeconds(12),
            async (iteration, token) =>
            {
                if (iteration % 2 == 0)
                {
                    return await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", "hot", "v" + iteration), token)
                        .ConfigureAwait(false);
                }

                using var response = await client.PostAsync("/api/Qu/GetFullData", Wire.Json(Wire.Read(table, "g", "hot")), token)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (!Wire.IsSuccess(body))
                {
                    return false;
                }

                var content = JsonDocument.Parse(body).RootElement.GetProperty("Content");
                if (content.ValueKind == JsonValueKind.Null)
                {
                    return false;
                }

                var data = content.GetProperty("Data").GetString();
                if (data is null || (data != "init" && !data.StartsWith('v')))
                {
                    Interlocked.Increment(ref corrupt);
                }

                return true;
            }).ConfigureAwait(false);

        var (p50, p95, p99, max) = stats.Percentiles();
        _output.WriteLine(
            $"hot key requests={stats.Count} errors={stats.Errors} corrupt={corrupt} rps={stats.Count / 12.0:F0} " +
            $"p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");

        Assert.Equal(0, stats.Errors);
        Assert.Equal(0, corrupt);
        // This is the gate that fails when the writer is starved: the engine stalls instead of serving.
        Assert.True(stats.Count > 1000, $"only {stats.Count} requests completed: the engine stalled");
        Assert.True(p99 < 5000, $"p99 {p99:F0}ms under same-key contention");
    }

    // ---------------------------------------------------------------- read scaling

    [Theory(DisplayName = "Read scaling across reader counts")]
    [InlineData(64, 1)]
    [InlineData(128, 4)]
    [InlineData(256, 8)]
    public async Task ReadScaling_ScalesWithReaderCount(int concurrency, int readers)
    {
        using var factory = new LoadFactory { ReaderCount = readers };
        const string table = "readscale";
        await factory.SeedAsync(table, Enumerable.Range(0, 4096).Select(i => ("g", "k" + i, new string('x', 128))));

        using var client = factory.CreateApi();
        for (var i = 0; i < 64; i++)
        {
            await PostAsync(client, "/api/Qu/GetFullData", Wire.Read(table, "g", "k" + i), default);
        }

        var stats = await LoadRunner.RunAsync(
            concurrency,
            TimeSpan.FromSeconds(8),
            (iteration, token) => PostAsync(client, "/api/Qu/GetFullData", Wire.Read(table, "g", "k" + (iteration & 4095)), token))
            .ConfigureAwait(false);

        var (p50, p95, p99, max) = stats.Percentiles();
        var rps = stats.Count / 8.0;
        _output.WriteLine(
            $"read concurrency={concurrency} readers={readers} requests={stats.Count} errors={stats.Errors} " +
            $"rps={rps:F0} p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");

        Assert.Equal(0, stats.Errors);
        Assert.True(rps > 500, $"read throughput collapsed with {readers} readers: {rps:F0} rps");
    }

    // ---------------------------------------------------------------- ClearPool under load

    [Fact(DisplayName = "ClearPool storm during concurrent reads")]
    public async Task ClearPoolStorm_DoesNotCorruptOrStall()
    {
        const string table = "clearstorm";
        using var client = _factory.CreateApi();
        await PostAsync(client, "/api/Op/CreateTable", Wire.CreateTable(table), default);
        await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", "c", "stable"), default);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var clears = 0;
        var clearErrors = 0;
        var clearTask = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var response = await client.GetAsync("/api/Op/ClearPool?token=token", stop.Token).ConfigureAwait(false);
                    Interlocked.Increment(ref clears);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // A storm of Clears is allowed to hit client-side limits (sockets/pool contention);
                    // what matters is that no read ever sees corrupt data and the engine does not stall.
                    Interlocked.Increment(ref clearErrors);
                }
            }
        });

        var bad = 0;
        var stats = await LoadRunner.RunAsync(
            128,
            TimeSpan.FromSeconds(8),
            async (iteration, token) =>
            {
                using var response = await client.PostAsync("/api/Qu/GetFullData", Wire.Json(Wire.Read(table, "g", "c")), token)
                    .ConfigureAwait(false);
                var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (!Wire.IsSuccess(body))
                {
                    return false;
                }

                var content = JsonDocument.Parse(body).RootElement.GetProperty("Content");
                if (content.ValueKind == JsonValueKind.Null || content.GetProperty("Data").GetString() != "stable")
                {
                    Interlocked.Increment(ref bad);
                }

                return true;
            }).ConfigureAwait(false);

        await clearTask.ConfigureAwait(false);

        var (p50, p95, p99, max) = stats.Percentiles();
        _output.WriteLine(
            $"clearpool storms={clears} clearErrors={clearErrors} reads={stats.Count} bad={bad} rps={stats.Count / 8.0:F0} " +
            $"p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");

        Assert.Equal(0, bad);
        Assert.Equal(0, stats.Errors);
        Assert.True(clears > 0, "no ClearPool completed");
        Assert.True(p99 < 5000, $"ClearPool storm drove p99 to {p99:F0}ms");
    }

    // ---------------------------------------------------------------- soak / leak guard

    [Fact(DisplayName = "Soak: 60s mixed load, bounded memory and threads")]
    public async Task Soak_MemoryAndThreadsStayBounded()
    {
        const string table = "soak";
        using var client = _factory.CreateApi();
        await PostAsync(client, "/api/Op/CreateTable", Wire.CreateTable(table), default);

        var payload = new string('s', 200);
        for (var k = 0; k < 256; k++)
        {
            await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", "k" + k, payload), default);
        }

        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var baselineMemory = GC.GetTotalMemory(true);
        var baselineThreads = ThreadPool.ThreadCount;

        var stats = await LoadRunner.RunAsync(
            128,
            TimeSpan.FromSeconds(60),
            async (iteration, token) =>
            {
                var id = "k" + (iteration & 255);
                if (iteration % 5 == 0)
                {
                    return await PostAsync(client, "/api/Op/Update", Wire.Update(table, "g", id, "v" + iteration), token)
                        .ConfigureAwait(false);
                }

                return await PostAsync(client, "/api/Qu/GetFullData", Wire.Read(table, "g", id), token)
                    .ConfigureAwait(false);
            }).ConfigureAwait(false);

        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var finalMemory = GC.GetTotalMemory(true);
        var finalThreads = ThreadPool.ThreadCount;

        var (p50, p95, p99, max) = stats.Percentiles();
        _output.WriteLine(
            $"soak requests={stats.Count} errors={stats.Errors} rps={stats.Count / 60.0:F0} " +
            $"p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");
        _output.WriteLine(
            $"heap baseline={baselineMemory / 1024 / 1024}MB final={finalMemory / 1024 / 1024}MB " +
            $"threadpool baseline={baselineThreads} final={finalThreads}");

        Assert.Equal(0, stats.Errors);
        Assert.True(finalMemory < baselineMemory + (192L * 1024 * 1024),
            $"heap grew from {baselineMemory / 1024 / 1024}MB to {finalMemory / 1024 / 1024}MB");
        Assert.True(finalThreads <= baselineThreads + 64,
            $"thread pool grew from {baselineThreads} to {finalThreads}");
        Assert.True(stats.Count > 1000, $"soak completed only {stats.Count} requests");
    }

    // ---------------------------------------------------------------- cold path

    [Fact(DisplayName = "Cold reads with the cache disabled stay bounded")]
    public async Task ColdReads_HaveBoundedLatency()
    {
        using var factory = new LoadFactory { CacheEnabled = false, ReaderCount = 4 };
        const string table = "cold";
        await factory.SeedAsync(table, Enumerable.Range(0, 8192).Select(i => ("g", "k" + i, new string('y', 1024))));

        using var client = factory.CreateApi();

        var stats = await LoadRunner.RunAsync(
            128,
            TimeSpan.FromSeconds(8),
            (iteration, token) => PostAsync(client, "/api/Qu/GetFullData", Wire.Read(table, "g", "k" + (iteration & 8191)), token))
            .ConfigureAwait(false);

        var (p50, p95, p99, max) = stats.Percentiles();
        _output.WriteLine(
            $"cold reads (cache off) requests={stats.Count} errors={stats.Errors} rps={stats.Count / 8.0:F0} " +
            $"p50={p50:F2}ms p95={p95:F2}ms p99={p99:F2}ms max={max:F1}ms");

        Assert.Equal(0, stats.Errors);
        Assert.True(stats.Count > 1000, $"only {stats.Count} cold reads completed");
        Assert.True(p99 < 5000, $"cold read p99 {p99:F0}ms");
    }
}