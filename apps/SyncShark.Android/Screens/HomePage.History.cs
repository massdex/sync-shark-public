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
        internal List<HistoryRow> Preview;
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
            if(histories.TryGetValue(id,out var prior) && prior.Key==(p.Definition.Name,p.CurrentLog??prior.Key.Log,p.HistoryReadable))continue;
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
        try {
            await HomeHistoryReader.Read(new ScreenHost(token),p,day,period,PreviewCapacity,ui.Snapshot.Generation,(counts,preview)=>{
                read.Counts=counts; read.Preview=preview; Publish();
            },token);
        } catch when(!token.IsCancellationRequested){read.Failed=true;Publish();throw;}
    }
}
