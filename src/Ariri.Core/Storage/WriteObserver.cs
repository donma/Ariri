using Ariri.Core.Keys;
using Ariri.Core.Model;

namespace Ariri.Core.Storage;

/// <summary>
/// Cache consistency hook. The writer acquires the stripe locks for the whole batch *before* the
/// SQLite COMMIT and publishes/invalidates L1 *before* releasing them, so a reader can never install
/// a stale fill across the commit boundary (see spec 6.1).
/// </summary>
public interface IWriteObserver
{
    /// <summary>
    /// Acquires every affected stripe in ascending stripe order. Must be disposed after
    /// <see cref="IWriteLease.Committed"/> or <see cref="IWriteLease.Failed"/>.
    /// </summary>
    IWriteLease Lock(IReadOnlyList<ValueKey> keys);
}

public interface IWriteLease : IDisposable
{
    /// <summary>Publishes successful commits into L1 and bumps generation, while locks are held.</summary>
    void Committed(IReadOnlyList<WriteCommit> commits);

    /// <summary>Invalidates L1 entries for a failed batch and bumps generation, while locks are held.</summary>
    void Failed(IReadOnlyList<ValueKey> keys);
}

/// <summary>Result of one successful data operation inside a committed batch. Null value = delete.</summary>
public readonly record struct WriteCommit(ValueKey Key, DataRecord? Value);

/// <summary>Observer used when the L1 cache is disabled.</summary>
public sealed class NullWriteObserver : IWriteObserver
{
    public static readonly NullWriteObserver Instance = new();

    private NullWriteObserver()
    {
    }

    public IWriteLease Lock(IReadOnlyList<ValueKey> keys) => NullLease.Instance;

    private sealed class NullLease : IWriteLease
    {
        public static readonly NullLease Instance = new();

        public void Committed(IReadOnlyList<WriteCommit> commits)
        {
        }

        public void Failed(IReadOnlyList<ValueKey> keys)
        {
        }

        public void Dispose()
        {
        }
    }
}
