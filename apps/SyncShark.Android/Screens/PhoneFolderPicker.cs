using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SyncShark.Cli.Shared.Api;
using Android.App;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Screens;

/// <summary>A full-window phone browser. Selecting a root and staging individual folder ticks are separate actions.</summary>
internal sealed class PhoneFolderPicker(Activity activity, Action<string> selected,Func<string,FolderChild,Action,FolderRow> model,Func<string,Task<FolderChild[]>> children,Action created)
{
    private Dialog window;
    private View panel;
    private string path;
    private EditText search;
    private FolderItems items;
    private FolderChild[] entries=[];
    private T Field<T>(int id) where T : View => panel.FindViewById<T>(id);

    /// <summary>Requests All files access when needed; call again after Settings returns to select a folder.</summary>
    internal static void Pick(Activity activity, Action<string> selected, string start = null,
        Func<string,FolderChild,Action,FolderRow> model=null,Func<string,Task<FolderChild[]>> children=null,Action created=null,Action closed=null)
    {
        if (!FolderAccess.Allowed) { FolderAccess.OpenSettings(activity); return; }
        new PhoneFolderPicker(activity,selected,model,children,created).Show(string.IsNullOrEmpty(start)?FolderAccess.SharedRoot:start,closed);
    }

    private void Show(string start,Action closed)
    {
        window = new Dialog(activity);
        window.RequestWindowFeature((int)WindowFeatures.NoTitle);
        panel = activity.LayoutInflater.Inflate(Resource.Layout.folder_task,null);
        window.SetContentView(panel);
        items=new(panel,Browse);
        search=FolderNavigation.Search(panel,"",Paint);
        Field<View>(Resource.Id.folder_progress).Visibility = ViewStates.Gone;
        var select = Field<Button>(Resource.Id.folder_select);
        select.SetText(Resource.String.picker_select);
        select.Click += (_,_) => Attempt(() => Finish(FolderAccess.DirectoryPath(path)));
        Field<Button>(Resource.Id.folder_cancel).Click += (_,_) => window.Dismiss();
        Field<View>(Resource.Id.folder_new).Click += (_,_) => NewFolder();
        if (activity is PairActivity host) BindSystem(host);
        if(closed!=null)window.DismissEvent+=(_,_)=>closed();
        window.Show();
        window.Window.SetLayout(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.MatchParent);
        Browse(start);
        if(path==null && start!=FolderAccess.SharedRoot) Browse(FolderAccess.SharedRoot);
    }

    private void BindSystem(PairActivity host)
    {
        var button = Field<Button>(Resource.Id.folder_system);
        button.Visibility = ViewStates.Visible;
        button.Click += (_,_) => {
            if (!host.OpenSystemPicker(uri => Attempt(() => Finish(FolderAccess.FromTree(uri)))))
                Field<TextView>(Resource.Id.folder_message).SetText(Resource.String.request_not_completed);
        };
        window.DismissEvent += (_,_) => host.ForgetSystemPicker();
    }

    private async void Browse(string next)
    {
        try {
            var resolved=FolderAccess.DirectoryPath(next); path=resolved;
            Field<Button>(Resource.Id.folder_select).Enabled=false; entries=[]; search.Text=""; Paint();
            var relative=Path.GetRelativePath(FolderAccess.SharedRoot,resolved);
            FolderNavigation.Crumbs(panel,activity.GetString(Resource.String.editor_phone_folder),FolderAccess.SharedRoot,
                resolved==FolderAccess.SharedRoot?"":relative,Path.Combine,Browse);
            var rows=children==null?FolderAccess.Children(resolved).Select(n=>new FolderChild(n,true)).ToArray():await children(resolved);
            if(!window.IsShowing || path!=resolved)return;
            entries=rows.Where(r=>r.IsFolder).ToArray(); Field<Button>(Resource.Id.folder_select).Enabled=true; Paint();
        } catch(Exception e) when(StorageError(e) || e is System.ComponentModel.WarningException or InvalidOperationException or OperationCanceledException or System.Text.Json.JsonException) {
            if(window.IsShowing && (path==next || path==null)) Field<TextView>(Resource.Id.folder_message).Text=e.Message;
        }
    }
    private void Paint() {
        var query=search.Text.Trim(); var rows=entries.Where(c=>c.Name.Contains(query,StringComparison.CurrentCultureIgnoreCase))
            .Select(c=>(Child:c,Path:Path.Combine(path,c.Name))).ToArray();
        items.Update(rows,false,model,Paint);
        Field<View>(Resource.Id.folder_new).Enabled=path!=null && query.Length==0;
        Field<TextView>(Resource.Id.folder_message).Text=rows.Length==0?activity.GetString(Resource.String.editor_empty):"";
    }
    private void NewFolder()
    {
        if (path == null) return;
        PairBrowser.AskName(activity,path,name => {
            string child;
            try { child = FolderAccess.Create(path,name); }
            catch (Exception e) when (StorageError(e)) { return System.Threading.Tasks.Task.FromResult(e.Message); }
            created?.Invoke(); Browse(child);
            return System.Threading.Tasks.Task.FromResult<string>(null);
        });
    }

    private static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or Java.IO.IOException or Java.Lang.SecurityException;
    private void Attempt(Action operation)
    {
        try { operation(); }
        catch (Exception e) when (StorageError(e)) { Field<TextView>(Resource.Id.folder_message).Text = e.Message; }
    }
    private void Finish(string chosen) { selected(chosen); window.Dismiss(); }
}
