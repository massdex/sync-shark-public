using System.Collections.ObjectModel;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Text;
namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel
{
    /// <summary>File operations shown in the activity list.</summary>
    public ObservableCollection<FileAction> Actions {get;}=[];
    private async Task RunAction<T>(T request) where T:class,IFileSelection {
        var action=new FileAction(this,HostMethods.For<T>());Actions.Add(action);await action.Run(request);
    }
    /// <summary>Tracks progress, failures and commands for one file operation.</summary>
    public sealed class FileAction : ViewModelBase
    {
        private readonly FilesViewModel page; private readonly string method;
        private CancellationTokenSource? active;
        private int done,failed,unknown,cancelled;
        private readonly LinkedList<(ItemOutcome Outcome,IFileSelection? Retry)> problems=new();
        /// <summary>Displays totals for completed, failed, unknown and cancelled items.</summary>
        public string Title=>ClientText.Format(ClientKey.FilesActionTotals,method,done,failed,unknown,cancelled);
        /// <summary>Displays the path and reason for each reported problem.</summary>
        public string Problems=>string.Join(Environment.NewLine,problems.Select(p=>ClientText.Format(ClientKey.FilesProblem,p.Outcome.Path,p.Outcome.Reason??p.Outcome.Status)));
        /// <summary>Cancels unfinished work.</summary>
        public AsyncRelayCommand Cancel {get;}
        /// <summary>Retries the failed items.</summary>
        public AsyncRelayCommand Retry {get;}
        /// <summary>Removes this operation from the activity list.</summary>
        public AsyncRelayCommand Dismiss {get;}
        internal FileAction(FilesViewModel page,string method){
            this.page=page;this.method=method;
            Cancel=Command(()=>active?.Cancel(),()=>active!=null);Dismiss=Command(()=>page.Actions.Remove(this),()=>active==null);
            Retry=Command(()=>Run(),()=>active==null && problems.Any(p=>p.Retry!=null));
        }
        private void Changed(){OnPropertyChanged(nameof(Title));OnPropertyChanged(nameof(Problems));Cancel.RaiseCanExecuteChanged();Retry.RaiseCanExecuteChanged();Dismiss.RaiseCanExecuteChanged();}
        internal async Task Run(IFileSelection? request=null){using var stop=new CancellationTokenSource();active=stop;Changed();
            var before = (done,failed,unknown,cancelled);
            global::SyncShark.Cli.Shared.LogFiles.Start(method);
            try {
                if(request!=null)await Send(request,stop.Token);
                else {var node=problems.First;var count=problems.Count;
                    while(node!=null && count-->0 && !stop.IsCancellationRequested){var item=node;node=node.Next;
                        if(item.Value.Retry is not {} pending)continue;
                        problems.Remove(item);failed--;before.failed--;await Send(pending,stop.Token);
                    }
                }
                page.Reload();
            } finally {
                global::SyncShark.Cli.Shared.LogFiles.Summary(method,done-before.done,failed-before.failed,
                    stop.IsCancellationRequested ? global::SyncShark.Cli.Shared.LogFiles.Stopped : null,unknown-before.unknown,cancelled-before.cancelled);
                active=null;Changed();
            }
        }
        private async Task Send(IFileSelection request,CancellationToken ct){
            var remaining=Enumerable.Range(0,request.Count).GroupBy(request.PathAt,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>new Queue<int>(g),StringComparer.Ordinal);
            var links=new List<string>();
            void Accept(ItemOutcome outcome){
                const int notSelected=-1, singleItem=1; // Retry only the one matching selection entry.
                IFileSelection? retry=null;int index=notSelected;
                if(remaining.TryGetValue(outcome.Path,out var indexes) && indexes.Count>0)index=indexes.Dequeue();
                switch(outcome.Status){
                    case ApiResult.Ok:done++;if(request is ItemLink && outcome.Value is JsonElement {ValueKind:JsonValueKind.String} url)links.Add(url.GetString()!);break;
                    case ApiResult.Failed: failed++;
                        if(request is ItemUpload upload && outcome.Destination is {} to)retry=new ItemUpload(upload.Account,[new(outcome.Path,to,index==notSelected?null:upload.Items[index].IfRev)]);
                        else if(index>=0)retry=request.Slice(index,singleItem);break;
                    case ApiResult.Cancelled:cancelled++;break;
                    default:unknown++;outcome=outcome with {Status=ApiResult.Unknown};break;
                }
                if(!outcome.IsOk())problems.AddLast((outcome with {Value=null},retry));
                OnPropertyChanged(nameof(Title));
            }
            try {
                var reply=await page.host.StreamAsync(method,(object)request,json=>{Accept(json.Deserialize<ItemOutcome>(ApiExchange.Reply)??throw new InvalidDataException());return Task.CompletedTask;},ct);
                foreach(var i in remaining.Values.SelectMany(q=>q).ToArray())Accept(new(request.PathAt(i),reply.Status is ApiResult.Invalid or ApiResult.Absent or ApiResult.NotReady or ApiResult.Unsupported?ApiResult.Failed:ApiResult.Unknown,reply.ShownReason()));
                if(links.Count>0)page.external.CopyText(string.Join(Environment.NewLine,links));
            } catch(Exception e) when(e is not OutOfMemoryException){foreach(var i in remaining.Values.SelectMany(q=>q).ToArray())Accept(new(request.PathAt(i),ApiResult.Unknown,e.Message));}
        }
    }
}
