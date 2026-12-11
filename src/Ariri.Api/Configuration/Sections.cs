using Ariri.Core.Caching;
using Ariri.Sqlite;

namespace Ariri.Api.Configuration;

/// <summary>Raw "Storage" configuration section.</summary>
public sealed class StorageSection
{
    public string Path { get; set; } = "data/ariri.db";

    public int ReaderCount { get; set; } = 4;

    public string Durability { get; set; } = "FULL";

    public int PageCacheKiB { get; set; } = 4096;

    public int BusyTimeoutMs { get; set; } = 5000;

    public long MmapSize { get; set; }

    public bool QuickCheckOnStartup { get; set; } = true;

    public int BusyRetryLimit { get; set; } = 4;

    /// <summary>Allows creating a brand-new database. Off by default: a typo must not serve empty data.</summary>
    public bool CreateIfMissing { get; set; }

    /// <summary>Single-process deployment lock beside the database file.</summary>
    public bool SingleProcessLock { get; set; } = true;

    public SqliteOptions ToSqliteOptions() => new()
    {
        Path = Path,
        ReaderCount = ReaderCount,
        Durability = Durability,
        PageCacheKiB = PageCacheKiB,
        BusyTimeoutMs = BusyTimeoutMs,
        MmapSize = MmapSize,
        QuickCheckOnStartup = QuickCheckOnStartup,
        BusyRetryLimit = BusyRetryLimit,
    };
}

/// <summary>Raw "Writer" configuration section.</summary>
public sealed class WriterSection
{
    public int QueueCapacity { get; set; } = 4096;

    public long QueueMaxBytes { get; set; } = 32 * 1024 * 1024;

    public int BatchMaxCount { get; set; } = 256;

    public long BatchMaxBytes { get; set; } = 4 * 1024 * 1024;

    public int BatchMaxDelayMs { get; set; } = 2;

    public int ShutdownDrainSeconds { get; set; } = 30;

    public WriterOptions ToWriterOptions() => new()
    {
        QueueCapacity = QueueCapacity,
        QueueMaxBytes = QueueMaxBytes,
        BatchMaxCount = BatchMaxCount,
        BatchMaxBytes = BatchMaxBytes,
        BatchMaxDelayMs = BatchMaxDelayMs,
        ShutdownDrainSeconds = ShutdownDrainSeconds,
    };
}

/// <summary>Raw "Cache" configuration section.</summary>
public sealed class CacheSection
{
    public bool Enabled { get; set; } = true;

    public int MaxMemoryMiB { get; set; } = 64;

    public int MaxEntryKiB { get; set; } = 64;

    public int SlidingExpirationSeconds { get; set; } = 1800;

    public int HighWatermarkPercent { get; set; } = 90;

    public int LowWatermarkPercent { get; set; } = 75;

    public int NegativeCacheSeconds { get; set; }

    public CacheOptions ToCacheOptions() => new()
    {
        Enabled = Enabled,
        MaxMemoryMiB = MaxMemoryMiB,
        MaxEntryKiB = MaxEntryKiB,
        SlidingExpirationSeconds = SlidingExpirationSeconds,
        HighWatermarkPercent = HighWatermarkPercent,
        LowWatermarkPercent = LowWatermarkPercent,
        NegativeCacheSeconds = NegativeCacheSeconds,
    };
}
