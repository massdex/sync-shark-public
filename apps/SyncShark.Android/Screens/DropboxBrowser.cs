using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Android.Views;
using Android.Widget;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>Walks one Dropbox account: path, search, the one running read and new folders.
/// Its page draws each read through <c>shown</c>, which returns the line above the rows; a null reply means that the read has started, any other that it has ended.</summary>
internal sealed class DropboxBrowser(ScreenActivity ui,string account,Func<string,object,CancellationToken,Func<JsonElement,Task>,Task<ApiResult>> call,
    Func<IReadOnlyList<FolderChild>,string,string,ApiResult,string> shown)
{
    /// <summary>The page's own source for a folder's rows; without it the account is listed.</summary>
    internal Func<string,Task<FolderChild[]>> Children;
    /// <summary>Runs before the read that follows a create, so the page can drop what it has cached.</summary>
    internal Action Created;
    /// <summary>Takes each page of a read as it arrives, on the screen's thread; the page then keeps the rows and <c>shown</c> gets none.</summary>
    internal Action<FolderChild[]> Page;
    /// <summary>The account's name in the path, and the way up from the account. Without it the page shows the folder on screen as its first row.</summary>
    internal (string Account,Action Above)? Top;
    private readonly FolderQuery current = new(ui);
    private View root, create;
    private EditText search;
    private TextView status;
    private string notice;
    internal string Account => account;
    internal string Path { get; private set; }
    /// <summary>The applied search as its page gave it; reads use it trimmed.</summary>
    internal string Query { get; private set; }
    /// <summary>Whether a listing also asks for deleted items; a search never does.</summary>
    internal bool Deleted { get; private set; }

    internal void Show(View root,string start,string query,bool deleted=false)
    {
        this.root=root; Path=(start ?? "").Trim('/'); Query=query ?? ""; Deleted=deleted;
        status=root.FindViewById<TextView>(Resource.Id.folder_message);
        search=root.FindViewById<EditText>(Resource.Id.folder_query);
        create=root.FindViewById(Resource.Id.folder_new);
        create.Click+=(_,_)=>PairBrowser.AskName(ui,FolderPicker.ChosenRoot(Path),CreateChild);
        Refresh();
    }
    internal void Navigate(string path) { Path=path; Query=""; search.Text=""; Refresh(); }
    /// <summary>Reads only when this changes what the last read was for.</summary>
    internal void Search(string text,bool deleted=false)
    {
        if((text,deleted)==(Query,Deleted)) return;
        (Query,Deleted)=(text,deleted); Refresh();
    }
    internal void Refresh() => current.Start(Read);
    internal void Cancel() => current.Cancel();
    /// <summary>Cancels the read and forgets the view.</summary>
    internal void Stop() { root=null; Cancel(); }

    private async Task<string> CreateChild(string name)
    {
        var parent=Path;
        ApiResult result;
        try { result=await call(ScreenHost.Method(nameof(CreateFolder)),new CreateFolder(account,parent,name),ui.Token,null); }
        catch(Exception e) when(InlineFolderLoad.Expected(e) || e is System.OperationCanceledException) {
            if(ui.Token.IsCancellationRequested) return null;
            LogFiles.Report(nameof(CreateFolder),e);
            if(root!=null && !ui.IsDestroyed && parent==Path) Recheck();
            return null;
        }
        if(root==null || ui.IsDestroyed || parent!=Path) return null;
        if(result.Status==ApiResult.Conflict) return ScreenHost.DisplayRefusal(result) ?? ui.GetString(Resource.String.picker_conflict);
        if(result.IsOk()) { Created?.Invoke(); Navigate(ScreenHost.Value<string>(result.Value).Trim('/')); return null; }
        if(result.Status!=ApiResult.Unknown) return ScreenHost.Failure(result);
        // Re-list this exact parent rather than resubmitting an operation with an uncertain outcome.
        Recheck(); return null;
    }
    private void Recheck() { Created?.Invoke(); notice=ui.GetString(Resource.String.picker_uncertain); Refresh(); }

    private async Task Read(CancellationToken token)
    {
        var here=Path; var query=Query.Trim();
        var line=shown([],here,query,null);
        create.Enabled=false;
        FolderNavigation.Crumbs(root,Top?.Account ?? ClientText.Get(ClientKey.DropboxTop),"",here,PathNames.Child,Navigate,Top?.Above,here:Top!=null);
        status.Text=line;
        var rows=new List<FolderChild>(); var operation=query.Length!=0 ? nameof(ItemSearch) : nameof(FolderChildren);
        var screen=TaskScheduler.FromCurrentSynchronizationContext();
        // The host waits for each page. A page whose read was cancelled meanwhile never starts.
        Task Add(JsonElement frame) => Task.Factory.StartNew(()=>{
            var children=ScreenHost.Value<FolderChild[]>(frame);
            if(Page!=null) Page(children); else rows.AddRange(children);
        },token,TaskCreationOptions.None,screen);
        ApiResult result;
        try {
            if(query.Length==0 && Children!=null) {
                rows.AddRange(await Children(here)); result=new ApiResult(ApiResult.Ok);
            } else {
                result=query.Length!=0 ? await call(ScreenHost.Method(nameof(ItemSearch)),FolderPicker.Search(account,FolderPicker.ChosenRoot(here),query),token,Add) :
                    await call(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(null,null,here,Paged:true,Account:account,IncludeDeleted:Deleted ? true : null),token,Add);
                if(result.IsOk()) ScreenHost.Value<FolderCursor>(result.Value);
            }
            if(token.IsCancellationRequested) return;
            if(!result.IsOk() && result.Status!=ApiResult.Partial) {
                var refused=InlineFolderLoad.Refused(result); LogFiles.Report(operation,refused); result=result with { Value=refused.Message };
            }
            line=shown(rows,here,query,result);
            var loaded=result.IsOk(); create.Enabled=loaded && query.Length==0;
            status.Text=loaded && notice!=null ? notice : line;
            if(loaded) notice=null;
        } catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            if(token.IsCancellationRequested) return;
            status.Text=shown([],here,query,new ApiResult(ApiResult.Failed,LogFiles.Report(operation,e)));
        }
    }
}
