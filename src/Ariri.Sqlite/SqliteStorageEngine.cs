using Ariri.Core.Caching;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Core.Storage;

namespace Ariri.Sqlite;

/// <summary>
/// Composes the reader pool, the writer queue and the L1 cache into the storage engine used by the
/// legacy controllers. Reads are cache-first with a SQLite fallback; writes always go through the
/// writer queue so they are durable before they are acknowledged.
/// </summary>
public sealed class SqliteStorageEngine : IStorageEngine, ILegacyReadCache, IAsyncDisposable
{
    private readonly ReaderPool _readers;
    private readonly WriterQueue _writer;
    private readonly L1Cache? _cache;
    private readonly Func<ValueKey, CancellationToken, ValueTask<DataRecord?>> _loader;

    public SqliteStorageEngine(ReaderPool readers, WriterQueue writer, L1Cache? cache)
    {
        _readers = readers;
        _writer = writer;
        _cache = cache;
        _loader = Load;
    }

    public ReaderPool Readers => _readers;

    public WriterQueue Writer => _writer;

    public L1Cache? Cache => _cache;

    public int Count => _cache?.Count ?? 0;

    public ValueTask<bool> IsCachedAsync(ValueKey key, CancellationToken cancellationToken) =>
        _cache is null ? ValueTask.FromResult(false) : _cache.IsCachedAsync(key, cancellationToken);

    // ---------------------------------------------------------------- storage access

    public ValueTask<DataRecord?> ReadAsync(ValueKey key, CancellationToken cancellationToken) =>
        _readers.GetAsync(key, cancellationToken);

    public ValueTask<bool> ExistsAsync(ValueKey key, CancellationToken cancellationToken) =>
        _readers.ExistsAsync(key, cancellationToken);

    public ValueTask<bool> TableExistsAsync(string table, CancellationToken cancellationToken) =>
        _readers.TableExistsAsync(table, cancellationToken);

    public Task CreateTableAsync(string table, CancellationToken cancellationToken) =>
        _writer.CreateTableAsync(table, cancellationToken).AsTask();

    public Task UpsertAsync(ValueKey key, DataRecord value, CancellationToken cancellationToken) =>
        _writer.UpsertAsync(key, value, cancellationToken).AsTask();

    public Task DeleteAsync(ValueKey key, CancellationToken cancellationToken) =>
        _writer.DeleteAsync(key, cancellationToken).AsTask();

    // ---------------------------------------------------------------- cache-aware access

    /// <summary>
    /// Cache-first read used by GetFullData. Cache hits never touch SQLite; misses read through the
    /// pool and install the value only if the stripe generation still matches the one observed before
    /// the SELECT (single-flight and stale-fill protection).
    /// </summary>
    public ValueTask<DataRecord?> GetCachedAsync(ValueKey key, CancellationToken cancellationToken) =>
        _cache is null ? _readers.GetAsync(key, cancellationToken) : _cache.GetOrLoadAsync(key, _loader, cancellationToken);

    /// <summary>Existence probe used by IsDataExist. Reuses a live cached value instead of re-reading.</summary>
    public async ValueTask<bool> ExistsCachedAsync(ValueKey key, CancellationToken cancellationToken)
    {
        var record = await GetCachedAsync(key, cancellationToken).ConfigureAwait(false);
        return record is not null;
    }

    public ValueTask ClearAsync(CancellationToken cancellationToken) =>
        _cache is null ? ValueTask.CompletedTask : _cache.ClearAsync(cancellationToken);

    private ValueTask<DataRecord?> Load(ValueKey key, CancellationToken cancellationToken) =>
        _readers.GetAsync(key, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _writer.DisposeAsync().ConfigureAwait(false);
        await _readers.DisposeAsync().ConfigureAwait(false);
        _cache?.Dispose();
    }
}