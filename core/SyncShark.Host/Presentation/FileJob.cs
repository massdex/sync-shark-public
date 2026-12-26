using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host.Presentation;

/// <summary>
/// One action on selected files: it matches each outcome to its item and keeps the totals, the problems and what Retry sends again.
/// Only a failed item can be sent again; an unknown one may have happened. <paramref name="linked"/> takes the links of one run together
/// and answers whether it did: a link that was not taken is a failed item.
/// <paramref name="ended"/> runs once after each run.
/// </summary>
public sealed class FileJob(string method,Func<IFileSelection,Func<JsonElement,Task>,CancellationToken,Task<ApiResult>> send,Func<IReadOnlyList<string>,ApiResult> linked,Action ended)
{
    private CancellationTokenSource? active;
    private int done,failed,unknown,cancelled;
    private readonly LinkedList<(ItemOutcome Outcome,IFileSelection? Retry)> problems=new();
    /// <summary>One more item has its outcome.</summary>
    public event Action? Counted;
    /// <summary>A run started or ended.</summary>
    public event Action? Changed;
    /// <summary>Whether a run is unfinished.</summary>
    public bool Running=>active!=null;
    /// <summary>What Retry sends, one request for each failed item.</summary>
    public IReadOnlyList<IFileSelection> Retryable=>problems.Select(p=>p.Retry).OfType<IFileSelection>().ToArray();
    /// <summary>Whether a failed item can be sent again.</summary>
    public bool CanRetry=>active==null && problems.Any(p=>p.Retry!=null);
    /// <summary>The totals behind the action's name.</summary>
    public string Totals(string name)=>ClientText.Format(ClientKey.FilesActionTotals,name,done,failed,unknown,cancelled);
    /// <summary>The path and reason of each problem, one per line.</summary>
    public string Problems=>string.Join(Environment.NewLine,problems.Select(p=>ClientText.Format(ClientKey.FilesProblem,Shown(p.Outcome.Path,p.Outcome.Destination),p.Outcome.Reason??p.Outcome.Status)));
    /// <summary>What the user reads for an item: its path, or the name it gets in Dropbox when an upload knows it only by the address that another app gave. Neither a path on the device nor one in Dropbox holds the delimiter of an address.</summary>
    internal static string Shown(string path,string? destination)=>destination!=null && path.Contains(Uri.SchemeDelimiter,StringComparison.Ordinal) ? global::SyncShark.Core.Contracts.PathNames.Name(destination) : path;
    /// <summary>Cancels unfinished work.</summary>
    public void Cancel()=>active?.Cancel();
    /// <summary>Sends <paramref name="request"/>, or each failed item again when there is none.</summary>
    public async Task Run(IFileSelection? request=null){using var stop=new CancellationTokenSource();active=stop;Changed?.Invoke();
        var before = (done,failed,unknown,cancelled);
        var links=new List<(string Url,Action<ApiResult> Count)>();
        LogFiles.Start(method);
        try {
            if(request!=null)await Send(request,links,stop.Token);
            else {var node=problems.First;var count=problems.Count;
                while(node!=null && count-->0 && !stop.IsCancellationRequested){var item=node;node=node.Next;
                    if(item.Value.Retry is not {} pending)continue;
                    problems.Remove(item);failed--;before.failed--;await Send(pending,links,stop.Token);
                }
            }
            if(links.Count>0){
                ApiResult taken;
                try {taken=linked(links.Select(link=>link.Url).ToArray());}
                catch(Exception e) when(e is not OutOfMemoryException){taken=new(ApiResult.Unknown,Reason:LogFiles.Report(method,e));}
                foreach(var link in links)link.Count(taken);
            }
            ended();
        } finally {
            LogFiles.Summary(method,done-before.done,failed-before.failed,
                stop.IsCancellationRequested ? LogFiles.Stopped : null,unknown-before.unknown,cancelled-before.cancelled);
            active=null;Changed?.Invoke();
        }
    }
    private async Task Send(IFileSelection request,List<(string Url,Action<ApiResult> Count)> links,CancellationToken ct){
        var remaining=Enumerable.Range(0,request.Count).GroupBy(request.PathAt,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>new Queue<int>(g),StringComparer.Ordinal);
        var made=new List<(string Url,Action<ApiResult> Count)>();
        const int notSelected=-1, singleItem=1; // Retry only the one matching selection entry.
        void Accept(ItemOutcome outcome){
            int index=notSelected;
            if(remaining.TryGetValue(outcome.Path,out var indexes) && indexes.Count>0)index=indexes.Dequeue();
            if(request is ItemUpload picked && index!=notSelected)outcome=outcome with {Destination=outcome.Destination??picked.Items[index].To};
            if(request is ItemLink && outcome.IsOk() && outcome.Value is JsonElement {ValueKind:JsonValueKind.String} url)
                made.Add((url.GetString()!,taken=>Count(taken.IsOk()?outcome:new(outcome.Path,ApiResult.Failed,taken.ShownReason()),index)));
            else Count(outcome,index);
        }
        void Count(ItemOutcome outcome,int index){
            IFileSelection? retry=null;
            switch(outcome.Status){
                case ApiResult.Ok:done++;break;
                case ApiResult.Failed: failed++;
                    if(request is ItemUpload upload && outcome.Destination is {} to)retry=new ItemUpload(upload.Account,[new(outcome.Path,to,index==notSelected?null:upload.Items[index].IfRev)]);
                    else if(index>=0)retry=request.Slice(index,singleItem);break;
                case ApiResult.Cancelled:cancelled++;break;
                default:unknown++;outcome=outcome with {Status=ApiResult.Unknown};break;
            }
            if(!outcome.IsOk())problems.AddLast((outcome with {Value=null},retry));
            Counted?.Invoke();
        }
        ApiResult reply;
        try {
            reply=await send(request,json=>{Accept(json.Deserialize<ItemOutcome>(ApiExchange.Reply)??throw new InvalidDataException(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.RequestFailed)));return Task.CompletedTask;},ct);
            links.AddRange(made);
        } catch(Exception e) when(e is not OutOfMemoryException){reply=new(ApiResult.Unknown,Reason:LogFiles.Report(method,e));foreach(var link in made)link.Count(reply);}
        foreach(var i in remaining.Values.SelectMany(q=>q).ToArray())Accept(new(request.PathAt(i),reply.NothingDone()?ApiResult.Failed:ApiResult.Unknown,reply.ShownReason()));
    }
}
