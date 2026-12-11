namespace Ariri.Sqlite;

/// <summary>SQLite storage options. Defaults follow spec section 5/7.</summary>
public sealed class SqliteOptions
{
    /// <summary>Path to the database file. Must never be empty; an absent DB is not created implicitly.</summary>
    public string Path { get; set; } = "data/ariri.db";

    /// <summary>Number of reader connections. Each connection is single-threaded.</summary>
    public int ReaderCount { get; set; } = 4;

    /// <summary>FULL or NORMAL. NORMAL is opt-in only and may lose the most recent commit on power loss.</summary>
    public string Durability { get; set; } = "FULL";

    /// <summary>SQLite page cache per connection (negative PRAGMA cache_size value in KiB).</summary>
    public int PageCacheKiB { get; set; } = 4096;

    /// <summary>SQLITE_BUSY timeout.</summary>
    public int BusyTimeoutMs { get; set; } = 5000;

    /// <summary>mmap_size. 0 disables memory mapping (initial, conservative default).</summary>
    public long MmapSize { get; set; }

    /// <summary>Run PRAGMA quick_check at startup. Recommended when the DB is large enough to matter.</summary>
    public bool QuickCheckOnStartup { get; set; } = true;

    /// <summary>Upper bound of SQLITE_BUSY retries per operation (bounded, never infinite).</summary>
    public int BusyRetryLimit { get; set; } = 4;

    public long MaxDatabaseBytes { get; set; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Path))
        {
            throw new ArgumentException("Storage:Path must not be empty. Refusing to start.", nameof(Path));
        }

        if (ReaderCount <= 0) throw new ArgumentOutOfRangeException(nameof(ReaderCount));
        if (PageCacheKiB <= 0) throw new ArgumentOutOfRangeException(nameof(PageCacheKiB));
        if (BusyTimeoutMs < 0) throw new ArgumentOutOfRangeException(nameof(BusyTimeoutMs));
        if (MmapSize < 0) throw new ArgumentOutOfRangeException(nameof(MmapSize));
        if (!string.Equals(Durability, "FULL", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Durability, "NORMAL", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Storage:Durability must be FULL or NORMAL. OFF is forbidden.", nameof(Durability));
        }

        if (string.Equals(Durability, "NORMAL", StringComparison.OrdinalIgnoreCase))
        {
            // Accepted on explicit opt-in only. Documented behaviour: a power loss may lose the most
            // recent successful transaction.
        }
    }
}

/// <summary>Bounded writer queue options.</summary>
public sealed class WriterOptions
{
    public int QueueCapacity { get; set; } = 4096;

    public long QueueMaxBytes { get; set; } = 32L * 1024 * 1024;

    public int BatchMaxCount { get; set; } = 256;

    public long BatchMaxBytes { get; set; } = 4L * 1024 * 1024;

    public int BatchMaxDelayMs { get; set; } = 2;

    /// <summary>Deadline for a graceful shutdown drain. Uncommitted work never reports success.</summary>
    public int ShutdownDrainSeconds { get; set; } = 30;

    public void Validate()
    {
        if (QueueCapacity <= 0) throw new ArgumentOutOfRangeException(nameof(QueueCapacity));
        if (QueueMaxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(QueueMaxBytes));
        if (BatchMaxCount <= 0) throw new ArgumentOutOfRangeException(nameof(BatchMaxCount));
        if (BatchMaxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(BatchMaxBytes));
        if (BatchMaxDelayMs < 0) throw new ArgumentOutOfRangeException(nameof(BatchMaxDelayMs));
    }
}
