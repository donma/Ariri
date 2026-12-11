namespace Ariri.Core.Caching;

/// <summary>
/// L1 cache configuration. Values match spec section 7 defaults.
/// </summary>
public sealed class CacheOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>L1 budget in MiB. 64 for small hosts, 256 for general purpose.</summary>
    public int MaxMemoryMiB { get; set; } = 64;

    /// <summary>Entries larger than this are read straight from SQLite and never cached.</summary>
    public int MaxEntryKiB { get; set; } = 64;

    /// <summary>Sliding idle expiration. Not an absolute lifetime.</summary>
    public int SlidingExpirationSeconds { get; set; } = 1800;

    /// <summary>Above this percentage insertions first run bounded eviction.</summary>
    public int HighWatermarkPercent { get; set; } = 90;

    /// <summary>Bounded eviction tries to reach this percentage.</summary>
    public int LowWatermarkPercent { get; set; } = 75;

    /// <summary>Zero disables the negative cache (default). Never reports a miss as a hit.</summary>
    public int NegativeCacheSeconds { get; set; }

    public int NegativeCacheMaxEntries { get; set; } = 4096;

    /// <summary>Number of striped locks. Must be a power of two.</summary>
    public int Stripes { get; set; } = 1024;

    /// <summary>Maximum number of concurrent same-key loads tracked by single-flight.</summary>
    public int MaxInFlightKeys { get; set; } = 4096;

    /// <summary>Byte budget for in-flight loads, estimated from key size before the value is known.</summary>
    public int MaxInFlightBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Stripe scans allowed per bounded eviction pass.</summary>
    public int EvictionScanStripes { get; set; } = 64;

    /// <summary>Entries removable per bounded eviction pass.</summary>
    public int EvictionBatchEntries { get; set; } = 128;

    /// <summary>Background sweep interval for expired entries (legacy swept every 5 minutes).</summary>
    public int SweepIntervalSeconds { get; set; } = 60;

    public long MaxBytes => (long)MaxMemoryMiB * 1024 * 1024;

    public long MaxEntryBytes => (long)MaxEntryKiB * 1024;

    public double HighWatermarkBytes => MaxBytes * (HighWatermarkPercent / 100.0);

    public double LowWatermarkBytes => MaxBytes * (LowWatermarkPercent / 100.0);

    public void Validate()
    {
        if (MaxMemoryMiB <= 0) throw new ArgumentOutOfRangeException(nameof(MaxMemoryMiB), "Cache:MaxMemoryMiB must be > 0.");
        if (MaxEntryKiB <= 0) throw new ArgumentOutOfRangeException(nameof(MaxEntryKiB), "Cache:MaxEntryKiB must be > 0.");
        if (SlidingExpirationSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(SlidingExpirationSeconds), "Cache:SlidingExpirationSeconds must be > 0.");
        if (HighWatermarkPercent is <= 0 or > 100) throw new ArgumentOutOfRangeException(nameof(HighWatermarkPercent));
        if (LowWatermarkPercent is <= 0 or > 100 || LowWatermarkPercent >= HighWatermarkPercent) throw new ArgumentOutOfRangeException(nameof(LowWatermarkPercent), "Cache:LowWatermarkPercent must be below HighWatermarkPercent.");
        if (Stripes < 16 || (Stripes & (Stripes - 1)) != 0) throw new ArgumentException("Cache:Stripes must be a power of two >= 16.", nameof(Stripes));
        if (MaxInFlightKeys <= 0) throw new ArgumentOutOfRangeException(nameof(MaxInFlightKeys));
        if (MaxInFlightBytes <= 0) throw new ArgumentOutOfRangeException(nameof(MaxInFlightBytes));
    }
}
