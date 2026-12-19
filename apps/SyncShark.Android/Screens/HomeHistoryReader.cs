using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Tracks one Home subscription and combines the selected pairs' contributions.</summary>
internal sealed class HomeHistoryReader(PairInfo pair,CancellationTokenSource source)
{
    private static readonly IComparer<RunLine> RecentOrder=Comparer<RunLine>.Create(RunLine.Order);
    // A log rotation replaces only this pair's cursor and contribution to the shared cards.
    private readonly (string Name,string Log,bool Readable) Key=(pair.Definition.Name,pair.CurrentLog,pair.HistoryReadable);
    private HomeChanges Counts;
    private List<HistoryRow> Preview;
    private bool Failed;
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
            if(histories.TryGetValue(id,out var prior) && prior.Key==(p.Definition.Name,p.CurrentLog??prior.Key.Log,p.HistoryReadable))continue;
            prior?.Stop();changed=true;
            var source=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);var token=source.Token;
            var read=histories[id]=new HomeHistoryReader(p,source){Counts=prior?.Counts,Preview=prior?.Preview};
            if(p.HistoryReadable)read.ReadCounts(page,ui,histories,p,day,period,token);
        }
        if(changed)Publish(page,histories);
    }
    private void ReadCounts(HomePage page,Main ui,Dictionary<string,HomeHistoryReader> histories,PairInfo p,DateTime day,string period,CancellationToken token) =>
        ui.Run(async ()=>{
            try {
                await Read(new ScreenHost(token),p,day,period,page.PreviewCapacity,ui.Snapshot.Generation,(counts,preview)=>{
                    Counts=counts; Preview=preview; Publish(page,histories);
                },token);
            } catch when(!token.IsCancellationRequested){Failed=true;Publish(page,histories);throw;}
        },token);
    private static void Publish(HomePage page,Dictionary<string,HomeHistoryReader> histories)
    {
        var reads=histories.Values;
        string fallback=reads.Any(r=>!r.Key.Readable || r.Failed)?ClientText.Get(ClientKey.Unavailable):
            reads.Any(r=>r.Counts==null)?ClientText.Get(ClientKey.HomeCounting):null;
        var values=HomeChanges.Categories.Select(x=>(x.Category,ClientText.Get(x.Label),fallback??reads.Sum(r=>r.Counts[x.Category]).ToString())).ToArray();
        var rows=fallback==null?reads.SelectMany(r=>r.Preview).OrderBy(e=>e.Line,RecentOrder).Take(page.PreviewCapacity).ToArray():[];
        page.Publish(values,rows,fallback);
    }
    internal static async Task Read(ScreenHost host,PairInfo p,DateTime day,string period,int capacity,long? generation,
        Action<HomeChanges,List<HistoryRow>> publish,CancellationToken token)
    {
        var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));var counts=new HomeChanges(since,until);
        var preview=new List<HistoryRow>();var pair=p.Definition.Id;
        HistoryFeed live=null;
        var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair,after,since));
        foreach(var log in logs) {
            if(log.PreviousUtc!=null)continue;
            var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until);
            var projection=new ActivityHistory<HistoryRow>(log.Current);
            Func<RunLine,RunHistory,HistoryRow> create=(l,r)=>new(l,r,p.Definition.Name);
            void Accept(RunLine line){counts.Add(line);
                projection.Accept(line,ActivityFilter.FileChanges,since,until,preview,capacity,e=>e.Line,create,_=>true);
            }
            var feed=new HistoryFeed(host,q,Accept,token);
            await feed.Drain();
            if(feed.Failed) throw new InvalidOperationException();
            if(log.Current) live=feed;
        }
        token.ThrowIfCancellationRequested();publish(counts,preview);
        if(generation is {} g && live!=null) await live.Follow(g,()=>{
            if(live.Failed) throw new InvalidOperationException();
            publish(counts,preview);
        });
    }
}
