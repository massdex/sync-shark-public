using System;
using System.IO;
using Android.App;
using Android.Views;
using Android.Widget;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Screens;

/// <summary>A full-window phone browser. Only Select or a valid system selection updates the draft.</summary>
internal sealed class PhoneFolderPicker(Activity activity, Action<string> selected)
{
    private Dialog window;
    private View panel;
    private string path;
    private T Field<T>(int id) where T : View => panel.FindViewById<T>(id);

    /// <summary>Requests All files access when needed; call again after Settings returns to select a folder.</summary>
    internal static void Pick(Activity activity, Action<string> selected, string start = null)
    {
        if (!global::Android.OS.Environment.IsExternalStorageManager)
        {
            using var settings = new global::Android.Content.Intent(global::Android.Provider.Settings.ActionManageAppAllFilesAccessPermission,
                global::Android.Net.Uri.Parse("package:" + activity.PackageName));
            activity.StartActivity(settings);
            return;
        }
        new PhoneFolderPicker(activity, selected).Show(start ?? FolderAccess.SharedRoot);
    }

    private void Show(string start)
    {
        window = new Dialog(activity);
        window.RequestWindowFeature((int)WindowFeatures.NoTitle);
        panel = activity.LayoutInflater.Inflate(Resource.Layout.folder_task,null);
        window.SetContentView(panel);
        Field<View>(Resource.Id.folder_search_box).Visibility = ViewStates.Gone;
        Field<View>(Resource.Id.folder_progress).Visibility = ViewStates.Gone;
        var select = Field<Button>(Resource.Id.folder_select);
        select.SetText(Resource.String.picker_select);
        select.Click += (_,_) => Attempt(() => Finish(FolderAccess.DirectoryPath(path)));
        Field<Button>(Resource.Id.folder_up).Click += (_,_) => Browse(Path.GetDirectoryName(path));
        Field<Button>(Resource.Id.folder_cancel).Click += (_,_) => window.Dismiss();
        Field<Button>(Resource.Id.folder_new).Click += (_,_) => NewFolder();
        var list = Field<ListView>(Resource.Id.folder_children);
        list.ItemClick += (_,e) => Browse(Path.Combine(path,list.GetItemAtPosition(e.Position).ToString()));
        if (activity is PairActivity host) BindSystem(host);
        Field<Button>(Resource.Id.folder_up).Enabled = false;
        window.Show();
        window.Window.SetLayout(ViewGroup.LayoutParams.MatchParent,ViewGroup.LayoutParams.MatchParent);
        Browse(start);
        if (path == null && start != FolderAccess.SharedRoot) Browse(FolderAccess.SharedRoot);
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

    private void Browse(string next) => Attempt(() => {
        var resolved = FolderAccess.DirectoryPath(next);
        var names = FolderAccess.Children(resolved);
        path = resolved;
        Field<TextView>(Resource.Id.folder_location).Text = path;
        Field<Button>(Resource.Id.folder_up).Enabled = path != FolderAccess.SharedRoot;
        Field<Button>(Resource.Id.folder_select).Enabled = true;
        Field<TextView>(Resource.Id.folder_message).Text = names.Length == 0 ? activity.GetString(Resource.String.editor_empty) : "";
        Field<ListView>(Resource.Id.folder_children).Adapter = new ArrayAdapter<string>(activity,Resource.Layout.folder_child,names);
    });

    private void NewFolder()
    {
        if (path == null) return;
        PairBrowser.AskName(activity,path,name => {
            string child;
            try { child = FolderAccess.Create(path,name); }
            catch (Exception e) when (StorageError(e)) { return System.Threading.Tasks.Task.FromResult(e.Message); }
            Browse(child);
            return System.Threading.Tasks.Task.FromResult<string>(null);
        });
    }

    private static bool StorageError(Exception e) => e is IOException or UnauthorizedAccessException or Java.IO.IOException or Java.Lang.SecurityException;
    private void Attempt(Action operation)
    {
        try { operation(); }
        catch (Exception e) when (StorageError(e)) { Field<TextView>(Resource.Id.folder_message).Text = e.Message; }
    }
    private void Finish(string chosen) { window.Dismiss(); selected(chosen); }
}
