using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Reads one pair's period totals and follows its active log cursor.</summary>
internal static class HomeHistoryReader
{
    internal static async Task Read(PairInfo p,DateTime day,string period,int capacity,long? generation,
        Action<HomeChanges,List<ActivityEntry>> publish,CancellationToken token)
    {
        var host=new ScreenHost(token);var (since,until)=ActivityFilter.Bounds(day,ActivityFilter.Days(period));var counts=new HomeChanges(since,until);
        var preview=new List<ActivityEntry>();var pair=p.Definition.Id;
        HistoryFeed live=null;
        foreach(var log in await HistoryFeed.Logs(host,p,null,since)) {
            var q=ActivityFilter.PeriodRead(pair,log.Log,ActivityFilter.FileChanges,since,until);
            var projection=new ActivityHistory<ActivityEntry>(log.Current);
            void Accept(RunLine line){counts.Add(line);
                var entry=projection.Project(line,ActivityFilter.FileChanges,(l,r)=>new(l,r,p.Definition.Name),e=>preview.Remove(e));
                if(entry==null || !ActivityFilter.InPeriod(line,entry.Run,since,until))return;
                line.InsertInto(preview,e=>RunLine.Order(e.Line,line),()=>entry);
                if(preview.Count>capacity)preview.RemoveAt(capacity);
            }
            var feed=new HistoryFeed(host,q,log.Current,Accept,token);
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
