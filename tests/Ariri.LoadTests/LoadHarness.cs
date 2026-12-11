using System.Diagnostics;
using Ariri.Api.Legacy;

namespace Ariri.LoadTests;

/// <summary>Latency reservoir without unbounded allocation.</summary>
public sealed class LatencyStats
{
    private readonly long[] _micros;
    private long _count;
    private long _total;
    private long _errors;

    public LatencyStats(int capacity = 1_000_000)
    {
        _micros = new long[capacity];
    }

    public void Record(long elapsedMicros, bool error)
    {
        var index = Interlocked.Increment(ref _count) - 1;
        if (index < _micros.Length)
        {
            _micros[index] = elapsedMicros;
        }

        Interlocked.Add(ref _total, elapsedMicros);
        if (error)
        {
            Interlocked.Increment(ref _errors);
        }
    }

    public long Count => Interlocked.Read(ref _count);

    public long Errors => Interlocked.Read(ref _errors);

    public double MeanMs => Count == 0 ? 0 : (Interlocked.Read(ref _total) / 1000.0) / Count;

    public (double P50, double P95, double P99, double Max) Percentiles()
    {
        var used = (int)Math.Min(Count, _micros.Length);
        if (used == 0)
        {
            return (0, 0, 0, 0);
        }

        var copy = _micros[..used];
        Array.Sort(copy);

        double At(double p)
        {
            var idx = (int)Math.Clamp(Math.Ceiling(p * used) - 1, 0, used - 1);
            return copy[idx] / 1000.0;
        }

        return (At(0.50), At(0.95), At(0.99), copy[used - 1] / 1000.0);
    }
}

/// <summary>Drives a fixed number of concurrent workers for a duration against an async operation.</summary>
public static class LoadRunner
{
    public static async Task<LatencyStats> RunAsync(
        int concurrency,
        TimeSpan duration,
        Func<int, CancellationToken, Task<bool>> operation,
        CancellationToken cancellationToken = default)
    {
        var stats = new LatencyStats();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stop.CancelAfter(duration);

        var counter = -1;
        var workers = Enumerable.Range(0, concurrency).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var iteration = Interlocked.Increment(ref counter);
                var started = Stopwatch.GetTimestamp();
                var error = false;
                try
                {
                    error = !await operation(iteration, stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    error = true;
                }

                var elapsed = (long)((Stopwatch.GetTimestamp() - started) * 1_000_000.0 / Stopwatch.Frequency);
                stats.Record(elapsed, error);
            }
        })).ToArray();

        await Task.WhenAll(workers).ConfigureAwait(false);
        return stats;
    }
}

/// <summary>Wire helpers so the load tests only express intent, never signature mistakes.</summary>
public static class Wire
{
    public static StringContent Json(string json) => new(json, System.Text.Encoding.UTF8, "application/json");

    public const string HashToken = "TATAKOSAN";

    public static string DataSign(string table, string group, string id) =>
        (table + group + id + "," + HashToken).ToMd5();

    public static string TableSign(string table) => (table + "," + HashToken).ToMd5();

    public static string CreateTable(string table) =>
        $$"""{"Table":"{{table}}","Sign":"{{TableSign(table)}}"}""";

    public static string Update(string table, string group, string id, string data) =>
        $$"""{"Id":"{{id}}","Group":"{{group}}","Data":"{{data}}","Table":"{{table}}","Sign":"{{DataSign(table, group, id)}}"}""";

    public static string Read(string table, string group, string id) =>
        $$"""{"Id":"{{id}}","Group":"{{group}}","Table":"{{table}}","Sign":"{{DataSign(table, group, id)}}"}""";

    public static bool IsSuccess(string body) =>
        System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("Code").GetString() == "200";
}