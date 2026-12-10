using Android.App;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

internal static class FolderPickerTests
{
    internal static void Run(Instrumentation runner,Activity activity)
    {
        string? selected=null;
        using var disk=new TestStorage(activity);
        void Open() => runner.RunOnMainSync(()=>FolderAccess.Pick(activity,path=>selected=path,disk.Root));
        void Tap(int id) { runner.WaitForIdleSync(); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(id)); }
        Open(); Tap(Resource.Id.folder_new);
        const string child="picker-child";
        runner.RunOnMainSync(()=>{
            var input=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<EditText>(Resource.Id.picker_child_name)).Last(v=>v?.IsShown==true);
            input!.Text=child;
        });
        Tap(global::Android.Resource.Id.Button1); Tap(Resource.Id.folder_cancel);
        var target=Path.Combine(disk.Root,child);
        Check.Require(selected==null && Directory.Exists(target),"Cancel changed selection or undid creation");
        Open(); Tap(Resource.Id.folder_select); Check.Require(selected==disk.Root,"Select did not return the visible directory");
        try { FolderAccess.Create(disk.Root,child); throw new InvalidDataException("Existing folder accepted"); }
        catch(IOException e) when(e.Message==activity.GetString(Resource.String.picker_conflict)) { }
        try { FolderAccess.Create(disk.Root,"../outside"); throw new InvalidDataException("Path accepted as child"); }
        catch(ArgumentException) { }
        var primary=global::Android.OS.Environment.ExternalStorageDirectory!.CanonicalPath;
        var tree=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri("com.android.externalstorage.documents","primary:"+Path.GetRelativePath(primary,target));
        Check.Require(FolderAccess.FromTree(tree)==target,"Primary selection did not map to its directory");
        var other=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri("com.android.externalstorage.documents","removable:child");
        try { FolderAccess.FromTree(other); throw new InvalidDataException("Removable tree accepted"); }
        catch(UnauthorizedAccessException) { }
        try { FolderAccess.RequireAvailable(disk.State); throw new InvalidDataException("Private state accepted"); }
        catch(UnauthorizedAccessException) { }
    }
}
