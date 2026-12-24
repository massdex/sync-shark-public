using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Screens;

/// <summary>The folder page of the phone. Browsing navigates; only ticks change the pair draft. When it closes, the page it was opened over is back.</summary>
internal sealed class PhoneFolderPicker(ScreenActivity ui, Action<bool> closed,Func<string,FolderChild,Action,FolderRow> model,Func<string,Task<FolderChild[]>> children,Func<string,string,Task<ApiResult>> create,Action created,Func<bool> changed)
{
    /// <summary>Whether the folders belong to a pair that already syncs; the page then says what unticking does.</summary>
    internal bool Syncs;
    private readonly FolderQuery current=new(ui);
    private TaskBack back;
    private LinearLayout page; // null once the page is closed
    private View under;
    private string title, path;
    private EditText search;
    private FolderItems items;
    private FolderChild[] entries=[];
    private (bool Reading,string Failed) read;
    private T Field<T>(int id) where T : View => page.FindViewById<T>(id);

    internal void Store(global::Android.OS.Bundle state)
    {
        state.PutString("phonePath",path); state.PutString("phoneQuery",search.Text);
    }

    internal void Show(string start,string query="")
    {
        under=ui.Page.Parent is ScrollView scroll ? scroll : ui.Page; title=ui.Title;
        FolderNavigation.Open(ui,ClientText.Format(ClientKey.ChooseDeviceFolderTitle,ui.GetString(Resource.String.phone)),ui.GetString(Resource.String.picker_storage),Syncs,Finish);
        page=ui.Page;
        back=new TaskBack(Back) { Enabled=true }; ui.OnBackPressedDispatcher.AddCallback(ui,back);
        ui.Navigation.ItemSelected+=Left;
        items=new(page,Browse);
        search=FolderNavigation.Search(page,"",()=>{ ShowRefusal(null); Paint(); });
        Field<View>(Resource.Id.folder_new).Click += (_,_) => NewFolder();
        if (ui is PairActivity host) BindSystem(host);
        Browse(string.IsNullOrEmpty(start)?FolderAccess.SharedRoot:start);
        if(path==null && start!=FolderAccess.SharedRoot) Browse(FolderAccess.SharedRoot);
        if(!string.IsNullOrEmpty(query)) { Field<View>(Resource.Id.folder_search).PerformClick(); search.Text=query; }
    }

    private void BindSystem(PairActivity host)
    {
        var row = Field<View>(Resource.Id.folder_system);
        ListRow.Bind(row,ActivityIcon.Sign(ui,GlyphPaths.External),ui.GetString(Resource.String.picker_system),null);
        row.FindViewById(Resource.Id.row_detail).Visibility = ViewStates.Gone;
        row.Visibility = ViewStates.Visible;
        row.Click += (_,_) => {
            if (!host.OpenSystemPicker())
                ShowRefusal(ui.GetString(Resource.String.request_not_completed));
        };
    }

    internal void ShowRefusal(string message) => Field<TextView>(Resource.Id.folder_message).Text=message;

    internal void Browse(string next)
    {
        string resolved;
        // A folder that cannot be opened leaves the current one on screen and says why.
        try { resolved=FolderAccess.DirectoryPath(next); }
        catch(Exception e) when(InlineFolderLoad.Expected(e)) { ShowRefusal(LogFiles.Report(nameof(FolderChildren),e)); return; }
        path=resolved; entries=[]; read=(true,null); ShowRefusal(null); search.Text="";
        current.Start(Read);
    }
    private async Task Read(CancellationToken token)
    {
        var here=path; var relative=Path.GetRelativePath(FolderAccess.SharedRoot,here);
        Paint();
        FolderNavigation.Crumbs(page,ui.GetString(Resource.String.picker_storage),FolderAccess.SharedRoot,
            here==FolderAccess.SharedRoot?"":relative,Path.Combine,Browse,here:false);
        string failed=null; FolderChild[] rows=[];
        try { rows=children==null?FolderAccess.Children(here).Select(n=>new FolderChild(n,true)).ToArray():await children(here); }
        catch(Exception e) when(InlineFolderLoad.Expected(e)) { failed=LogFiles.Report(nameof(FolderChildren),e); }
        catch(OperationCanceledException) { failed=InlineFolderLoad.General; }
        if(token.IsCancellationRequested) return;
        entries=rows.Where(r=>r.IsFolder).ToArray(); read=(false,failed); Paint();
    }
    internal void Paint() {
        if(path==null) return; // no folder could be opened yet
        var query=search.Text.Trim(); var rows=entries.Where(c=>c.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase))
            .Select(c=>(Child:c,Path:Path.Combine(path,c.Name))).ToArray();
        items.Update(path,path==FolderAccess.SharedRoot?ui.GetString(Resource.String.picker_storage):Path.GetFileName(path),rows,false,model,Paint);
        items.Say(read.Reading,read.Failed,query,()=>Browse(path));
        Field<View>(Resource.Id.folder_new).Enabled=query.Length==0;
    }
    private void NewFolder()
    {
        if (path == null) return;
        PairBrowser.AskName(ui,path,async name => {
            var parent = path; ApiResult reply;
            try { reply = await create(parent,name); }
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
    private void Left(object sender,EventArgs e) { if (page != null && ui.Page != page) Finish(false); }
    private void Finish(bool keep)
    {
        if (page == null) return;
        current.Cancel(); back.Remove(); ui.Navigation.ItemSelected-=Left;
        bool front=ui.Page==page; var frame=(FrameLayout)page.Parent; page=null;
        frame.RemoveAllViews(); frame.AddView(under);
        if (front) { ui.UseBody(frame); ui.Title=title; }
        closed(keep);
    }
}
