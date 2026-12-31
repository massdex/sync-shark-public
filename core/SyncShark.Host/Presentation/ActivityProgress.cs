using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using static SyncShark.Host.Presentation.ActivityReader;

namespace SyncShark.Host.Presentation;

/// <summary>Keeps the working rows of a page current while a sync runs, by asking the host again after each answer.</summary>
public static class ActivityProgress
{
    /// <summary>One cancellable exchange at a time for the visible selection, including native edge movement; no Display in <paramref name="input"/> means that the page shows a failure and no valid rows, so the first good page is painted whatever its rows are.</summary>
    public static Task<bool> FollowProgress(ref CancellationTokenSource? lifetime,CancellationToken owner,
        Func<(ActivityRequest? Selection,IReadOnlyCollection<PairInfo> Pairs,int Take,int First,int Count,HistoryRow[]? Display,long? Before,bool More)> input,
        Func<string,ActivityRequest,CancellationToken,Task<ApiResult>> send,Action<HistoryRow[],long?,bool> paint,Action failed,ActivityRequest? move=null) {
        if(move==null && lifetime is {IsCancellationRequested:false} && input() is var current && current.Take>0 && Eligible(current.Selection,current.Pairs)) return Task.FromResult(false);
        lifetime?.Cancel();
        lifetime?.Dispose();
        var source=lifetime=CancellationTokenSource.CreateLinkedTokenSource(owner);
        var first=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _=Follow(source,first,input,send,paint,failed,move);
        return first.Task;
    }
    private static bool Eligible(ActivityRequest? q,IReadOnlyCollection<PairInfo> pairs) => q!=null && Current(q.Query) &&
        pairs.Any(p=>Selected(q,p.Definition) && p.Running && p.CurrentLog!=null && p.Activity is {Kind:not (PairActivityKind.Idle or PairActivityKind.WaitForObservations)});
    private static async Task Follow(CancellationTokenSource source,TaskCompletionSource<bool> first,
        Func<(ActivityRequest? Selection,IReadOnlyCollection<PairInfo> Pairs,int Take,int First,int Count,HistoryRow[]? Display,long? Before,bool More)> input,
        Func<string,ActivityRequest,CancellationToken,Task<ApiResult>> send,Action<HistoryRow[],long?,bool> paint,Action failed,ActivityRequest? move) {
        var ct=source.Token;
        bool unreadable=false;
        try {
            while(!ct.IsCancellationRequested) {
                var (selection,pairs,take,at,count,display,before,more)=input();
                if(selection==null || take<=0 || !Eligible(selection,pairs)) {
                    if(before!=null || display==null || display.FirstOrDefault()?.Line.IsWorking==true) paint([],null,false);
                    break;
                }
                IEnumerable<(string,string?)> Logs(IEnumerable<PairInfo> items)=>items.Where(p=>Selected(selection,p.Definition)).Select(p=>(p.Definition.Id,p.CurrentLog));
                var logs=Logs(pairs).ToHashSet();
                var q=new ActivityRequest(ActivityRead.Progress,selection.Query,selection.Account,selection.Pair,Before:move?.Before??before,
                    Take:take,First:at,Count:count,Move:move?.Move);
                var (page,stale,error)=await FetchProgress(q,send,ct);
                ct.ThrowIfCancellationRequested();
                var now=input();
                bool accepted=false;
                if(!stale && now.Selection==selection && now.Display==display && (now.First,now.Count,now.Take,now.Before)==(at,count,take,before) &&
                    logs.SetEquals(Logs(now.Pairs)) && Eligible(selection,now.Pairs)) {
                    if(error!=null && !unreadable) LogFiles.Report(Method,error);
                    accepted=AcceptProgress(page,q,take,logs,more,before,display,paint,failed,ref unreadable);
                }
                first.TrySetResult(accepted);
                move=null;
                await Task.Delay(ActivityFilter.ProgressPeriod,ct);
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) { }
        finally {
            first.TrySetResult(false);
            if(!ct.IsCancellationRequested) source.Cancel();
        }
    }

    private static async Task<(ActivityPage? Page,bool Stale,Exception? Error)> FetchProgress(ActivityRequest q,
        Func<string,ActivityRequest,CancellationToken,Task<ApiResult>> send,CancellationToken ct) {
        ActivityPage? page=null;
        bool stale=false;
        Exception? error=null;
        try {
            if(!Fit(q)) throw new InvalidDataException();
            var result=await send(Method,q,ct);
            stale=result.Status==ApiResult.Faults.Stale;
            if(result.IsOk()) page=ApiExchange.Optional<ActivityPage>(result);
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested) { stale=true; }
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or TimeoutException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.WarningException) { error=e; }
        return (page,stale,error);
    }
    private static bool AcceptProgress(ActivityPage? page,ActivityRequest q,int take,HashSet<(string,string?)> logs,
        bool more,long? before,HistoryRow[]? display,Action<HistoryRow[],long?,bool> paint,Action failed,ref bool unreadable) {
        bool accepted=false;
        if(page?.Rows==null || page.Next?.Action!=ActivityRead.Progress || page.Next.Move!=null || page.Next.Before<=0 || page.Next.Query?.Operations==null || page.Next.Query.Types==null || !SameSelection(page.Next,q) ||
            page.Rows.Length>take || page.Rows.Any(r=>r?.Line?.IsWorking!=true || r.Run!=null || r.Line.Pair==null || r.Line.Log==null || r.Line.Sequence<=0 || r.Line.At!=null) ||
            page.Rows.Zip(page.Rows.Skip(1)).Any(x=>x.First.Line.Sequence<=x.Second.Line.Sequence)) {
            if(!unreadable) failed();
            unreadable=true;
        }
        else if(page.Rows.All(r=>logs.Contains((r.Line.Pair!,r.Line.Log)))) {
            accepted=true;
            if(unreadable || display==null || more!=page.OlderAvailable || before!=page.Next.Before || !display.TakeWhile(r=>r.Line.IsWorking).SequenceEqual(page.Rows)) paint(page.Rows,page.Next.Before,page.OlderAvailable);
            unreadable=false;
        }
        return accepted;
    }
}
