using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Reads one pair's period totals and follows its active log cursor.</summary>
internal static class HomeHistoryReader
{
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
