using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Services;

namespace Massdex.SyncShark.Desktop.ViewModels;

/// <summary>
/// One small owner for reply freshness. A caller takes a generation when it starts a read or
/// command, then passes the reply to <see cref="ApplyAsync"/>; the final generation check and the
/// apply run together inside one UI-dispatcher invocation. Advancing the generation drops every
/// older reply still in flight. A background check followed by a later apply is never allowed (R02,
/// R03, R05, R07, R20).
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

    /// <summary>
    /// List a pair's logs that can hold lines from <paramref name="since"/> on and read each in turn. A log that ended before the period
    /// holds nothing to show: only its local day goes to <paramref name="earlier"/>. Returns the failed reply when the listing stopped
    /// short, including a continuation that does not advance; null when it completed or this generation was replaced.
    /// </summary>
    public async Task<ApiResult?> ReadLogsAsync(IHostClient host, long generation, string pair, DateTime since,
        Func<RunInfo,Task> read, Action<DateTime>? earlier = null, CancellationToken ct = default)
    {
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(ct,_scope.Token);
        string? after=null;
        do {
            if(!IsCurrent(generation)) return null;
            var reply=await host.ListLogsAsync(new(pair,after,since.ToUniversalTime()),scope.Token);
            if(!IsCurrent(generation)) return null;
            if(!reply.IsOk() || HostOutcomeText.Data<Page<RunInfo>>(reply) is not {} page) return reply.IsOk() ? new(ApiResult.Malformed) : reply;
            foreach(var log in page.Items) {
                if(log.PreviousUtc is {} old) earlier?.Invoke(old.LocalDateTime.Date); else await read(log);
                if(!IsCurrent(generation)) return null;
            }
            if(page.Next!=null && string.CompareOrdinal(page.Next,after)<=0) return new(ApiResult.Malformed);
            after=page.Next;
        } while(after!=null);
        return null;
    }

    /// <summary>
    /// Stream a selected log or Repair span once, keeping only the current page. The caller retains its visible matches. When a page
    /// ends the log, <paramref name="atEnd"/> gets its position and last line number, so live lines continue from there.
    /// </summary>
    public async Task ReadHistoryAsync(IHostClient host, long generation, RunLines target,
        Action<ApiResult,IReadOnlyList<RunLine>> publish, CancellationToken ct = default, Action<long,long>? atEnd = null)
    {
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(ct,_scope.Token);
        long ordinal=0;
        void Publish(ApiResult result) {
            var page=result.IsOk() || result.Status==ApiResult.Malformed ? HostOutcomeText.Data<LinePage>(result) : null;
            var rows=page?.Items.Select(row=>new RunLine(++ordinal,target.Pair,target.Log,row.At,row.Event)).ToArray()??[];
            publish(result.IsOk() && page==null ? new(ApiResult.Malformed) : result,rows);
            if(result.IsOk() && page is {Next:null}) atEnd?.Invoke(page.Position,ordinal);
        }
        if(!IsCurrent(generation)) return;
        await ApplyAsync(generation,token=>host.ReadLines(target,token,page=>DispatchAsync(generation,
            new ApiResult(ApiResult.Ok,page),Publish,_=>!scope.IsCancellationRequested)),Publish,
            accept:_=>!scope.IsCancellationRequested,cancellationToken:scope.Token,onError:error=>publish(new(ApiResult.Unavailable,Reason:error.Message),[]));
    }

    /// <summary>The current generation.</summary>
    internal CancellationToken Token => _scope.Token;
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

    /// <summary>Checks and applies one already-received reply on the UI thread.</summary>
    public bool Apply<T>(long generation, T value, Action<T> apply, Func<T, bool>? accept = null)
    {
        var applied = false;
        _dispatcher.Invoke(() => applied = ApplyCurrent(generation, value, apply, accept));
        return applied;
    }

    private bool ApplyCurrent<T>(long generation, T value, Action<T> apply, Func<T, bool>? accept)
    {
        if (!IsCurrent(generation) || (accept != null && !accept(value))) return false;
        apply(value);
        return true;
    }
}
