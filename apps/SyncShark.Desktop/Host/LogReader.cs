using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Host;

/// <summary>One display's place in a log, and the one reader of logs: their retained pages, and the lines that follow.</summary>
internal sealed class LogReader
{
    internal RunLines? Target;
    internal long Position,Ordinal;
    internal Action<LiveLinesEventArgs>? Deliver;

    internal void Select(RunLines target,long position,long ordinal)
    {
        Target=target;
        Position=position;
        Ordinal=ordinal;
    }

    /// <summary>
    /// Lists a pair's logs that can hold lines from the time asked on and reads each in turn; a log that ended before the period
    /// holds nothing to show. Returns the failed reply when the listing stopped short, including a continuation that does not advance;
    /// the partial reply when it completed but another device's logs are not all here; null when it completed or was cancelled.
    /// </summary>
    internal static async Task<ApiResult?> ReadLogs(IHostClient host,RunList request,Func<RunInfo,Task> read,CancellationToken ct)
    {
        ApiResult? partial=null;
        do {
            if(ct.IsCancellationRequested) return null;
            var reply=await host.ListLogsAsync(request,ct);
            if(ct.IsCancellationRequested) return null;
            if(reply.Status==ApiResult.Faults.Partial) partial=reply;
            else if(!reply.IsOk()) return reply;
            if(ApiExchange.Optional<Page<RunInfo>>(reply) is not {} page) return new(ApiResult.Malformed);
            foreach(var log in page.Items) {
                if(log.PreviousUtc==null) await read(log);
                if(ct.IsCancellationRequested) return null;
            }
            if(page.Next!=null && string.CompareOrdinal(page.Next,request.After)<=0) return new(ApiResult.Malformed);
            request=request with { After=page.Next };
        } while(request.After!=null);
        return partial;
    }

    // A damaged log's answer carries the good lines before the damage.
    private static LinePage? Lines(ApiResult reply) => reply.IsOk() || reply.LogDamaged() ? ApiExchange.Optional<LinePage>(reply) : null;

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
            var page=Lines(result);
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

    /// <summary>One answer to a wait; a refusal or an unusable answer is a failure, never an end.</summary>
    internal static async Task<Wake> Wait(IStructuredHost host,Watch watch,CancellationToken ct)
    {
        var reply=await host.Call(HostMethods.HostWatch,watch,ct);
        ct.ThrowIfCancellationRequested();
        if(!reply.IsOk()) throw FolderChangeText.Unusable(reply.Status);
        return ApiExchange.Optional<Wake>(reply) ?? throw FolderChangeText.Unusable(ApiResult.Malformed);
    }

    /// <summary>Follows each log for the displays that read it; a log that fails stops only its own displays.</summary>
    internal static void FollowLogs(IStructuredHost host,IHostClient source,IEnumerable<LogReader> displays,CancellationToken ct)
    {
        foreach(var log in displays.Where(d=>d.Deliver!=null).GroupBy(d=>d.Target!)) _=FollowLog(host,source,log.Key,[..log],ct);
    }

    // Displays at one place share one read, and each place moves only with a delivered page, so no partly delivered page is skipped.
    private static async Task FollowLog(IStructuredHost host,IHostClient source,RunLines target,LogReader[] readers,CancellationToken ct)
    {
        void Tell(IEnumerable<LogReader> displays,string error) { foreach(var display in displays) display.Deliver?.Invoke(new(target.Log,[],error)); }
        try {
            await ActivityReader.FollowLog(target.Pair,target.Log,async (watch,token)=>{
                var wake=await Wait(host,watch,token);
                if(!wake.Available && watch.Position!=null) Tell(readers,wake.Fault??ApiResult.Unavailable);
                return wake;
            },()=>readers.Min(d=>d.Position),async (end,closed)=>{
                foreach(var place in readers.GroupBy(d=>d.Position).Where(g=>g.Key!=end).ToArray()) {
                    var reply=await source.ReadLines(target with {After=place.Key,End=end},ct,page=>Task.FromResult(DeliverLines(target,place,page,ct)));
                    ct.ThrowIfCancellationRequested();
                    var last=Lines(reply);
                    if(last!=null) DeliverLines(target,place,last,ct);
                    if(reply.IsOk() && last?.Position>place.Key) continue;
                    Tell(place,reply.IsOk() ? ApiResult.Malformed : reply.ShownReason()??reply.Status);
                    readers=readers.Except(place).ToArray();
                }
                if(closed) foreach(var display in readers) {
                    var deliver=display.Deliver;
                    display.Deliver=null; // An ended log never grows, so the next status read does not ask for it again.
                    deliver?.Invoke(new(target.Log,[],closed:true));
                }
                return !closed && readers.Length!=0;
            },error=>Tell(readers,error),ct);
        }
        catch(Exception) when(ct.IsCancellationRequested) { }
        catch(Exception error) { Tell(readers,LogFiles.Report(nameof(LogReader),error)); }
    }

    private static bool DeliverLines(RunLines target,IEnumerable<LogReader> readers,LinePage page,CancellationToken ct) {
        if(ct.IsCancellationRequested) return false;
        foreach(var reader in readers) {
            var lines=page.Items.Select(row=>new RunLine(++reader.Ordinal,target.Pair,target.Log,row.At,row.Event){RecordEnd=row.RecordEnd,RecordStart=row.RecordStart}).ToArray();
            reader.Position=page.Position;
            reader.Deliver?.Invoke(new(target.Log,lines));
        }
        return true;
    }
}
