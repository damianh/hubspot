namespace DamianH.HubSpot.MockServer.Core;

/// <summary>
/// Async-compatible, thread-affinity-free, writer-preferring reader-writer gate that coordinates
/// concurrent portal operations (HTTP requests, <see cref="Commands.CommandBus"/> calls, and
/// workflow delay timers) against exclusive portal-wide operations (<see cref="PortalState"/>
/// snapshot export/import/reset and <see cref="Seeds.SeedCatalog"/> seeding).
/// </summary>
public sealed class PortalConcurrencyGate
{
    private readonly Lock _sync = new();
    private readonly Queue<TaskCompletionSource<bool>> _waitingReaders = new();
    private readonly Queue<TaskCompletionSource<bool>> _waitingWriters = new();
    private readonly AsyncLocal<LeaseSlot?> _currentSlot = new();
    private int _activeReaders;
    private bool _writerActive;
    private long _generation;
    private CancellationTokenSource _generationCts = new();

    public long Generation
    {
        get
        {
            lock (_sync)
            {
                return _generation;
            }
        }
    }

    public (long Generation, CancellationToken Token) CaptureGeneration()
    {
        lock (_sync)
        {
            return (_generation, _generationCts.Token);
        }
    }

    public long AdvanceGeneration()
    {
        CancellationTokenSource previous;
        long next;
        lock (_sync)
        {
            next = ++_generation;
            previous = _generationCts;
            _generationCts = new CancellationTokenSource();
        }

        // Cancel without disposing so concurrent readers linking against the captured token never hit ObjectDisposedException.
        try
        {
            previous.Cancel();
        }
        catch (AggregateException)
        {
            // Best-effort cancellation of stale-generation work must not abort portal reset/restore.
        }

        return next;
    }

    public IDisposable EnterRead()
    {
        var existingSlot = _currentSlot.Value;
        if (existingSlot?.Current is { IsDisposed: false })
        {
            return NoOpDisposable.Instance;
        }

        var slot = new LeaseSlot();
        _currentSlot.Value = slot;

        TaskCompletionSource<bool>? waiter = null;
        lock (_sync)
        {
            PruneCanceledWritersLocked();
            if (!_writerActive && _waitingWriters.Count == 0)
            {
                _activeReaders++;
                var lease = new GateLease(this, isWrite: false, slot, existingSlot);
                slot.Current = lease;
                return lease;
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waitingReaders.Enqueue(waiter);
        }

        waiter.Task.GetAwaiter().GetResult();
        var acquired = new GateLease(this, isWrite: false, slot, existingSlot);
        slot.Current = acquired;
        return acquired;
    }

    public ValueTask<IDisposable> EnterReadAsync(CancellationToken cancellationToken = default)
    {
        var existingSlot = _currentSlot.Value;
        if (existingSlot?.Current is { IsDisposed: false })
        {
            return ValueTask.FromResult<IDisposable>(NoOpDisposable.Instance);
        }

        // Bind the slot synchronously in the caller's ExecutionContext so async continuations see it.
        var slot = new LeaseSlot();
        _currentSlot.Value = slot;

        TaskCompletionSource<bool>? waiter = null;
        lock (_sync)
        {
            PruneCanceledWritersLocked();
            if (!_writerActive && _waitingWriters.Count == 0)
            {
                _activeReaders++;
                var lease = new GateLease(this, isWrite: false, slot, existingSlot);
                slot.Current = lease;
                return ValueTask.FromResult<IDisposable>(lease);
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waitingReaders.Enqueue(waiter);
        }

        return WaitAndAcquireAsync(waiter, isWrite: false, slot, existingSlot, cancellationToken);
    }

    public IDisposable EnterWrite()
    {
        var existingSlot = _currentSlot.Value;
        if (existingSlot?.Current is { IsDisposed: false } existingLease)
        {
            if (existingLease.IsWrite)
            {
                return NoOpDisposable.Instance;
            }

            throw new InvalidOperationException(
                "Cannot acquire an exclusive portal write lock while holding a portal read lock.");
        }

        var slot = new LeaseSlot();
        _currentSlot.Value = slot;

        TaskCompletionSource<bool>? waiter = null;
        lock (_sync)
        {
            if (!_writerActive && _activeReaders == 0)
            {
                _writerActive = true;
                var lease = new GateLease(this, isWrite: true, slot, existingSlot);
                slot.Current = lease;
                return lease;
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waitingWriters.Enqueue(waiter);
        }

        waiter.Task.GetAwaiter().GetResult();
        var acquired = new GateLease(this, isWrite: true, slot, existingSlot);
        slot.Current = acquired;
        return acquired;
    }

    public ValueTask<IDisposable> EnterWriteAsync(CancellationToken cancellationToken = default)
    {
        var existingSlot = _currentSlot.Value;
        if (existingSlot?.Current is { IsDisposed: false } existingLease)
        {
            if (existingLease.IsWrite)
            {
                return ValueTask.FromResult<IDisposable>(NoOpDisposable.Instance);
            }

            throw new InvalidOperationException(
                "Cannot acquire an exclusive portal write lock while holding a portal read lock.");
        }

        var slot = new LeaseSlot();
        _currentSlot.Value = slot;

        TaskCompletionSource<bool>? waiter = null;
        lock (_sync)
        {
            if (!_writerActive && _activeReaders == 0)
            {
                _writerActive = true;
                var lease = new GateLease(this, isWrite: true, slot, existingSlot);
                slot.Current = lease;
                return ValueTask.FromResult<IDisposable>(lease);
            }

            waiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waitingWriters.Enqueue(waiter);
        }

        return WaitAndAcquireAsync(waiter, isWrite: true, slot, existingSlot, cancellationToken);
    }

    private async ValueTask<IDisposable> WaitAndAcquireAsync(
        TaskCompletionSource<bool> waiter,
        bool isWrite,
        LeaseSlot slot,
        LeaseSlot? previousSlot,
        CancellationToken cancellationToken)
    {
        CancellationTokenRegistration registration = default;
        if (cancellationToken.CanBeCanceled)
        {
            registration = cancellationToken.Register(
                static state =>
                {
                    var (tcs, token) = ((TaskCompletionSource<bool>, CancellationToken))state!;
                    tcs.TrySetCanceled(token);
                },
                (waiter, cancellationToken));
        }

        try
        {
            await waiter.Task.ConfigureAwait(false);
        }
        catch
        {
            _currentSlot.Value = previousSlot;
            throw;
        }
        finally
        {
            await registration.DisposeAsync().ConfigureAwait(false);
        }

        var lease = new GateLease(this, isWrite, slot, previousSlot);
        slot.Current = lease;
        return lease;
    }

    private void ReleaseRead()
    {
        lock (_sync)
        {
            _activeReaders--;
            if (_activeReaders == 0 && !WakeNextWriterLocked())
            {
                WakeWaitingReadersLocked();
            }
        }
    }

    private void ReleaseWrite()
    {
        lock (_sync)
        {
            if (WakeNextWriterLocked())
            {
                return;
            }

            _writerActive = false;
            WakeWaitingReadersLocked();
        }
    }

    private void PruneCanceledWritersLocked()
    {
        while (_waitingWriters.Count > 0 && _waitingWriters.Peek().Task.IsCompleted)
        {
            _waitingWriters.Dequeue();
        }
    }

    private void WakeWaitingReadersLocked()
    {
        while (_waitingReaders.Count > 0)
        {
            var reader = _waitingReaders.Dequeue();
            if (reader.TrySetResult(true))
            {
                _activeReaders++;
            }
        }
    }

    private bool WakeNextWriterLocked()
    {
        while (_waitingWriters.Count > 0)
        {
            var writer = _waitingWriters.Dequeue();
            if (writer.TrySetResult(true))
            {
                _writerActive = true;
                return true;
            }
        }

        return false;
    }

    private sealed class LeaseSlot
    {
        public volatile GateLease? Current;
    }

    private sealed class NoOpDisposable : IDisposable
    {
        public static readonly NoOpDisposable Instance = new();
        public void Dispose() { }
    }

    private sealed class GateLease(
        PortalConcurrencyGate gate,
        bool isWrite,
        LeaseSlot slot,
        LeaseSlot? previousSlot) : IDisposable
    {
        private int _disposed;

        public bool IsWrite => isWrite;
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            slot.Current = null;
            gate._currentSlot.Value = previousSlot;

            if (isWrite)
            {
                gate.ReleaseWrite();
            }
            else
            {
                gate.ReleaseRead();
            }
        }
    }
}
