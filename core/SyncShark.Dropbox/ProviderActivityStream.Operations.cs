namespace SyncShark.Dropbox;

internal sealed partial class ProviderActivityStream
{
    private PendingOperation BeginOperation(bool reading, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!Refused(cancellationToken))
            {
                if ((reading ? read : write) is not null)
                {
                    throw new InvalidOperationException();
                }
                var operation = new PendingOperation(reading, reading ? readAllowance : writeAllowance,
                    time.GetTimestamp(), cancellationToken);
                if (reading)
                {
                    read = operation;
                }
                else
                {
                    write = operation;
                }
                try
                {
                    operation.Timer = time.CreateTimer(_ => OnTimer(operation), null,
                        Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                    operation.Timer.Change(operation.Allowance, Timeout.InfiniteTimeSpan);
                    return operation;
                }
                catch
                {
                    RetireOperation(operation);
                    throw;
                }
            }
        }
        throw Faulted();
    }

    private void OnTimer(PendingOperation operation)
    {
        lock (gate)
        {
            if (!operation.Active)
            {
                return;
            }
            TimeSpan remaining = operation.Allowance - time.GetElapsedTime(operation.Started);
            if (remaining > TimeSpan.Zero)
            {
                operation.Timer!.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }
            Expire(operation);
        }
    }

    private void Expire(PendingOperation operation)
    {
        operation.Expired = true;
        operation.Active = false;
        faulted = true;
        operation.Cancellation.Cancel();
    }

    private void CompleteOperation(PendingOperation operation, CancellationToken caller, bool progress)
    {
        lock (gate)
        {
            caller.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (operation.Active && time.GetElapsedTime(operation.Started) >= operation.Allowance)
            {
                Expire(operation);
            }
            if (!operation.Expired)
            {
                operation.Active = false;
                if (progress && read is { Active: true } pendingRead)
                {
                    // A delayed timer callback must not let a write revive an expired connection.
                    if (time.GetElapsedTime(pendingRead.Started) >= pendingRead.Allowance)
                    {
                        Expire(pendingRead);
                    }
                    else
                    {
                        pendingRead.Started = time.GetTimestamp();
                        pendingRead.Timer!.Change(pendingRead.Allowance, Timeout.InfiniteTimeSpan);
                    }
                }
                return;
            }
        }
        throw new IOException(null, new TimeoutException());
    }

    private void FailOperation(PendingOperation operation, CancellationToken caller)
    {
        lock (gate)
        {
            faulted = true;
            caller.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!operation.Expired)
            {
                return;
            }
        }
        throw new IOException(null, new TimeoutException());
    }

    private void RetireOperation(PendingOperation operation)
    {
        lock (gate)
        {
            operation.Active = false;
            if (operation.Reading)
            {
                read = null;
            }
            else
            {
                write = null;
            }
        }
        operation.Timer?.Dispose();
        operation.Cancellation.Dispose();
    }

    // Operation identity prevents queued callbacks from acquiring a successor's timer ownership.
    private sealed class PendingOperation(bool reading, TimeSpan allowance, long started,
        CancellationToken caller)
    {
        internal readonly bool Reading = reading;
        internal readonly TimeSpan Allowance = allowance;
        internal readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(caller);
        internal long Started = started;
        internal ITimer? Timer;
        internal bool Active = true;
        internal bool Expired;
    }
}
