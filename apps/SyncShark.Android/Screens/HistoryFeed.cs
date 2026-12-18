using System;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Owns the forward byte cursor for one selected log, from its first page through live appends.</summary>
internal sealed class HistoryFeed(ScreenHost host,RunLines query,Action<RunLine> accept,CancellationToken token)
{
    private long sequence;
    internal bool Failed { get; private set; }
    internal async Task Drain()
    {
        while(true) {
            var reply=await host.Request(ScreenHost.Method(nameof(RunLines)),query); token.ThrowIfCancellationRequested();
            if(!reply.IsOk()){Failed=true;return;}
            var page=ScreenHost.Value<LinePage>(reply.Value);
            foreach(var item in page.Items) accept(new RunLine(++sequence,query.Pair,query.Log,item.At,item.Event));
            query=query with {After=page.Next??page.Position,End=page.End??query.End};
            if(!page.Next.HasValue)return;
        }
    }
    internal Task Follow(long generation,Action publish) =>
        ActivityReader.FollowLog(query.Pair,query.Log,generation,
            async (w,_)=>ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch),w)),
            ()=>query.After,async (end,closed)=>{
                if(end>query.After){
                    query=query with {End=end};
                    await Drain();
                    publish();
                }
                return !Failed && !closed;
            },_=>{Failed=true;publish();},token);
}
