namespace Kumoa.Core.Utilities;

/// <summary>
/// Async semaphore with a runtime-adjustable concurrency limit. Used so analysis and GitHub
/// request concurrency settings take effect immediately without rebuilding HTTP clients.
/// </summary>
public sealed class AsyncConcurrencyGate
{
    private readonly object _sync = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private int _limit;
    private int _active;

    public AsyncConcurrencyGate(int limit)
    {
        _limit = Math.Max(1, limit);
    }

    public int Limit
    {
        get
        {
            lock (_sync)
                return _limit;
        }
    }

    public void SetLimit(int limit)
    {
        List<TaskCompletionSource<bool>>? granted = null;
        lock (_sync)
        {
            _limit = Math.Max(1, limit);
            while (_active < _limit && _waiters.First is { } node)
            {
                _waiters.RemoveFirst();
                node.Value.Node = null;
                if (node.Value.Cancelled)
                    continue;
                _active++;
                (granted ??= []).Add(node.Value.Completion);
            }
        }

        if (granted is null)
            return;
        foreach (var completion in granted)
            completion.TrySetResult(true);
    }

    public async Task WaitAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Waiter? waiter = null;
        lock (_sync)
        {
            if (_waiters.Count == 0 && _active < _limit)
            {
                _active++;
                return;
            }

            waiter = new Waiter();
            waiter.Node = _waiters.AddLast(waiter);
        }

        var registration = ct.CanBeCanceled
            ? ct.Register(() =>
            {
                lock (_sync)
                {
                    if (waiter.Node is not null)
                    {
                        _waiters.Remove(waiter.Node);
                        waiter.Node = null;
                        waiter.Cancelled = true;
                        waiter.Completion.TrySetCanceled(ct);
                    }
                }
            })
            : default;

        try
        {
            await waiter.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            registration.Dispose();
        }
    }

    public void Release()
    {
        TaskCompletionSource<bool>? granted = null;
        lock (_sync)
        {
            if (_active > 0)
                _active--;
            while (_active < _limit && _waiters.First is { } node)
            {
                _waiters.RemoveFirst();
                node.Value.Node = null;
                if (node.Value.Cancelled)
                    continue;
                _active++;
                granted = node.Value.Completion;
                break;
            }
        }

        granted?.TrySetResult(true);
    }

    private sealed class Waiter
    {
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
        public CancellationTokenRegistration Registration { get; set; }
        public bool Cancelled { get; set; }
    }
}
