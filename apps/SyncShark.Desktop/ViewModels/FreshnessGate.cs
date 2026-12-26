using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>
/// One small owner for reply freshness. A caller takes a generation when it starts a read or
/// command, then passes the reply to <see cref="ApplyAsync"/>; the final generation check and the
/// apply run together inside one UI-dispatcher invocation. Advancing the generation drops every
/// older reply still in flight. A background check followed by a later apply is never allowed.
/// </summary>
public sealed class FreshnessGate
{
    private readonly IUiDispatcher _dispatcher;
    private long _generation;
    private CancellationTokenSource _scope = new();

    /// <summary>Creates a gate on one UI dispatcher.</summary>
    public FreshnessGate(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    /// <summary>Cancelled when the current generation is replaced.</summary>
    internal CancellationToken Token => _scope.Token;
    /// <summary>The current generation.</summary>
    public long Generation => Interlocked.Read(ref _generation);

    /// <summary>Starts a new scope; every reply carrying an older generation is dropped.</summary>
    public long Advance()
    {
        var generation=Interlocked.Increment(ref _generation);
        var previous=Interlocked.Exchange(ref _scope,new());
        previous.Cancel();
        return generation;
    }

    /// <summary>Whether a generation is still the current one.</summary>
    public bool IsCurrent(long generation)
    {
        return generation == Generation;
    }

    /// <summary>
    /// Reads a reply, then checks its generation and applies it in one UI-dispatcher callback. The
    /// accept predicate also runs in that callback, so it sees the same state as the apply. Returns
    /// true only when the reply was applied.
    /// </summary>
    public async Task<bool> ApplyAsync<T>(long generation, Func<CancellationToken, Task<T>> read,
        Action<T> apply, Func<T, bool>? accept = null, CancellationToken cancellationToken = default,
        Action<Exception>? onError = null)
    {
        T result;
        try
        {
            result = await read(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            return onError is not null && await DispatchAsync(generation,exception,onError,null).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return onError is not null && await DispatchAsync(generation,exception,onError,null).ConfigureAwait(false);
        }

        return await DispatchAsync(generation,result,apply,accept).ConfigureAwait(false);
    }

    // A read is not complete until its current rows and terminal status have reached the UI.
    internal Task<bool> FinishReadAsync(long generation,Action publish) =>
        DispatchAsync(generation,publish,static finish=>finish(),null);

    private Task<bool> DispatchAsync<T>(long generation,T result,Action<T> apply,Func<T,bool>? accept)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Invoke(() =>
        {
            var applied = false;
            try
            {
                applied = ApplyCurrent(generation, result, apply, accept);
            }
            finally
            {
                completion.TrySetResult(applied);
            }
        });
        return completion.Task;
    }

    /// <summary>Checks and applies one already-received reply on the UI thread, which may run after this call returned.</summary>
    public void Apply<T>(long generation, T value, Action<T> apply) =>
        _dispatcher.Invoke(() => ApplyCurrent(generation, value, apply, null));

    private bool ApplyCurrent<T>(long generation, T value, Action<T> apply, Func<T, bool>? accept)
    {
        if (!IsCurrent(generation) || (accept != null && !accept(value))) return false;
        apply(value);
        return true;
    }
}
