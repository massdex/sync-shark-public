using System.Text.Json;

namespace Massdex.SyncShark.Desktop.Host;

internal sealed class LogReader
{
    internal string? Log; internal long Position,Ordinal; internal Action<LiveLinesEventArgs>? Deliver;
    internal Func<Wake,CancellationToken,Task>? Wake;
    internal void Select(string? log,long position,long ordinal) { Log=log; Position=position; Ordinal=ordinal; }

    // One watch owns cancellation, page delivery and cursor advancement; advancing a cursor separately could skip a partially delivered page.
    internal static async Task<Action?> WatchLog(IStructuredHost host,IHostClient source,long generation,RunLines? target,LogReader[] readers,CancellationToken ct,Func<Wake,Task<Action?>>? onWake=null,Action? recover=null,bool? followActivity=null) {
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
                var w=ApiExchange.Optional<Wake>(r) ?? throw new InvalidDataException(ApiResult.Malformed);
                var history = readers.FirstOrDefault(d => d.Wake != null);
                if (target != null && history?.Wake is { } receive && w.Available &&
                    (w.Closed || w.Fault != null || w.Position != history.Position)) {
                    await receive(w, ct);
                    if (ct.IsCancellationRequested) return null;
                }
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
                        foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],e.Message));
                        readers = readers.Where(d => d.Wake != null).ToArray();
                    }
                }
                readers = readers.Where(d => d.Log == key && (d.Deliver != null || d.Wake != null)).ToArray();
                if (readers.Length == 0) target = null;
                if(w.Closed && target!=null){foreach(var reader in readers)reader.Deliver?.Invoke(new(key!,[],closed:true,position:w.Position));target=null;}
                if(target==null && onWake==null) return null;
                if(target!=null && !w.Available && published!=null) foreach(var reader in readers) reader.Deliver?.Invoke(new(key!,[],w.Fault??ApiResult.Unavailable));
                published=target!=null && w.Available?readers.Min(d=>d.Position):null;
                if(w.Generation!=generation && onWake!=null && await onWake(w) is {} notify) return notify;
                if (history != null && history.Log != key && !readers.Any(d => d.Deliver != null)) return null;
                if (w.Fault != null && (w.Available || history == null)) {
                    target = null;
                    if (onWake == null) return null;
                }
                generation=w.Generation;
            }
        } catch(Exception e) when(e is IOException or OperationCanceledException or TimeoutException or InvalidDataException or JsonException) { if(!ct.IsCancellationRequested) return Recover(e.Message); }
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
