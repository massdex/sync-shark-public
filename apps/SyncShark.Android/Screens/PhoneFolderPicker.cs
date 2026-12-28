using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The folder page of the phone. Browsing navigates; only ticks change the pair draft. When it closes, the page it was opened over is back.</summary>
internal sealed class PhoneFolderPicker(ScreenActivity ui, Action<bool> closed,Func<string,FolderChild,Action,FolderRow>? model,Func<string,Task<FolderChild[]>> children,Func<string,string,Task<ApiResult>>? create,Action? created,Func<bool> changed)
{
    /// <summary>Whether the folders belong to a pair that already syncs; the page then says what unticking does.</summary>
    internal bool Syncs;
    /// <summary>The title of the action that needs the folder; null for a folder of a pair, whose page says what the ticks do for sync.</summary>
    internal string? Purpose;
    private readonly FolderQuery current=new(ui);
    // Show sets the four fields that start as null!.
    private TaskBack back=null!;
    private LinearLayout? page; // null once the page is closed
    private View under=null!;
    private string? title, path;
    private EditText search=null!;
    private FolderItems items=null!;
    private FolderChild[] entries=[];
    private (bool Reading,string? Failed) read;
    private T Field<T>(int id) where T : View => page!.FindViewById<T>(id)!;

    internal void Store(global::Android.OS.Bundle state)
    {
        state.PutString("phonePath",path); state.PutString("phoneQuery",search.Text);
    }

    internal void Show(string start,string query="")
    {
        under=ui.Page.Parent is ScrollView scroll ? scroll : ui.Page; title=ui.Title;
        FolderNavigation.Open(ui,Purpose ?? ClientText.Format(ClientKey.ChooseDeviceFolderTitle,ui.GetString(Resource.String.phone)),ui.GetString(Resource.String.picker_storage),Purpose==null ? Syncs : null,Finish);
        page=ui.Page;
        // Over a pair Back goes to the pair page, which knows whether a tap is still being worked out, and that page asks this one.
        back=new TaskBack(Back) { Enabled=ui is not PairActivity }; ui.OnBackPressedDispatcher.AddCallback(ui,back);
        ui.Navigation.ItemSelected+=Left;
        items=new(page,Browse,ui is PairActivity host ? parent=>SystemRow(host,parent) : null);
        search=FolderNavigation.Search(page,"",()=>{ ShowRefusal(null); Paint(); });
        Field<View>(Resource.Id.folder_new).Click += (_,_) => NewFolder();
        Browse(string.IsNullOrEmpty(start)?FolderAccess.SharedRoot:start);
        if(path==null && start!=FolderAccess.SharedRoot) Browse(FolderAccess.SharedRoot);
        if(!string.IsNullOrEmpty(query)) { Field<View>(Resource.Id.folder_search).PerformClick(); search.Text=query; }
    }

    // Android's own picker, below the folders.
    private View SystemRow(PairActivity host,ViewGroup parent)
    {
        var row = ListRow.Create(parent); row.Id = Resource.Id.folder_system;
        ListRow.Bind(row,ActivityIcon.Sign(ui,GlyphPaths.External),ui.GetString(Resource.String.picker_system),null);
        row.FindViewById(Resource.Id.row_detail)!.Visibility = ViewStates.Gone;
        row.Click += (_,_) => {
            if (!host.OpenSystemPicker())
                ShowRefusal(ui.GetString(Resource.String.request_not_completed));
        };
        return row;
    }

    internal void ShowRefusal(string? message) => Field<TextView>(Resource.Id.folder_message).Text=message;

    internal void Browse(string next)
    {
        string resolved;
        // A folder that cannot be opened leaves the current one on screen and says why. The text of a failure can hold its path, so the log gets only the kind, here and in Read.
        try { resolved=FolderAccess.DirectoryPath(next); }
        catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            LogFiles.Result(nameof(FolderChildren),ApiResult.Failed,detail:global::SyncShark.Host.RunLog.FailureTag(e));
            ShowRefusal(e is IOException or UnauthorizedAccessException ? e.Message : InlineFolderLoad.General); return;
        }
        path=resolved; entries=[]; read=(true,null); ShowRefusal(null); search.Text="";
        current.Start(token=>Read(resolved,token));
    }
    private async Task Read(string here,CancellationToken token)
    {
        var relative=Path.GetRelativePath(FolderAccess.SharedRoot,here);
        Paint();
        FolderNavigation.Crumbs(page!,ui.GetString(Resource.String.picker_storage),FolderAccess.SharedRoot,
            here==FolderAccess.SharedRoot?"":relative,Path.Combine,Browse,here:false);
        string? failed=null; FolderChild[] rows=[];
        try { rows=await children(here); }
        catch(Exception e) when(InlineFolderLoad.Expected(e)) {
            LogFiles.Result(nameof(FolderChildren),ApiResult.Failed,detail:global::SyncShark.Host.RunLog.FailureTag(e));
            failed=e is System.ComponentModel.WarningException ? e.Message : InlineFolderLoad.General; // Browse has just checked the folder, so any other failure is taken for one of .NET, whose text can name the path.
        }
        catch(OperationCanceledException) { failed=InlineFolderLoad.General; }
        if(token.IsCancellationRequested) return;
        entries=rows.Where(r=>r.IsFolder).ToArray(); read=(false,failed); Paint();
    }
    private string Query=>search.Text?.Trim() ?? "";
    private (FolderChild Child,string Path)[] Rows(string query)=>[..entries.Where(c=>c.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase)).Select(c=>(c,Path.Combine(path!,c.Name)))];
    /// <summary>Whether the page shows this folder: the one on screen, or a row that the search leaves.</summary>
    internal bool Lists(string folder)=>folder==path || Rows(Query).Any(row=>row.Path==folder);
    internal void Paint() {
        if(path==null) return; // no folder could be opened yet
        var query=Query; var rows=Rows(query);
        items.Update(path,path==FolderAccess.SharedRoot?ui.GetString(Resource.String.picker_storage):Path.GetFileName(path),rows,false,model,Paint);
        items.Say(read.Reading,read.Failed,query,()=>Browse(path));
        Field<View>(Resource.Id.folder_new).Enabled=query.Length==0;
    }
    private void NewFolder()
    {
        if (path == null) return;
        PairBrowser.AskName(ui,path,async name => {
            var parent = path; ApiResult reply;
            try { reply = await (create?.Invoke(parent,name) ?? ui.Host.Request(ScreenHost.Method(nameof(CreateFolder)),new CreateLocalFolder(parent,name))); }
            catch (Exception e) when (InlineFolderLoad.Expected(e) || e is OperationCanceledException) { reply = new(ApiResult.Unknown); }
            if (page == null) return null;
            if (!reply.IsOk() && reply.Status != ApiResult.Unknown) return ScreenHost.Failure(reply);
            created?.Invoke();
            if (reply.IsOk()) Browse(Path.Combine(parent,name));
            else { Browse(parent); ShowRefusal(ui.GetString(Resource.String.picker_uncertain)); }
            return null;
        });
    }

    internal void Back() => FolderNavigation.Back(ui,changed,()=>Finish(false));
    // The buttons at the bottom can bring another page to the front; that ends the choice as Cancel does.
    private void Left(object? sender,EventArgs e) { if (page != null && ui.Page != page) Finish(false); }
    private void Finish(bool keep)
    {
        if (page == null) return;
        current.Cancel(); back.Remove(); ui.Navigation.ItemSelected-=Left;
        bool front=ui.Page==page; var frame=page.Parent as FrameLayout; page=null;
        if (frame != null) { frame.RemoveAllViews(); frame.AddView(under); } // null when another page was drawn over this one
        if (front && frame != null) { ui.UseBody(frame); ui.Title=title; }
        closed(keep);
    }
}
