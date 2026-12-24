using System.Text.Json;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>One display's place in a log, and the one reader of logs: their retained pages, and the lines that follow.</summary>
internal sealed class LogReader
{
    internal string? Log;
    internal long Position,Ordinal;
    internal Action<LiveLinesEventArgs>? Deliver;

    internal void Select(string? log,long position,long ordinal)
    {
        Log=log;
        Position=position;
        Ordinal=ordinal;
    }

    /// <summary>
    /// Lists a pair's logs that can hold lines from <paramref name="since"/> on and reads each in turn; a log that ended before the period
    /// holds nothing to show. Returns the failed reply when the listing stopped short, including a continuation that does not advance;
    /// null when it completed or was cancelled.
    /// </summary>
    internal static async Task<ApiResult?> ReadLogs(IHostClient host,string pair,DateTime since,Func<RunInfo,Task> read,CancellationToken ct)
    {
        string? after=null;
        do {
            if(ct.IsCancellationRequested) return null;
            var reply=await host.ListLogsAsync(new(pair,after,since.ToUniversalTime()),ct);
            if(ct.IsCancellationRequested) return null;
            if(!reply.IsOk() || ApiExchange.Optional<Page<RunInfo>>(reply) is not {} page) return reply.IsOk() ? new(ApiResult.Malformed) : reply;
            foreach(var log in page.Items) {
                if(log.PreviousUtc==null) await read(log);
                if(ct.IsCancellationRequested) return null;
            }
            if(page.Next!=null && string.CompareOrdinal(page.Next,after)<=0) return new(ApiResult.Malformed);
            after=page.Next;
        } while(after!=null);
        return null;
    }

    /// <summary>
    /// Streams a selected log or Repair span once, keeping only the current page. <paramref name="deliver"/> runs each publication where
    /// the caller shows it and answers whether the read is still wanted. When a page ends the log, <paramref name="atEnd"/> gets its
    /// position and last line number, so live lines continue from there.
    /// </summary>
    internal static async Task ReadHistory(IHostClient host,RunLines target,Func<Action,Task<bool>> deliver,
        Action<ApiResult,IReadOnlyList<RunLine>> publish,CancellationToken ct,Action<long,long>? atEnd=null)
    {
        if(ct.IsCancellationRequested) return;
        long ordinal=0;
        void Publish(ApiResult result) {
            var page=result.IsOk() || result.Status==ApiResult.Malformed ? ApiExchange.Optional<LinePage>(result) : null;
            var rows=page?.Items.Select(row=>new RunLine(++ordinal,target.Pair,target.Log,row.At,row.Event)).ToArray()??[];
            publish(result.IsOk() && page==null ? new(ApiResult.Malformed) : result,rows);
            if(result.IsOk() && page is {Next:null}) atEnd?.Invoke(page.Position,ordinal);
        }
        ApiResult last;
        try { last=await host.ReadLines(target,ct,page=>deliver(()=>Publish(new(ApiResult.Ok,page)))).ConfigureAwait(false); }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { return; }
        catch(Exception error) {
            await deliver(()=>publish(new(ApiResult.Unavailable,Reason:LogFiles.Report(nameof(LogReader),error)),[])).ConfigureAwait(false);
            return;
        }
        await deliver(()=>Publish(last)).ConfigureAwait(false);
    }

    /// <summary>Reads one log over an open pipe: hands each intermediate page to <paramref name="more"/> and returns the terminal reply with the last page.</summary>
    internal static async Task<ApiResult> ReadPages(Stream pipe,string? instance,RunLines target,CancellationToken token,Func<LinePage,Task<bool>> more)
    {
        while(true) {
            var result=await ApiExchange.Send(pipe,HostMethods.For<RunLines>(),target,instance,token);
            if(!result.IsOk()) return result;
            var page=ApiExchange.Required<LinePage>(result);
            if(page.Next is not {} next) return result with { Value=page };
            if(next<=target.After) return new(ApiResult.Malformed,page);
            if(!await more(page)) throw new OperationCanceledException();
            target=target with { After=next,End=target.End ?? page.End };
        }
    }

    // One watch owns cancellation, page delivery and cursor advancement; advancing a cursor separately could skip a partially delivered page.
    internal static async Task<Action?> WatchLog(IStructuredHost host,IHostClient source,long generation,RunLines? target,LogReader[] readers,CancellationToken ct,Func<Wake,Task<Action?>>? onWake=null,Action? recover=null,bool followActivity=false) {
        var key=readers.FirstOrDefault()?.Log;
        Action? Recover(string error) {
            if(recover==null) foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],error));
            return recover;
        }
        try {
            long? published = target == null ? null : readers.Min(d => (long?)d.Position);
            while(!ct.IsCancellationRequested) {
                var r=await host.Call(HostMethods.HostWatch,new Watch(generation,target?.Pair,target?.Log,published) {FollowActivity=followActivity},ct);
                if(ct.IsCancellationRequested) return null;
                if(!r.IsOk()) { if(recover==null || r.Status != ApiResult.Unsupported) return Recover(r.ShownReason()??r.Status); return null; }
                var w=ApiExchange.Optional<Wake>(r) ?? throw FolderChangeText.Unusable(ApiResult.Malformed);
                if(target!=null && w.Position!=published && w.Available && w.Position != null) {
                    try {
                        foreach(var group in readers.Where(d => d.Deliver != null).GroupBy(d=>d.Position).Where(g=>g.Key!=w.Position)) {
                            bool Deliver(LinePage page) => DeliverLines(target,group,page,key,ct);
                            var response=await source.ReadLines(target with {After=group.Key,End=w.Position},ct,page=>Task.FromResult(Deliver(page)));
                            if(ct.IsCancellationRequested) return null;
                            if(response.IsOk()) Deliver((LinePage)response.Value!);
                            else {
                                if (response.Status == ApiResult.Malformed && ApiExchange.Optional<LinePage>(response) is { } partial) Deliver(partial);
                                foreach (var reader in group) reader.Deliver?.Invoke(new(key!, [], response.ShownReason() ?? response.Status));
                                readers = readers.Except(group).ToArray();
                            }
                        }
                    } catch(Exception e) when(e is IOException or InvalidDataException or JsonException or TimeoutException) {
                        if(ct.IsCancellationRequested)return null;
                        var reason=LogFiles.Report(nameof(LogReader),e);
                        foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],reason));
                        readers = [];
                    }
                }
                readers = readers.Where(d => d.Log == key && d.Deliver != null).ToArray();
                if (readers.Length == 0) target = null;
                if(w.Closed && target!=null){foreach(var reader in readers)reader.Deliver?.Invoke(new(key!,[],closed:true,position:w.Position));target=null;}
                if(target==null && onWake==null) return null;
                if(target!=null && !w.Available && published!=null) foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],w.Fault??ApiResult.Unavailable));
                published=target!=null && w.Available?readers.Min(d=>d.Position):null;
                if(w.Generation!=generation && onWake!=null && await onWake(w) is {} notify) return notify;
                if (w.Fault != null) {
                    target = null;
                    if (onWake == null) return null;
                }
                generation=w.Generation;
            }
        } catch(Exception e) when(e is IOException or OperationCanceledException or TimeoutException or InvalidDataException or JsonException) { if(!ct.IsCancellationRequested) return Recover(LogFiles.Report(nameof(LogReader),e)); }
        return null;
    }

    private static bool DeliverLines(RunLines target,IEnumerable<LogReader> readers,LinePage page,string? key,CancellationToken ct) {
        if(ct.IsCancellationRequested) return false;
        foreach(var reader in readers) {
            var lines=page.Items.Select(row=>new RunLine(++reader.Ordinal,target.Pair,target.Log,row.At,row.Event){RecordEnd=row.RecordEnd,RecordStart=row.RecordStart}).ToArray();
            reader.Position=page.Position;
            reader.Deliver?.Invoke(new(key!,lines,position:page.Position));
        }
        return true;
    }
}
