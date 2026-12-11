using Ariri.Api.Configuration;
using Ariri.Api.Infrastructure;
using Ariri.Core.Caching;
using Ariri.Core.Storage;
using Ariri.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ariri.Api.Hosting;

/// <summary>
/// Builds and owns the storage stack (deployment lock, schema, readers, writer, cache).
/// Construction fails fast: an empty path, a missing database file or an unacceptable PRAGMA result
/// aborts startup instead of silently serving against a brand-new empty database.
/// </summary>
public sealed class StorageRuntime : IAsyncDisposable, IWriteObserver
{
    private readonly DeploymentLock? _deploymentLock;
    private readonly SqliteStorageEngine _engine;
    private readonly ILogger<StorageRuntime> _logger;

    public StorageRuntime(
        IOptions<StorageSection> storage,
        IOptions<WriterSection> writer,
        IOptions<CacheSection> cache,
        ILogger<StorageRuntime> logger,
        IHostEnvironment environment)
    {
        _logger = logger;
        var storageOptions = storage.Value.ToSqliteOptions();
        var writerOptions = writer.Value.ToWriterOptions();
        var cacheOptions = cache.Value.ToCacheOptions();
        var path = ResolvePath(storageOptions.Path, environment.ContentRootPath);

        storageOptions.Validate();
        writerOptions.Validate();
        cacheOptions.Validate();

        var ownsLock = storage.Value.SingleProcessLock;
        if (ownsLock)
        {
            _deploymentLock = DeploymentLock.Acquire(path, logger);
        }

        if (!File.Exists(path))
        {
            if (!storage.Value.CreateIfMissing)
            {
                throw new InvalidOperationException(
                    $"Database file '{path}' does not exist. Refusing to start: an implicitly created empty " +
                    "database would silently serve empty data. Create it explicitly (Storage:CreateIfMissing=true " +
                    "for a first-time deployment) and import the legacy data before switching traffic.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            DatabaseBootstrap.CreateNew(path, storageOptions);
        }
        else
        {
            var diagnostics = DatabaseBootstrap.Initialize(path, storageOptions);
            _logger.LogInformation(
                "Storage opened: path={Path}, journal_mode={Journal}, synchronous={Durability}, quick_check={Quick}",
                diagnostics.Path, diagnostics.JournalMode, diagnostics.Synchronous, diagnostics.QuickCheck);
        }

        var l1 = cacheOptions.Enabled ? new L1Cache(cacheOptions) : null;
        var readers = new ReaderPool(path, storageOptions);
        var queue = new WriterQueue(path, storageOptions, writerOptions, (IWriteObserver?)l1 ?? NullWriteObserver.Instance);
        _engine = new SqliteStorageEngine(readers, queue, l1);

        DatabasePath = path;
        StorageOptions = storageOptions;
        WriterOptions = writerOptions;
        CacheOptions = cacheOptions;
    }

    public string DatabasePath { get; }

    public SqliteOptions StorageOptions { get; }

    public WriterOptions WriterOptions { get; }

    public CacheOptions CacheOptions { get; }

    public SqliteStorageEngine Engine => _engine;

    public CacheMetricsSnapshot CacheMetrics => _engine.Cache?.Snapshot()
        ?? new CacheMetricsSnapshot(false, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public static string ResolvePath(string configured, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException("Storage:Path must not be empty.");
        }

        return Path.IsPathRooted(configured)
            ? configured
            : Path.GetFullPath(Path.Combine(contentRoot, configured));
    }

    public IWriteLease Lock(IReadOnlyList<Core.Keys.ValueKey> keys) =>
        _engine.Cache?.Lock(keys) ?? NullWriteObserver.Instance.Lock(keys);

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync().ConfigureAwait(false);
        _deploymentLock?.Dispose();
        _logger.LogInformation("Storage stack disposed.");
    }
}