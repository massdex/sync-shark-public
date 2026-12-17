using System.Text.Json;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Text;

namespace Massdex.SyncShark.Desktop.ViewModels.Files;

public sealed partial class FilesViewModel
{
    private CancellationTokenSource? active; private bool visible,complete; private string? cursor,status;
    public string? Status {get=>status;private set { SetProperty(ref status,value);OnPropertyChanged(nameof(Reading));OnPropertyChanged(nameof(Empty)); }}
    public bool NeedsConnection=>All && accounts.Rows.Count==0 && !accounts.Reading && accounts.ReadFailure==null;
    public bool Reading=>Status!=null;
    public string? Empty=>Rows.Count>0?null:Status??(HasError?null:All?null:Searching?DesktopText.Format("FilesNoResults",query):DesktopText.Get("FilesEmpty"));
    internal bool Visible=>visible;
    internal void SetVisible(bool value){if(SetProperty(ref visible,value,nameof(Visible))){if(!value)ClearMedia();Restart(resume:true);}}
    internal void AccountsChanged(){if(All && visible) Reload();}
    internal void Reload()=>Restart(false);
    private void Restart(bool resume){active?.Cancel(); active=null;if(!visible)return; var source=new CancellationTokenSource();active=source; _=Read(resume,source);}
    private async Task Read(bool resume,CancellationTokenSource source){var ct=source.Token;try {
        if(All){rows.Clear();rows.Merge(accounts.Rows.Select(r=>new FilesRow(new(r.Facts==null?DesktopText.Get("Unavailable"):r.Title,true),"",r)));Publish();Status=accounts.Reading?DesktopText.Format("FilesReading",Label(Current)):null;ErrorMessage=accounts.ReadFailure;OnPropertyChanged(nameof(NeedsConnection));return;}
        bool list=!resume || !complete;
        while(!ct.IsCancellationRequested) {
            if(list){complete=false; cursor=null; ClearError();Status=Searching?DesktopText.Get("FilesSearching"):DesktopText.Format("FilesReading",Label(Current)); bool first=true;
                void Output(FolderChild[] values){if(ct.IsCancellationRequested)return;
                    if(first)rows.Clear();
                    if(!rows.Merge(FolderPicker.Listable(values).Select(v=>new FilesRow(v,Current.Path))) && !first)return;
                    first=false;
                    Publish();Status=ClientText.Format(ClientKey.FilesSoFar,Rows.Count);}
                var reply=Searching?await host.Stream(FolderPicker.Search(Current.Account,Current.Path,query),Output,ct):await host.Stream(new FolderChildren(null,null,Current.Path,true,Current.Account,ShowDeleted?true:null),Output,ct);
                if(ct.IsCancellationRequested)return;
                if(reply.Status==ApiResult.Absent){if(scope.Length==0 && !All)Visit(new("",""));else {Status=null;ErrorMessage=HostOutcomeText.Display(reply);await accounts.LoadAccounts();}return;}
                if(!reply.IsOk()){Status=null;ErrorMessage=DesktopText.Format(reply.Status==ApiResult.Partial?(Searching?"FilesPartialSearch":"FilesPartial"):"FilesFailure",HostOutcomeText.Display(reply));return;}
                if(first){rows.Clear();Publish();} Status=null;complete=true;cursor=HostOutcomeText.Data<FolderCursor>(reply)?.Cursor; list=false;
            }
            if(Searching || string.IsNullOrEmpty(cursor))return;
            var changes=await host.Stream(new FolderChanges(Current.Account,cursor),items=>{
                if(!ct.IsCancellationRequested){foreach(var item in FolderPicker.Listable(items)) rows.Change(new(item,Current.Path),ShowDeleted); Publish();}},ct);
            if(ct.IsCancellationRequested)return;
            if(changes.Status==ApiResult.Stale){list=true;continue;}
            if(!changes.IsOk()){ErrorMessage=DesktopText.Format("FilesFailure",HostOutcomeText.Display(changes));return;}
            var next=HostOutcomeText.Data<FolderCursor>(changes)??throw new InvalidDataException();cursor=next.Cursor;if(next.Backoff is >0)await Task.Delay(TimeSpan.FromSeconds(next.Backoff.Value),ct);
        }
    }catch(OperationCanceledException) when(ct.IsCancellationRequested){}catch(Exception ex) when(ex is not OutOfMemoryException){if(!ct.IsCancellationRequested){Status=null;ErrorMessage=DesktopText.Format("FilesFailure",ex.Message);}}
    finally{if(active==source)active=null;source.Dispose();}}
    internal async Task<IEnumerable<Thumbnail>> Thumbnails(string[] paths,string size,CancellationToken ct){
        if(paths.Length==0)return [];
        var request=new ItemThumbnails(Current.Account,paths.Distinct(StringComparer.Ordinal).ToArray(),size);
        var staged=new Dictionary<string,Thumbnail>(StringComparer.Ordinal);
        var reply=await host.StreamAsync(HostMethods.For<ItemThumbnails>(),request,frame=>{
            var row=frame.Deserialize<Thumbnail>(ApiExchange.Reply)??throw new InvalidDataException();
            staged[row.Path]=row;
            return Task.CompletedTask;
        },ct);
        ct.ThrowIfCancellationRequested();
        if(!reply.IsOk())throw new IOException(HostOutcomeText.Display(reply));
        return staged.Values;
    }
}
