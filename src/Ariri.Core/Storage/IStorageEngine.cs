using Ariri.Core.Caching;
using Ariri.Core.Keys;
using Ariri.Core.Model;

namespace Ariri.Core.Storage;

/// <summary>
/// Authoritative storage. The database is always the source of truth; the memory cache is never
/// authoritative. Implementations must be safe for concurrent readers and serialized writers.
/// </summary>
public interface IStorageEngine
{
    /// <summary>Full row read by composite primary key. Returns null when the row does not exist.</summary>
    ValueTask<DataRecord?> ReadAsync(ValueKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Existence probe that never reads the value column. Throws <see cref="TableNotFoundException"/>
    /// when the logical table itself is absent (legacy Azure behaviour).
    /// </summary>
    ValueTask<bool> ExistsAsync(ValueKey key, CancellationToken cancellationToken);

    ValueTask<bool> TableExistsAsync(string table, CancellationToken cancellationToken);

    Task CreateTableAsync(string table, CancellationToken cancellationToken);

    /// <summary>Enqueues an idempotent upsert. Completes only after the SQLite COMMIT succeeded.</summary>
    Task UpsertAsync(ValueKey key, DataRecord value, CancellationToken cancellationToken);

    /// <summary>Enqueues a delete. Completes only after the SQLite COMMIT succeeded.</summary>
    Task DeleteAsync(ValueKey key, CancellationToken cancellationToken);
}