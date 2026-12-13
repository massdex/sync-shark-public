using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns the forward byte cursor for one selected log, from its first page through live appends.</summary>
internal sealed class HistoryFeed(ScreenHost host,RunLines query,bool current,Action<RunLine> accept,CancellationToken token)
{
    private long sequence;
    private bool next,following;
    internal bool Failed { get; private set; }
    internal bool More => next && !following;
    internal bool CanFollow => current && !next && !following && !Failed;

    internal static async Task<IEnumerable<RunInfo>> Logs(ScreenHost host,PairInfo pair,string selected,DateTimeOffset since)
    {
        if(selected!=null) return [new RunInfo(selected,default,pair.CurrentLog==selected)];
        var logs=await host.Rows<RunInfo>(ScreenHost.Method(nameof(RunList)),after=>new RunList(pair.Definition.Id,after,since));
        return logs.Where(log=>log.PreviousUtc==null);
    }
    internal async Task Page()
    {
        var reply=await host.Request(ScreenHost.Method(nameof(RunLines)),query); token.ThrowIfCancellationRequested();
        if(!reply.IsOk()){Failed=true;next=false;return;}
        var page=ScreenHost.Value<LinePage>(reply.Value);
        foreach(var item in page.Items) accept(new RunLine(++sequence,query.Pair,query.Log,item.At,item.Event));
        next=page.Next.HasValue;
        query=query with {After=page.Next??page.Position,End=page.End??query.End};
    }
    internal async Task Drain()
    {
        do {await Page();} while(next);
    }
    internal async Task Follow(long generation,Action publish)
    {
        following=true;
        bool available=true;
        while(!token.IsCancellationRequested) {
            var wake=ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch),new Watch(generation,query.Pair,query.Log,available?query.After:null)));
            token.ThrowIfCancellationRequested(); generation=wake.Generation; available=wake.Available;
            if(!available) continue; // a pause, save or restart can leave this log without a writer; keep watching with no position and resume from the read cursor when the writer returns
            if(wake.Position is not {} end || end<query.After){Failed=true;publish();return;}
            if(end>query.After){query=query with {End=end}; await Drain(); publish(); if(Failed) return;}
            // A closed log has no later appends: its final position was read above.
            if(wake.Closed) return;
        }
    }
}
