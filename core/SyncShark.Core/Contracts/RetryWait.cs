namespace SyncShark.Core.Contracts;

/// <summary>The growing wait between failed tries of one worker, which a pressed Retry ends and starts again from its shortest step.</summary>
public sealed class RetryWait
{
    private readonly object gate = new();
    private int failures;
    private TaskCompletionSource pressed = Signal();

    /// <summary>One more try has failed.</summary>
    public void Failed() { lock (gate) failures++; }

    /// <summary>A try has succeeded, so the next failure waits the shortest step.</summary>
    public void Succeeded() { lock (gate) failures = 0; }

    /// <summary>A pressed Retry: the present wait ends, and the next failure waits the shortest step.</summary>
    public void Restart()
    {
        lock (gate)
        {
            failures = 0;
            pressed.SetResult();
            pressed = Signal(); // A signal once given never shortens a later wait.
        }
    }

    /// <summary>Waits as long as the failures so far ask for, or until <see cref="Restart"/>; not at all when there are none.</summary>
    public async Task WaitAsync(Func<int, TimeSpan> delay, TimeProvider clock, CancellationToken ct)
    {
        int count;
        Task press;
        lock (gate) (count, press) = (failures, pressed.Task);
        if (count == 0) return;
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await await Task.WhenAny(press, ClockWait.WaitAsync(delay(count), clock, wait.Token)).ConfigureAwait(false);
        wait.Cancel();
        ct.ThrowIfCancellationRequested();
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
