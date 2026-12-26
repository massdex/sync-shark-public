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
    internal static void Sync(HomePage page,Main ui,Dictionary<string,HomeHistoryReader> histories,
        IEnumerable<PairInfo> pairs,DateTime day,string period,bool changed)
    {
        var scope=pairs.ToDictionary(p=>p.Definition.Id);
        foreach(var id in histories.Keys.Except(scope.Keys).ToArray()){histories[id].Stop();histories.Remove(id);changed=true;}
        foreach(var (id,p) in scope){
            // An update of the live activity alone keeps the definition object of the last status, so it does not repeat a failed read.
            if(histories.TryGetValue(id,out var prior) && (!prior.Failed || ReferenceEquals(prior.Key.Definition,p.Definition)) &&
                (prior.Key.Definition.Name,prior.Key.Log,prior.Key.Readable)==(p.Definition.Name,p.CurrentLog??prior.Key.Log,p.HistoryReadable))continue;
            prior?.Stop();changed=true;
            var source=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);var token=source.Token;
            var read=histories[id]=new HomeHistoryReader(p,source){Counts=prior?.Counts,Preview=prior?.Preview,Partial=prior?.Partial==true};
            if(p.HistoryReadable)read.ReadCounts(page,ui,histories,p,day,period,token);
        }
        if(changed)Publish(page,ui,histories);
    }
    private void ReadCounts(HomePage page,Main ui,Dictionary<string,HomeHistoryReader> histories,PairInfo p,DateTime day,string period,CancellationToken token) =>
        ui.Run(async ()=>{
            try {
                await Read(new ScreenHost(token),p,day,period,page.PreviewCapacity,ui.Snapshot.Generation!=null,(counts,preview,partial)=>{
                    // Only the first answer of a read ends the message of a failure before it.
                    if(Partial && Counts!=counts) {
                        if(ui.FindViewById<global::Android.Widget.TextView>(Resource.Id.screen_message)!.Text==global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.RequestFailed)) ui.Message(null);
                    }
                    Counts=counts; Preview=preview; Failed=Partial=partial;
                    Publish(page,ui,histories);
                },token);
            } catch when(!token.IsCancellationRequested){Failed=Partial=true;Publish(page,ui,histories);throw;}
        },token);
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
        Action<HomeChanges,List<HistoryRow>,bool> publish,CancellationToken token)
    {
        var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));var counts=new HomeChanges(since,until);
        var preview=new List<HistoryRow>();var pair=p.Definition.Id;
        HistoryFeed? live=null; bool partial=false, answered=false;
        var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair,after,since.ToUniversalTime()));
        foreach(var log in logs) {
            if(log.PreviousUtc!=null)continue;
            var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until);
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
        if(!answered && (partial || live!=null)) throw new InvalidOperationException();
        Show();
        if(follow && live!=null) await live.Follow(Show);
    }
}
