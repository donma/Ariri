using Ariri.Core.Caching;
using Ariri.Core.Storage;
using Ariri.Sqlite;

namespace Ariri.IntegrationTests;

/// <summary>Owns an isolated engine (database + cache) for a single test and removes its files.</summary>
public sealed class EngineHarness : IAsyncDisposable
{
    private readonly string _directory;

    private EngineHarness(string directory, string databasePath, SqliteStorageEngine engine)
    {
        _directory = directory;
        DatabasePath = databasePath;
        Engine = engine;
    }

    public SqliteStorageEngine Engine { get; }

    public string DatabasePath { get; }

    public static EngineHarness Create(
        CacheOptions? cache = null,
        WriterOptions? writer = null,
        int? readers = null,
        string durability = "FULL")
    {
        var directory = Path.Combine(Path.GetTempPath(), "ariri-it", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "ariri.db");

        var storageOptions = new SqliteOptions
        {
            Path = path,
            ReaderCount = readers ?? 4,
            Durability = durability,
            PageCacheKiB = 4096,
            QuickCheckOnStartup = true,
        };

        storageOptions.Validate();
        DatabaseBootstrap.CreateNew(path, storageOptions);

        var writerOptions = writer ?? new WriterOptions { BatchMaxDelayMs = 0, BatchMaxCount = 64 };
        var l1 = cache is { Enabled: true } ? new L1Cache(cache) : null;
        var readerPool = new ReaderPool(path, storageOptions);
        var queue = new WriterQueue(path, storageOptions, writerOptions, (IWriteObserver?)l1 ?? NullWriteObserver.Instance);
        return new EngineHarness(directory, path, new SqliteStorageEngine(readerPool, queue, l1));
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Temp directory; best effort.
        }
    }
}
