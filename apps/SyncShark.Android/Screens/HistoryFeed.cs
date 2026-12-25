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
    /// <summary>The last answer said that the log is damaged or cannot be opened. A request without an answer about the log throws.</summary>
    internal bool Failed { get; private set; }
    /// <summary>The log got no answer, so a later read can succeed. A damaged log was read up to a line that cannot be shown and answers the same again.</summary>
    internal bool Unread { get; private set; }
    internal async Task Drain()
    {
        while(true) {
            var reply=await host.Request(ScreenHost.Method(nameof(RunLines)),query); token.ThrowIfCancellationRequested();
            Failed=!reply.IsOk(); Unread=Failed && !reply.LogDamaged();
            if(Unread && reply.Status is not (ApiResult.Unreadable or ApiResult.Missing or ApiResult.Invalid))
                throw InlineFolderLoad.Refused(reply);
            // A damaged log still answers with the good lines before the damage.
            var page=Failed?ApiExchange.Optional<LinePage>(reply):ScreenHost.Value<LinePage>(reply.Value);
            if(page==null)return;
            foreach(var item in page.Items) accept(new RunLine(++sequence,query.Pair,query.Log,item.At,item.Event));
            query=query with {After=page.Next??page.Position,End=page.End??query.End};
            if(Failed || !page.Next.HasValue)return;
        }
    }
    internal Task Follow(Action publish) =>
        ActivityReader.FollowLog(query.Pair,query.Log,
            async (w,_)=>ScreenHost.Value<Wake>(await host.Call(ScreenHost.Method(CommandKeys.HostWatch),w)),
            ()=>query.After,async (end,closed)=>{
                if(end>query.After){
                    query=query with {End=end};
                    await Drain();
                    publish();
                }
                return !Failed && !closed;
            },error=>throw InlineFolderLoad.Refused(new(error)),token);
}
