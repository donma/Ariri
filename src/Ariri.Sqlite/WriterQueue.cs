using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using Ariri.Core.Keys;
using Ariri.Core.Model;
using Ariri.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Ariri.Sqlite;

/// <summary>
/// Single long-lived writer connection fed by one bounded channel.
///
/// Design notes that matter for correctness and for high concurrency (spec 3/5):
///   * the batch loop runs on a dedicated long-running thread, never on the thread pool, so it cannot
///     be starved by request handlers and can never deadlock against the readers;
///   * batches are bounded by count, total bytes and a short latency budget;
///   * each item is isolated by a SAVEPOINT so one bad row cannot poison the batch;
///   * the whole batch is applied under the cache stripe locks (ascending order), and L1 is published
///     or invalidated *before* those locks are released;
///   * a work item reports success only after the SQLite COMMIT returned.
/// </summary>
public sealed class WriterQueue : IAsyncDisposable
{
    private const string UpsertSql = """
        INSERT INTO kv_data(table_name, group_key, id, data, ext1, ext2, ext3, updated_at)
        VALUES ($t, $g, $i, $d, $e1, $e2, $e3, $u)
        ON CONFLICT(table_name, group_key, id) DO UPDATE SET
            data = excluded.data,
            ext1 = excluded.ext1,
            ext2 = excluded.ext2,
            ext3 = excluded.ext3,
            updated_at = excluded.updated_at;
        """;

    private const string DeleteSql =
        "DELETE FROM kv_data WHERE table_name = $t AND group_key = $g AND id = $i;";

    private const string CreateTableSql =
        "INSERT OR IGNORE INTO kv_tables(table_name, created_at) VALUES ($t, $u);";

    private const string TableExistsSql = "SELECT 1 FROM kv_tables WHERE table_name = $t LIMIT 1;";

    private readonly WriterOptions _options;
    private readonly IWriteObserver _observer;
    private readonly WriterMetrics _metrics = new();
    private readonly ByteBudget _queueBudget;
    private readonly Channel<PendingWrite> _channel;
    private readonly SqliteConnection _connection;
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _writerThread;

    private int _accepting = 1;
    private int _savepointCounter;

    public WriterQueue(string path, SqliteOptions storageOptions, WriterOptions options, IWriteObserver observer)
    {
        _options = options;
        _observer = observer;
        _queueBudget = new ByteBudget(options.QueueMaxBytes);

        _channel = Channel.CreateBounded<PendingWrite>(new BoundedChannelOptions(options.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });

        _connection = SqliteConnectionFactory.Open(path, storageOptions, verifyJournalMode: false);
        PrepareStatements();

        _writerThread = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "ariri-writer",
        };

        _writerThread.Start();
    }

    public WriterMetrics Metrics => _metrics;

    private void PrepareStatements()
    {
        foreach (var sql in new[] { UpsertSql, DeleteSql, CreateTableSql, TableExistsSql })
        {
            using var command = _connection.CreateCommand();
            command.CommandText = sql;
            command.Prepare();
        }
    }

    public ValueTask UpsertAsync(ValueKey key, DataRecord value, CancellationToken cancellationToken) =>
        EnqueueAsync(PendingWrite.Upsert(key, value, EstimateBytes(key, value.TotalChars), cancellationToken), cancellationToken);

    public ValueTask DeleteAsync(ValueKey key, CancellationToken cancellationToken) =>
        EnqueueAsync(PendingWrite.Delete(key, EstimateBytes(key, 0), cancellationToken), cancellationToken);

    public ValueTask CreateTableAsync(string table, CancellationToken cancellationToken) =>
        EnqueueAsync(PendingWrite.CreateTable(table, cancellationToken), cancellationToken);

    private async ValueTask EnqueueAsync(PendingWrite item, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _accepting) == 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (!await _queueBudget.ReserveAsync(item.Bytes, cancellationToken).ConfigureAwait(false))
        {
            throw new StorageBusyException(
                "The write queue is shutting down. The operation was not committed.",
                new OperationCanceledException());
        }

        try
        {
            await _channel.Writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _queueBudget.Release(item.Bytes);
            throw;
        }

        UpdateQueueMetrics();

        // Waiting for the commit is deliberately not cancellable: once queued, the outcome is
        // authoritative. A committed write must never be reported as rolled back (spec 5).
        await item.Completion.Task.ConfigureAwait(false);
    }

    private void UpdateQueueMetrics()
    {
        _metrics.QueueDepth = _channel.Reader.CanCount ? _channel.Reader.Count : 0;
        _metrics.QueueBytes = _queueBudget.Used;
    }

    /// <summary>Runs on the dedicated writer thread. Never awaits on the thread pool.</summary>
    private void RunLoop()
    {
        var reader = _channel.Reader;
        try
        {
            while (true)
            {
                PendingWrite first;
                try
                {
                    // Dedicated thread: a blocking wait consumes no pool thread. ReadAsync (not
                    // WaitToReadAsync) keeps exactly one consume in flight and never leaves a dangling
                    // read when the batch delay elapses.
                    first = reader.ReadAsync().AsTask().GetAwaiter().GetResult();
                }
                catch (ChannelClosedException)
                {
                    break;
                }

                var batch = new List<PendingWrite>(_options.BatchMaxCount) { first };
                long batchBytes = first.Bytes;

                while (batch.Count < _options.BatchMaxCount
                       && batchBytes < _options.BatchMaxBytes
                       && reader.TryRead(out var next))
                {
                    batch.Add(next);
                    batchBytes += next.Bytes;
                }

                if (batch.Count < _options.BatchMaxCount
                    && batchBytes < _options.BatchMaxBytes
                    && _options.BatchMaxDelayMs > 0)
                {
                    AccumulateWithDelay(batch, ref batchBytes);
                }

                ExecuteBatch(batch);
            }
        }
        catch (Exception ex)
        {
            _metrics.LastFatalError = ex.Message;
            while (reader.TryRead(out var pending))
            {
                pending.Completion.TrySetException(
                    new StorageException("The storage writer stopped unexpectedly. The operation was not committed.", ex));
            }
        }
        finally
        {
            _metrics.Stopped = true;
            _stopped.TrySetResult();
        }
    }

    /// <summary>
    /// Waits up to the batch latency budget for more work. Bounded 1ms sleeps on the dedicated writer
    /// thread: no pool thread, no spin, and no read left dangling past the delay window.
    /// </summary>
    private void AccumulateWithDelay(List<PendingWrite> batch, ref long batchBytes)
    {
        var deadline = Stopwatch.GetTimestamp() + (_options.BatchMaxDelayMs * Stopwatch.Frequency / 1000);

        while (batch.Count < _options.BatchMaxCount && batchBytes < _options.BatchMaxBytes)
        {
            while (batch.Count < _options.BatchMaxCount
                   && batchBytes < _options.BatchMaxBytes
                   && _channel.Reader.TryRead(out var next))
            {
                batch.Add(next);
                batchBytes += next.Bytes;
            }

            var remainingMs = (int)((deadline - Stopwatch.GetTimestamp()) * 1000 / Stopwatch.Frequency);
            if (remainingMs <= 0)
            {
                return;
            }

            Thread.Sleep(1);
        }
    }

    private void ExecuteBatch(List<PendingWrite> batch)
    {
        var runnable = new List<PendingWrite>(batch.Count);
        foreach (var item in batch)
        {
            if (item.IsCancelled)
            {
                item.Completion.TrySetCanceled(item.CancellationToken);
                continue;
            }

            runnable.Add(item);
        }

        if (runnable.Count == 0)
        {
            ReleaseBatch(batch);
            return;
        }

        var keys = new List<ValueKey>(runnable.Count);
        foreach (var item in runnable)
        {
            if (item.Kind != PendingKind.CreateTable)
            {
                keys.Add(item.Key);
            }
        }

        var commits = new List<WriteCommit>(runnable.Count);
        var failures = new List<(PendingWrite Item, Exception Error)>();
        var batchStart = Stopwatch.GetTimestamp();
        var committed = false;

        using var writeLease = _observer.Lock(keys);
        try
        {
            using var transaction = _connection.BeginTransaction();

            foreach (var item in runnable)
            {
                if (item.IsCancelled)
                {
                    item.Completion.TrySetCanceled(item.CancellationToken);
                    continue;
                }

                using var savepoint = BeginSavepoint(transaction);
                try
                {
                    ExecuteOne(item, transaction);
                    if (item.Kind != PendingKind.CreateTable)
                    {
                        commits.Add(new WriteCommit(item.Key, item.Value));
                    }

                    item.MarkApplied();
                    savepoint.Release();
                }
                catch (TableNotFoundException ex)
                {
                    savepoint.Rollback();
                    failures.Add((item, ex));
                }
                catch (SqliteException ex) when (ex.SqliteErrorCode is 19 or 11 or 26)
                {
                    savepoint.Rollback();
                    failures.Add((item, SqliteErrorMapper.Map(ex)));
                }
            }

            transaction.Commit();
            committed = true;
        }
        catch (Exception ex)
        {
            var mapped = ex as StorageException ?? (ex is SqliteException se ? SqliteErrorMapper.Map(se) : ex);
            foreach (var item in runnable)
            {
                item.Completion.TrySetException(mapped);
            }

            _metrics.FailedBatches++;
            return;
        }
        finally
        {
            try
            {
                if (committed)
                {
                    // COMMIT → publish/invalidate L1 → complete tasks, before releasing stripe locks.
                    writeLease.Committed(commits);
                }
                else
                {
                    writeLease.Failed(keys);
                }
            }
            finally
            {
                ReleaseBatch(batch);
            }
        }

        foreach (var item in runnable)
        {
            if (item.Applied)
            {
                item.Completion.TrySetResult(true);
            }
        }

        foreach (var (item, error) in failures)
        {
            item.Completion.TrySetException(error);
        }

        _metrics.CommittedBatches++;
        _metrics.CommittedItems += commits.Count;
        _metrics.LastBatchCount = runnable.Count;
        _metrics.LastBatchBytes = 0;
        foreach (var item in runnable)
        {
            _metrics.LastBatchBytes += item.Bytes;
        }

        var elapsedMs = (Stopwatch.GetTimestamp() - batchStart) * 1000.0 / Stopwatch.Frequency;
        _metrics.LastCommitLatencyMs = elapsedMs;
        if (elapsedMs > _metrics.MaxCommitLatencyMs)
        {
            _metrics.MaxCommitLatencyMs = elapsedMs;
        }
    }

    private void ExecuteOne(PendingWrite item, SqliteTransaction transaction)
    {
        switch (item.Kind)
        {
            case PendingKind.CreateTable:
            {
                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = CreateTableSql;
                command.Parameters.AddWithValue("$t", item.Table!);
                command.Parameters.AddWithValue("$u", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                command.ExecuteNonQuery();
                return;
            }

            case PendingKind.Upsert:
            {
                EnsureTable(item.Key.Table, transaction);
                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = UpsertSql;
                command.Parameters.AddWithValue("$t", item.Key.Table);
                command.Parameters.AddWithValue("$g", item.Key.Group);
                command.Parameters.AddWithValue("$i", item.Key.Id);
                command.Parameters.AddWithValue("$d", item.Value!.Data);
                command.Parameters.AddWithValue("$e1", (object?)item.Value.Ext1 ?? DBNull.Value);
                command.Parameters.AddWithValue("$e2", (object?)item.Value.Ext2 ?? DBNull.Value);
                command.Parameters.AddWithValue("$e3", (object?)item.Value.Ext3 ?? DBNull.Value);
                command.Parameters.AddWithValue("$u", item.Value.UpdatedAtUnixMs);
                command.ExecuteNonQuery();
                return;
            }

            case PendingKind.Delete:
            {
                EnsureTable(item.Key.Table, transaction);
                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = DeleteSql;
                command.Parameters.AddWithValue("$t", item.Key.Table);
                command.Parameters.AddWithValue("$g", item.Key.Group);
                command.Parameters.AddWithValue("$i", item.Key.Id);
                command.ExecuteNonQuery();
                return;
            }

            default:
                throw new InvalidOperationException($"Unknown write kind {item.Kind}.");
        }
    }

    /// <summary>
    /// A missing logical table surfaces as TableNotFound instead of an opaque FK violation, matching
    /// legacy Azure behaviour. Update/Delete never auto-create a table.
    /// </summary>
    private void EnsureTable(string table, SqliteTransaction transaction)
    {
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = TableExistsSql;
        command.Parameters.AddWithValue("$t", table);
        if (command.ExecuteScalar() is null)
        {
            throw new TableNotFoundException(table);
        }
    }

    private Savepoint BeginSavepoint(SqliteTransaction transaction)
    {
        var name = "sp" + (Interlocked.Increment(ref _savepointCounter) & 0x7FFFFFFF)
            .ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SAVEPOINT {name};";
        command.ExecuteNonQuery();
        return new Savepoint(this, transaction, name);
    }

    private sealed class Savepoint : IDisposable
    {
        private readonly WriterQueue _owner;
        private readonly SqliteTransaction _transaction;
        private readonly string _name;
        private int _closed;

        public Savepoint(WriterQueue owner, SqliteTransaction transaction, string name)
        {
            _owner = owner;
            _transaction = transaction;
            _name = name;
        }

        public void Release()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return;
            }

            using var command = _owner._connection.CreateCommand();
            command.Transaction = _transaction;
            command.CommandText = $"RELEASE {_name};";
            command.ExecuteNonQuery();
        }

        public void Rollback()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1)
            {
                return;
            }

            try
            {
                using var command = _owner._connection.CreateCommand();
                command.Transaction = _transaction;
                command.CommandText = $"ROLLBACK TO {_name}; RELEASE {_name};";
                command.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                // The enclosing transaction is already doomed; the COMMIT will fail and be reported.
            }
        }

        public void Dispose() => Release();
    }

    private void ReleaseBatch(List<PendingWrite> batch)
    {
        long bytes = 0;
        foreach (var item in batch)
        {
            bytes += item.Bytes;
        }

        _queueBudget.Release(bytes);
        UpdateQueueMetrics();
    }

    private static long EstimateBytes(in ValueKey key, int valueChars) =>
        256L + (key.TotalChars * 2L) + (valueChars * 2L);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _accepting, 0) == 0)
        {
            return;
        }

        _channel.Writer.TryComplete();

        var timeout = TimeSpan.FromSeconds(Math.Max(1, _options.ShutdownDrainSeconds));
        var finished = await Task.WhenAny(
            _stopped.Task,
            Task.Delay(timeout)).ConfigureAwait(false);

        if (finished != _stopped.Task)
        {
            // Drain deadline exceeded: stop the writer thread so it does not touch a disposed connection.
            _writerThread.Join(TimeSpan.FromSeconds(5));
        }

        while (_channel.Reader.TryRead(out var pending))
        {
            pending.Completion.TrySetException(
                new StorageException("The process is shutting down. The operation was not committed."));
            _queueBudget.Release(pending.Bytes);
        }

        _connection.Dispose();
    }
}

public sealed class WriterMetrics
{
    public long QueueDepth;
    public long QueueBytes;
    public long CommittedBatches;
    public long FailedBatches;
    public long CommittedItems;
    public long LastBatchCount;
    public long LastBatchBytes;
    public double LastCommitLatencyMs;
    public double MaxCommitLatencyMs;
    public string? LastFatalError;
    public bool Stopped;
}

internal enum PendingKind
{
    Upsert,
    Delete,
    CreateTable,
}

internal sealed class PendingWrite
{
    private PendingWrite(PendingKind kind, ValueKey key, DataRecord? value, string? table, long bytes, CancellationToken cancellationToken)
    {
        Kind = kind;
        Key = key;
        Value = value;
        Table = table;
        Bytes = bytes;
        CancellationToken = cancellationToken;
        Completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public PendingKind Kind { get; }

    public ValueKey Key { get; }

    public DataRecord? Value { get; }

    public string? Table { get; }

    public long Bytes { get; }

    public CancellationToken CancellationToken { get; }

    public TaskCompletionSource<bool> Completion { get; }

    public bool IsCancelled => CancellationToken.IsCancellationRequested;

    public bool Applied { get; private set; }

    public void MarkApplied() => Applied = true;

    public static PendingWrite Upsert(ValueKey key, DataRecord value, long bytes, CancellationToken cancellationToken) =>
        new(PendingKind.Upsert, key, value, null, bytes, cancellationToken);

    public static PendingWrite Delete(ValueKey key, long bytes, CancellationToken cancellationToken) =>
        new(PendingKind.Delete, key, null, null, bytes, cancellationToken);

    public static PendingWrite CreateTable(string table, CancellationToken cancellationToken) =>
        new(PendingKind.CreateTable, default, null, table, 256 + (table.Length * 2L), cancellationToken);
}