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

/// <summary>A full-window phone browser. Browsing navigates; only ticks change the pair draft.</summary>
internal sealed class PhoneFolderPicker(Activity activity, Action<bool> closed,Func<string,FolderChild,Action,FolderRow> model,Func<string,Task<FolderChild[]>> children,Action created,Func<bool> changed)
{
    private AndroidX.Activity.ComponentDialog window;
    private View panel;
    private string path;
    private EditText search;
    private FolderItems items;
    private FolderChild[] entries=[];
    private T Field<T>(int id) where T : View => panel.FindViewById<T>(id);

    internal void Store(global::Android.OS.Bundle state)
    {
        state.PutString("phonePath",path); state.PutString("phoneQuery",search.Text);
    }

    internal void Show(string start,string query="")
    {
        window = new AndroidX.Activity.ComponentDialog(activity);
        var back = new TaskBack(()=>FolderNavigation.Back(activity,changed,()=>Finish(false))) { Enabled=true };
        window.OnBackPressedDispatcher.AddCallback(back);
        window.SetCanceledOnTouchOutside(false);
        window.RequestWindowFeature((int)WindowFeatures.NoTitle);
        panel = activity.LayoutInflater.Inflate(Resource.Layout.folder_task,null);
        window.SetContentView(panel);
        items=new(panel,Browse);
        search=FolderNavigation.Search(panel,"",Paint);
        Field<View>(Resource.Id.folder_progress).Visibility = ViewStates.Gone;
        FolderNavigation.Actions(panel,Finish);
        Field<View>(Resource.Id.folder_new).Click += (_,_) => NewFolder();
        if (activity is PairActivity host) BindSystem(host);
        window.Show();
        window.Window.SetLayout(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.MatchParent);
        Browse(string.IsNullOrEmpty(start)?FolderAccess.SharedRoot:start);
        if(path==null && start!=FolderAccess.SharedRoot) Browse(FolderAccess.SharedRoot);
        if(!string.IsNullOrEmpty(query)) { panel.FindViewById(Resource.Id.folder_search).PerformClick(); search.Text=query; }
    }

    private void BindSystem(PairActivity host)
    {
        var button = Field<Button>(Resource.Id.folder_system);
        button.Visibility = ViewStates.Visible;
        button.Click += (_,_) => {
            if (!host.OpenSystemPicker(uri => Attempt(() => Browse(FolderAccess.FromTree(uri)))))
                Field<TextView>(Resource.Id.folder_message).SetText(Resource.String.request_not_completed);
        };
        window.DismissEvent += (_,_) => host.ForgetSystemPicker();
    }

    private async void Browse(string next)
    {
        try {
            var resolved=FolderAccess.DirectoryPath(next); path=resolved;
            entries=[]; search.Text=""; Paint();
            var relative=Path.GetRelativePath(FolderAccess.SharedRoot,resolved);
            FolderNavigation.Crumbs(panel,activity.GetString(Resource.String.editor_phone_folder),FolderAccess.SharedRoot,
                resolved==FolderAccess.SharedRoot?"":relative,Path.Combine,Browse);
            var rows=children==null?FolderAccess.Children(resolved).Select(n=>new FolderChild(n,true)).ToArray():await children(resolved);
            if(!window.IsShowing || path!=resolved)return;
            entries=rows.Where(r=>r.IsFolder).ToArray(); Paint();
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
    private void Finish(bool keep) { window.Dismiss(); closed(keep); }
}
