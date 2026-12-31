using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using SyncShark.Android.Runtime;
using SyncShark.Cli.Shared;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The Files actions of this process. They run in the sync service, so a screen only shows them. Everything here belongs to the main thread.</summary>
internal static class FilesJobs
{
    /// <summary>One action as it is shown. Shown repaints the action where it is on screen and says the text there, if any.</summary>
    internal sealed record Entry(ClientKey Label,string Account,string Name,FileJob Job)
    {
        internal string Totals=>Job.Totals(ClientText.Get(Label));
        internal string? Problems=>Job.Running ? null : Job.Problems;
        internal Action<string?>? Shown;
        /// <summary>The text that came while the action was not on screen; the page says it when it shows the action again.</summary>
        internal string? Unsaid;
    }
    internal static readonly List<Entry> All=[];
    /// <summary>The items that wait for a folder to move or copy them to.</summary>
    internal static (string Account,string Name,LiveItem[] Items,bool Copy)? Waiting;
    /// <summary>An action has ended; true unless it was a link or a download, which change no folder in Dropbox.</summary>
    internal static event Action<bool>? Ended;

    /// <summary>Sends to the service that runs now, and stops when that service stops. Without a service the reply says that nothing was sent.</summary>
    internal static async Task<ApiResult> Request(string method,object input,CancellationToken token,Func<JsonElement,Task>? output)
    {
        var endpoint=SyncService.Api;
        if(!endpoint.IsCompletedSuccessfully || await endpoint is not {} api)
            return new(ApiResult.NotReady,Reason:Application.Context.GetString(Resource.String.host_unavailable));
        using var both=CancellationTokenSource.CreateLinkedTokenSource(token,SyncService.Lifetime);
        return await api.Call(method,input,both.Token,output);
    }
    // Writes the folder that has the path now into the request itself, so that Retry goes to the same one. Otherwise it returns a reply that says that nothing was sent.
    private static async Task<ApiResult?> Locate(ItemMove move,LiveItem to,Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>> call,CancellationToken token)
    {
        ApiResult seen;
        try { seen=await call(ScreenHost.Method(nameof(ItemStat)),new ItemStat(move.Account,Path:to.Path),token,null); }
        catch(Exception e) when(e is not OutOfMemoryException) { seen=new(ApiResult.Failed,Reason:global::SyncShark.Host.RunLog.FailureTag(e)); }
        if(seen.Reason!=null) LogFiles.Result(nameof(ItemStat),seen.Status,detail:seen.Reason);
        if(seen.Status==ApiResult.NotReady || token.IsCancellationRequested) return seen;
        if(!seen.IsOk() || ScreenHost.Value<ItemMetadata>(seen.Value) is not { IsFolder:true,Id.Length:>0 } folder) return new(ApiResult.NotReady,Refusal:TextKey.FilesDestinationUnbound);
        to=to with { Id=folder.Id }; for(int i=0;i<move.Moves.Length;i++) move.Moves[i]=move.Moves[i] with { ToParent=to };
        return null;
    }
    internal static void Start(ClientKey label,string account,string name,IFileSelection request,Func<string,object,CancellationToken,Func<JsonElement,Task>?,Task<ApiResult>> call)
    {
        var main=TaskScheduler.FromCurrentSynchronizationContext(); var method=ScreenHost.Method(request.GetType().Name);
        Entry entry=null!; var job=new FileJob(method,Send,Copy,()=>{}); entry=new(label,account,name,job);
        job.Counted+=()=>entry.Shown?.Invoke(null);
        job.Changed+=()=>{ entry.Shown?.Invoke(null); if(!job.Running) Ended?.Invoke(request is not (ItemLink or ItemDownload)); };
        All.Add(entry); _=job.Run(request);

        async Task<ApiResult> Send(IFileSelection input,Func<JsonElement,Task> output,CancellationToken token)
        {
            var reply=input is ItemMove { Moves:[{ ToParent:{ Id:"" } to },..] } move ? await Locate(move,to,call,token) : null;
            if(reply!=null && token.IsCancellationRequested) {
                for(int i=0;i<input.Count;i++) await output(JsonSerializer.SerializeToElement(new ItemOutcome(input.PathAt(i),ApiResult.Cancelled),JsonSerializerOptions.Web));
                return reply;
            }
            // The host answers on its own threads.
            reply??=await call(method,input,token,frame=>Task.Factory.StartNew(()=>output(frame),CancellationToken.None,TaskCreationOptions.None,main).Unwrap());
            // Not ready means that nothing was sent: no service ran, or a move had no folder to go to. The log keeps that, and the exact reason of any other reply.
            if(reply.Reason==null && reply.Status!=ApiResult.NotReady) return reply;
            LogFiles.Result(method,reply.Status,detail:reply.Reason ?? reply.Refusal?.ToString() ?? "");
            return reply with { Refusal=null,Reason=ScreenHost.DisplayRefusal(reply) ??
                (reply.Status==ApiResult.NotReady ? Application.Context.GetString(Resource.String.host_unavailable) : InlineFolderLoad.General) };
        }
        ApiResult Copy(IReadOnlyList<string> links)
        {
            var clipboard=(ClipboardManager)Application.Context.GetSystemService(Context.ClipboardService)!;
            try { clipboard.PrimaryClip=ClipData.NewPlainText(ClientText.Get(label),string.Join(System.Environment.NewLine,links)); LogFiles.Result(nameof(ClientKey.Copy),ApiResult.Ok); return ApiResult.Success; }
            catch(Java.Lang.RuntimeException error) {
                LogFiles.Result(nameof(ClientKey.Copy),error.GetType().Name);
                var text=Application.Context.GetString(Resource.String.request_not_completed);
                if(entry.Shown is {} shown) shown(text); else entry.Unsaid=string.Format(Application.Context.GetString(Resource.String.pair_action),ClientText.Get(label),text);
                return new(ApiResult.Failed,Reason:text);
            }
        }
    }
}
