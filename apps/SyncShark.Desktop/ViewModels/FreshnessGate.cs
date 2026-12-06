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

    /// <summary>Publish each current page in order; join pending live lines at the final boundary.</summary>
    internal Task<bool> ReadRunAsync(IHostClient host, long generation, string run,
        RunLineDetail detail, List<RunLine> pending, Action<ApiResult,IEnumerable<RunLine>,long> publish, Action<Exception> failed)
    {
        long ordinal=0;
        void Publish(ApiResult result) {
            if (result == null) { failed(new InvalidOperationException(ApiResult.Unknown)); return; }
            var page=result.IsOk() || result.Status==ApiResult.Malformed ? HostOutcomeText.Data<LinePage>(result) : null;
            var target=host.HistoryTarget(run);
            var start=ordinal;
            var rows=page?.Items.Select((row,index)=>new RunLine(start+index+1,target?.Pair,target?.Log??run,row.At,row.Event))??[];
            ordinal+=page?.Items.Count??0;
            publish(page==null?result:result with { Value=page },page?.Next==null?rows.Concat(pending):rows,ordinal);
            if(page?.Next==null) pending.Clear();
        }
        return ApplyAsync(generation,ct=>host.GetRunLinesAsync(run,detail,ct,
            page=>DispatchAsync(generation,new ApiResult(ApiResult.Ok,page),Publish,null)),Publish,cancellationToken:_scope.Token,onError:failed);
    }

    /// <summary>Stream a selected log or Repair span once, keeping only the current page. The caller retains its visible matches.</summary>
    public async Task ReadHistoryAsync(IHostClient host, long generation, RunLines target,
        Action<ApiResult,IReadOnlyList<RunLine>> publish, CancellationToken ct = default)
    {
        using var scope=CancellationTokenSource.CreateLinkedTokenSource(ct,_scope.Token);
        long ordinal=0;
        while(IsCurrent(generation) && !scope.IsCancellationRequested) {
            long? next=null;
            var applied=await ApplyAsync(generation,token=>host.ReadPageAsync(target,token),result=>{
                var page=result.IsOk() || result.Status==ApiResult.Malformed ? HostOutcomeText.Data<LinePage>(result) : null;
                var rows=page?.Items.Select(row=>new RunLine(++ordinal,target.Pair,target.Log,row.At,row.Event)).ToArray()??[];
                next=result.IsOk()?page?.Next:null;
                if(result.IsOk() && (page==null || next<=target.After)) { result=new(ApiResult.Malformed); next=null; }
                publish(result,rows);
            },accept:_=>!scope.IsCancellationRequested,cancellationToken:scope.Token,onError:error=>publish(new(ApiResult.Unavailable,Reason:error.Message),[]));
            if(!applied || next==null) return;
            target=target with {After=next.Value};
        }
    }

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
