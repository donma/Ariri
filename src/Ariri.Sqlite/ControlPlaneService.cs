using Ariri.Core.Caching;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Core.Storage;

namespace Ariri.Sqlite;

/// <summary>
/// Control-plane facade over the storage stack. Every data write goes through the normal writer queue
/// and cache publication path, never through ad-hoc SQL, so the cache can never disagree with the
/// database. This type adds inspection and enumeration only.
/// </summary>
public sealed class ControlPlaneService
{
    private readonly SqliteStorageEngine _engine;

    public ControlPlaneService(SqliteStorageEngine engine)
    {
        _engine = engine;
    }

    public ICacheInspector? Cache => _engine.Cache;

    public int CacheCount => _engine.Count;

    // ---------------------------------------------------------------- tables

    public IReadOnlyList<TableSummary> ListTables() => _engine.Readers.QueryTableSummaries();

    // ---------------------------------------------------------------- rows

    public async ValueTask<(IReadOnlyList<RowSummary> Rows, int Total)> ListRowsAsync(
        string table,
        string? groupPrefix,
        string? idPrefix,
        int skip,
        int take,
        CancellationToken cancellationToken)
    {
        // Validate the table exists first so the UI can show a clear message instead of an empty grid.
        if (!await _engine.TableExistsAsync(table, cancellationToken).ConfigureAwait(false))
        {
            throw new TableNotFoundException(table);
        }

        var total = _engine.Readers.CountRows(table, groupPrefix, idPrefix);
        var rows = _engine.Readers.QueryRows(table, groupPrefix, idPrefix, skip, take);
        return (rows, total);
    }

    public ValueTask<DataRecord?> ReadAsync(string table, string group, string id, CancellationToken cancellationToken) =>
        _engine.ReadAsync(new ValueKey(table, group, id), cancellationToken);

    /// <summary>Create or replace one row. Ext values are replaced wholesale, matching legacy upsert.</summary>
    public Task UpsertAsync(
        string table,
        string group,
        string id,
        string data,
        string? ext1,
        string? ext2,
        string? ext3,
        CancellationToken cancellationToken)
    {
        var key = new ValueKey(table, group, id);
        var value = new DataRecord(data, ext1, ext2, ext3, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        return _engine.UpsertAsync(key, value, cancellationToken);
    }

    public Task DeleteAsync(string table, string group, string id, CancellationToken cancellationToken) =>
        _engine.DeleteAsync(new ValueKey(table, group, id), cancellationToken);

    public Task CreateTableAsync(string table, CancellationToken cancellationToken) =>
        _engine.CreateTableAsync(table, cancellationToken);

    // ---------------------------------------------------------------- cache

    public ValueTask<bool> IsCachedAsync(string table, string group, string id, CancellationToken cancellationToken) =>
        _engine.Cache is null
            ? ValueTask.FromResult(false)
            : _engine.Cache.IsCachedAsync(new ValueKey(table, group, id), cancellationToken);

    public async ValueTask<bool> InvalidateCacheEntryAsync(
        string table,
        string group,
        string id,
        CancellationToken cancellationToken)
    {
        if (_engine.Cache is null)
        {
            return false;
        }

        return await _engine.Cache.InvalidateAsync(new ValueKey(table, group, id), cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<int> InvalidateCacheTableAsync(string table, CancellationToken cancellationToken)
    {
        if (_engine.Cache is null)
        {
            return 0;
        }

        return await _engine.Cache.InvalidateTableAsync(table, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask ClearCacheAsync(CancellationToken cancellationToken) =>
        _engine.ClearAsync(cancellationToken);
}

public sealed record TableSummary(string Name, long RowCount, long CreatedAtUnixMs);

public sealed record RowSummary(
    string Group,
    string Id,
    int DataLength,
    long UpdatedAtUnixMs,
    bool HasExt);
