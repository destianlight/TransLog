namespace TransLog.Web.Places;

/// <summary>
/// Part 9g fix 1: wakes the address worker. Saving a slip or a note calls <see cref="Wake"/>; the worker otherwise looks
/// every 2 minutes (for failed rows waiting to be tried again, and for a wake lost in a restart).
/// The worker takes <see cref="Signal"/> before it looks for work, so a wake that comes while it looks is never missed.
/// </summary>
public sealed class AddressQueue
{
    private readonly object _lock = new();
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Signal
    {
        get
        {
            lock (_lock)
                return _next.Task;
        }
    }

    public void Wake()
    {
        TaskCompletionSource old;
        lock (_lock)
        {
            old = _next;
            _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        old.TrySetResult();
    }
}
