namespace Ariri.Sqlite;

/// <summary>
/// Asynchronous byte budget for the write queue. Reserving more than the limit fails immediately;
/// otherwise the caller waits FIFO until enough space is released. Bounded, no polling.
/// </summary>
internal sealed class ByteBudget
{
    private readonly long _limit;
    private readonly object _gate = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private long _used;

    public ByteBudget(long limit)
    {
        if (limit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        _limit = limit;
    }

    public long Used
    {
        get
        {
            lock (_gate)
            {
                return _used;
            }
        }
    }

    public long Limit => _limit;

    public async ValueTask<bool> ReserveAsync(long bytes, CancellationToken cancellationToken)
    {
        if (bytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(bytes));
        }

        bytes = Math.Min(bytes, _limit);
        cancellationToken.ThrowIfCancellationRequested();

        Waiter waiter;
        lock (_gate)
        {
            if (_waiters.Count == 0 && _used + bytes <= _limit)
            {
                _used += bytes;
                return true;
            }

            waiter = new Waiter(bytes);
            _waiters.AddLast(waiter);
            _used += bytes;
        }

        using var registration = cancellationToken.Register(static state => ((Waiter)state!).Cancel(), waiter);
        return await waiter.Task.ConfigureAwait(false);
    }

    public void Release(long bytes)
    {
        if (bytes <= 0)
        {
            return;
        }

        List<Waiter>? granted = null;
        lock (_gate)
        {
            _used -= bytes;

            while (_waiters.First is { } node)
            {
                var waiter = node.Value;
                if (waiter.IsCancelled)
                {
                    _waiters.RemoveFirst();
                    _used -= waiter.Bytes;
                    continue;
                }

                if (_used > _limit)
                {
                    break;
                }

                _waiters.RemoveFirst();
                waiter.Admit();
                (granted ??= new List<Waiter>(2)).Add(waiter);
            }
        }

        if (granted is not null)
        {
            foreach (var waiter in granted)
            {
                waiter.Complete();
            }
        }
    }

    private sealed class Waiter
    {
        private readonly TaskCompletionSource<bool> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _cancelled;

        public Waiter(long bytes)
        {
            Bytes = bytes;
        }

        public long Bytes { get; }

        public bool IsCancelled => Volatile.Read(ref _cancelled) == 1;

        public Task<bool> Task => _completion.Task;

        public void Cancel()
        {
            if (Interlocked.Exchange(ref _cancelled, 1) == 1)
            {
                return;
            }

            _completion.TrySetCanceled();
        }

        public void Complete() => _completion.TrySetResult(true);

        public void Admit()
        {
            // The reservation is already accounted for in _used; nothing else to do.
        }
    }
}
