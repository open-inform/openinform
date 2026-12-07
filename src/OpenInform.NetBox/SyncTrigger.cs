namespace OpenInform.NetBox;

/// <summary>
/// Process-local push-on-change signal. Any service that mutates synced
/// state calls <see cref="RequestSync"/>; the sync service wakes early.
/// Coalesces bursts: multiple requests before a wake-up run one reconcile.
/// </summary>
public sealed class SyncTrigger
{
    private TaskCompletionSource _tcs = NewTcs();
    private readonly object _gate = new();

    public void RequestSync()
    {
        lock (_gate)
            _tcs.TrySetResult();
    }

    /// <summary>Waits for a trigger or the timeout, then arms the next one.</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        Task pending;
        lock (_gate)
        {
            pending = _tcs.Task;
            _tcs = NewTcs();
        }

        await Task.WhenAny(pending, Task.Delay(timeout, ct));
    }

    private static TaskCompletionSource NewTcs()
        => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
