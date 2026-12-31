using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Tracks one Home subscription and combines the selected pairs' contributions.</summary>
internal sealed class HomeHistoryReader(PairInfo pair,CancellationTokenSource source)
{
    private static readonly IComparer<RunLine> RecentOrder=Comparer<RunLine>.Create(RunLine.Order);
    // A log rotation replaces only this pair's cursor and contribution to the shared cards.
    private readonly (PairDef Definition,string? Log,bool Readable) Key=(pair.Definition,pair.CurrentLog,pair.HistoryReadable);
    // The arrivals of another device up to which the pair was read.
    private int Arrivals;
    private HomeChanges? Counts;
    private List<HistoryRow>? Preview;
    // The last read ended with a part missing; the next status update reads the pair again.
    private bool Failed;
    // Part of the period is missing: a log in it is damaged or got no answer.
    private bool Partial;
    private void Stop(){source.Cancel();source.Dispose();}
    internal static void Cancel(Dictionary<string,HomeHistoryReader> histories)
    {
        foreach(var read in histories.Values)read.Stop();
        histories.Clear();
    }
    /// <summary>Reads the pairs that have something new. Of another device they are read as one group, whose end is given back: it shows them once, after the last read.</summary>
    internal static Task Sync(HomePage page,Main ui,Dictionary<string,HomeHistoryReader> histories,
        IEnumerable<PairInfo> pairs,DateTime day,string period,bool changed)
    {
        var away=ui.Away; bool anew=changed;
        var group=new List<(CancellationToken Token,Task Read)>();
        var scope=pairs.ToDictionary(p=>p.Definition.Id);
        foreach(var id in histories.Keys.Except(scope.Keys).ToArray()){histories[id].Stop();histories.Remove(id);changed=true;}
        foreach(var (id,p) in scope){
            // An update of the live activity alone keeps the definition object of the last status, so it does not repeat a failed read.
            if(histories.TryGetValue(id,out var prior) && prior.Arrivals==(away?.Arrivals ?? 0) && (!prior.Failed || ReferenceEquals(prior.Key.Definition,p.Definition)) &&
                (prior.Key.Definition.Name,prior.Key.Log,prior.Key.Readable)==(p.Definition.Name,p.CurrentLog??prior.Key.Log,p.HistoryReadable))continue;
            prior?.Stop();changed=true;
            var source=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);var token=source.Token;
            var read=histories[id]=new HomeHistoryReader(p,source){Arrivals=away?.Arrivals ?? 0,Counts=prior?.Counts,Preview=prior?.Preview,Partial=prior?.Partial==true};
            if(!p.HistoryReadable)continue;
            if(away==null)ui.Run(()=>read.ReadCounts(page,ui,p,day,period,()=>Publish(page,ui,histories),token),token);
            else group.Add((token,read.ReadCounts(page,ui,p,day,period,()=>{},token)));
        }
        // What stands on screen stays until the whole group is here. A new page says that it counts, unless the group has already shown itself.
        var settled=group.Count==0 ? Task.CompletedTask : Settle(page,ui,histories,group);
        if(changed && (group.Count==0 || anew && !settled.IsCompleted))Publish(page,ui,histories);
        return settled;
    }
    // One pair that fails is marked as such and does not hold back the others. A group that was replaced or left shows nothing.
    private static async Task Settle(HomePage page,Main ui,Dictionary<string,HomeHistoryReader> histories,List<(CancellationToken Token,Task Read)> group)
    {
        Exception? failure=null;
        foreach(var (token,read) in group) {
            try { await read; }
            catch(System.OperationCanceledException) when(token.IsCancellationRequested) { }
            catch(Exception error) when(InlineFolderLoad.Expected(error)) { failure??=error; }
        }
        if(group.Any(part=>part.Token.IsCancellationRequested))return;
        Publish(page,ui,histories);
        if(failure!=null)ui.Run(()=>Task.FromException(failure));
    }
    private async Task ReadCounts(HomePage page,Main ui,PairInfo p,DateTime day,string period,Action publish,CancellationToken token)
    {
        try {
            var device=ui.Away?.Device;
            await Read(device==null?new ScreenHost(token):ui.Host.With(token),p,day,period,page.PreviewCapacity,ui.Snapshot.Generation!=null,(counts,preview,partial)=>{
                // Only the first answer of a read ends the message of a failure before it.
                if(Partial && Counts!=counts) {
                    if(ui.FindViewById<global::Android.Widget.TextView>(Resource.Id.screen_message)!.Text==global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.RequestFailed)) ui.Message(null);
                }
                Counts=counts; Preview=preview; Failed=Partial=partial;
                publish();
            },token,device);
        } catch when(!token.IsCancellationRequested){Failed=Partial=true;publish();throw;}
    }
    // A pair that cannot be read leaves the other pairs' numbers and rows, and its own last ones, on screen with a note.
    private static void Publish(HomePage page,Main ui,Dictionary<string,HomeHistoryReader> histories)
    {
        var read=histories.Values.Where(r=>r.Counts!=null).ToArray();
        bool Unread(HomeHistoryReader r)=>!r.Key.Readable || r.Partial;
        bool counting=histories.Values.Any(r=>r.Counts==null && !Unread(r)), partial=histories.Values.Any(Unread);
        bool empty=(counting || partial) && read.Length==0;
        string? note=counting?ClientText.Get(ClientKey.HomeCounting):partial?ClientText.Get(empty?ClientKey.Unavailable:ClientKey.HomePartial):null;
        string Value(int category)=>string.Join(ui.GetString(Resource.String.row_separator),
            new[]{empty?null:read.Sum(r=>r.Counts?[category]).ToString(),note}.Where(part=>part!=null));
        var values=HomeChanges.Categories.Select(x=>(x.Category,ClientText.Get(x.Label),Value(x.Category))).ToArray();
        var rows=empty?[]:read.SelectMany(r=>r.Preview ?? []).OrderBy(e=>e.Line,RecentOrder).Take(page.PreviewCapacity).ToArray();
        page.Publish(values,rows,note);
    }
    internal static async Task Read(ScreenHost host,PairInfo p,DateTime day,string period,int capacity,bool follow,
        Action<HomeChanges,List<HistoryRow>,bool> publish,CancellationToken token,DeviceInfo? device=null)
    {
        var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));var counts=new HomeChanges(since,until);
        var preview=new List<HistoryRow>();var pair=p.Definition.Id;
        HistoryFeed? live=null; bool partial=false, answered=false;
        var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair,after,since.ToUniversalTime(),device?.Account,device?.Id),
            device==null ? null : ()=>partial=true);
        foreach(var log in logs) {
            if(log.PreviousUtc!=null)continue;
            var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until) with {Account=device?.Account,Device=device?.Id};
            var projection=new ActivityHistory<HistoryRow>(log.Current);
            Func<RunLine,RunHistory?,HistoryRow> create=(l,r)=>new(l,r,p.Definition.Name);
            void Accept(RunLine line){answered=true;counts.Add(line);
                projection.Accept(line,ActivityFilter.FileChanges,since,until,preview,capacity,e=>e.Line,create,_=>true);
            }
            var feed=new HistoryFeed(host,q,Accept,token);
            await feed.Drain();
            answered|=!feed.Failed;
            if(log.Current) live=feed; else partial|=feed.Failed;
        }
        void Show()=>publish(counts,preview,partial || live?.Failed==true);
        token.ThrowIfCancellationRequested();
        if(!answered && logs.Count!=0 && (partial || live!=null)) throw new InvalidOperationException();
        Show();
        if(follow && live!=null) await live.Follow(Show);
    }
}
