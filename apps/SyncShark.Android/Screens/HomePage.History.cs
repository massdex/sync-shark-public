using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

internal sealed partial class HomePage
{
    private static readonly IComparer<RunLine> RecentOrder=Comparer<RunLine>.Create(RunLine.Order);
    // A log rotation replaces only this pair's cursor and contribution to the shared cards.
    private sealed class PairHistory(PairInfo pair,CancellationTokenSource source)
    {
        internal readonly (string Name,string Log,bool Readable) Key=(pair.Definition.Name,pair.CurrentLog,pair.HistoryReadable);
        internal HomeChanges Counts;
        internal List<ActivityEntry> Preview;
        internal bool Failed;
        internal void Stop(){source.Cancel();source.Dispose();}
    }
    private void Reload(){Cancel();day=DateTime.Today;SyncHistory(true);}
    private void SyncHistory(bool reset=false)
    {
        var scope=Scope(shown).ToDictionary(p=>p.Definition.Id);
        bool changed=reset;
        foreach(var id in histories.Keys.Except(scope.Keys).ToArray()){histories[id].Stop();histories.Remove(id);changed=true;}
        foreach(var (id,p) in scope){
            if(histories.TryGetValue(id,out var prior) && prior.Key==(p.Definition.Name,p.CurrentLog,p.HistoryReadable))continue;
            prior?.Stop();changed=true;
            var source=CancellationTokenSource.CreateLinkedTokenSource(ui.Token);var token=source.Token;
            var read=histories[id]=new PairHistory(p,source){Counts=prior?.Counts,Preview=prior?.Preview};
            if(p.HistoryReadable)ui.Run(()=>ReadCounts(p,read,token),token);
        }
        if(changed)Publish();
    }
    private void Publish()
    {
        var reads=histories.Values;
        string fallback=reads.Any(r=>!r.Key.Readable || r.Failed)?T(ClientKey.Unavailable):
            reads.Any(r=>r.Counts==null)?T(ClientKey.HomeCounting):null;
        totals.Update(HomeChanges.Categories.Select(x=>(x.Category,T(x.Label),fallback??reads.Sum(r=>r.Counts[x.Category]).ToString())).ToArray());
        var rows=fallback==null?reads.SelectMany(r=>r.Preview).OrderBy(e=>e.Line,RecentOrder).Take(PreviewCapacity).ToArray():[];
        recent.Update(rows); recentState.Text=fallback??ui.GetString(Resource.String.no_recorded_activity);
        recentState.Visibility=rows.Length==0?ViewStates.Visible:ViewStates.Gone;
    }
    private async Task ReadCounts(PairInfo p,PairHistory read,CancellationToken token)
    {
        var host=new ScreenHost(token);var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));var counts=new HomeChanges(since,until);
        var preview=new List<ActivityEntry>();var capacity=PreviewCapacity;var generation=ui.Snapshot.Generation;var pair=p.Definition.Id;
        (RunLines Query,long Cursor,Action<RunLine> Accept)? live=null;
        try {
            var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair,after,since));
            foreach(var log in logs.Where(l=>l.PreviousUtc==null)){
                var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until);
                var projection=new ActivityHistory<ActivityEntry>(log.Current);
                void Accept(RunLine line){counts.Add(line);
                    var entry=projection.Project(line,ActivityFilter.FileChanges,(l,r)=>new(l,r,p.Definition.Name),e=>preview.Remove(e));
                    if(entry==null || !ActivityFilter.InPeriod(line,entry.Run,since,until))return;
                    line.InsertInto(preview,e=>RunLine.Order(e.Line,line),()=>entry);
                    if(preview.Count>capacity)preview.RemoveAt(capacity);
                }
                long end=await Accumulate(host,q,Accept,token);if(log.Current)live=(q,end,Accept);
            }
            token.ThrowIfCancellationRequested();read.Counts=counts;read.Preview=preview;Publish();
            if(generation is not {} g || live is not {} follow)return;
            var (query,cursor,accept)=follow;
            while(true){
                var wake=ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(SyncShark.Cli.Shared.CommandKeys.HostWatch),new Watch(g,pair,query.Log,cursor)));token.ThrowIfCancellationRequested();
                if(!wake.Available)return;
                if(wake.Position is {} end && end>cursor){cursor=await Accumulate(host,query with {After=cursor,End=end},accept,token);Publish();}g=wake.Generation;
            }
        } catch when(!token.IsCancellationRequested){read.Failed=true;Publish();throw;}
    }
    private static async Task<long> Accumulate(ScreenHost host,RunLines query,Action<RunLine> accept,CancellationToken token)
    {
        long ordinal=query.After;
        while(true){var page=ScreenHost.Value<LinePage>(await host.Call(ScreenHost.Method(nameof(RunLines)),query));token.ThrowIfCancellationRequested();
            foreach(var line in page.Items)accept(new RunLine(++ordinal,query.Pair,query.Log,line.At,line.Event));
            if(page.Next is not {} next)return page.Position;query=query with {After=next,End=page.End??query.End};
        }
    }
}
