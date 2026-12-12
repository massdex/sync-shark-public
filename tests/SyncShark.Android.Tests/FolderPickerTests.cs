using Android.App;
using Android.Views;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using System.Text.Json;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Storage;

namespace SyncShark.Android.Tests;

internal static class FolderPickerTests
{
    internal static void Run(Instrumentation runner,Activity activity)
    {
        bool? kept=null;
        using var disk=new TestStorage(activity);
        void Open() => runner.RunOnMainSync(()=>new PhoneFolderPicker(activity,value=>kept=value,null,null,null,()=>false).Show(disk.Root));
        void Tap(int id) { runner.WaitForIdleSync(); runner.RunOnMainSync(()=>Check.Require(Find<View>(id).PerformClick(),nameof(View.PerformClick))); }
        Open(); Tap(Resource.Id.folder_new);
        const string child="picker-child";
        runner.RunOnMainSync(()=>{
            var input=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<EditText>(Resource.Id.picker_child_name)).Last(v=>v?.IsShown==true);
            input!.Text=child;
        });
        Tap(global::Android.Resource.Id.Button1); Tap(Resource.Id.folder_cancel);
        var target=Path.Combine(disk.Root,child);
        Check.Require(kept==false && Directory.Exists(target),"Cancel changed selection or undid creation");
        Open(); Tap(Resource.Id.folder_search);
        runner.RunOnMainSync(()=>{
            var query=Find<EditText>(Resource.Id.folder_query);query.Text=child;
            var list=Find<LinearLayout>(Resource.Id.folder_children);
            Check.Require(list.ChildCount==1 && list.GetChildAt(0)!.FindViewById<TextView>(Resource.Id.row_title)!.Text==child,nameof(query));
            query.Text="";
        });
        Tap(Resource.Id.folder_save); Check.Require(kept==true,"Save did not keep the draft");
        try { FolderAccess.Create(disk.Root,child); throw new InvalidDataException("Existing folder accepted"); }
        catch(IOException e) when(e.Message==activity.GetString(Resource.String.picker_conflict)) { }
        try { FolderAccess.Create(disk.Root,"../outside"); throw new InvalidDataException("Path accepted as child"); }
        catch(ArgumentException) { }
        var primary=global::Android.OS.Environment.ExternalStorageDirectory!.CanonicalPath;
        var tree=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,FolderAccess.PrimaryVolume+Path.GetRelativePath(primary,target));
        Check.Require(FolderAccess.FromTree(tree)==target,"Primary selection did not map to its directory");
        var other=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,"removable:child");
        try { FolderAccess.FromTree(other); throw new InvalidDataException("Removable tree accepted"); }
        catch(UnauthorizedAccessException) { }
        try { FolderAccess.RequireAvailable(disk.State); throw new InvalidDataException("Private state accepted"); }
        catch(UnauthorizedAccessException) { }
    }

    internal static void Account(Instrumentation runner,Main main)
    {
        const string account="picker-account", start="parent/current", name="created";
        var reads=new List<string>(); var writes=new List<CreateFolder>();
        var reply=ApiResult.Ok; TaskCompletionSource<ApiResult>? hold=null;
        Task<ApiResult> Request(string method,object args,CancellationToken token,Func<JsonElement,Task> page)
        {
            if(args is FolderChildren list) {
                Check.Require(method==ScreenHost.Method(nameof(FolderChildren)) && list.Account==account && list.Pair==null && list.Side==null,"Listing escaped account scope");
                reads.Add(list.Path); return hold?.Task ?? Task.FromResult(new ApiResult(ApiResult.Ok,new FolderCursor(null)));
            }
            var create=(CreateFolder)args; writes.Add(create);
            Check.Require(method==ScreenHost.Method(nameof(CreateFolder)) && create==new CreateFolder(account,start,name),"Unexpected Create target");
            return reply==nameof(OperationCanceledException) ? Task.FromCanceled<ApiResult>(new CancellationToken(true)) :
                Task.FromResult(new ApiResult(reply,reply==ApiResult.Ok ? create.DropboxPath() : null));
        }
        var picker=PairBrowser.AccountRoot(main,account,account,Request);
        bool? result=null; int exits=0; bool changed=false;
        void Open() => runner.RunOnMainSync(()=>picker.Show("/"+start,"",p=>{ result=p; exits++; },()=>changed));
        void Tap(int id) {
            runner.RunOnMainSync(()=>Check.Require(Find<View>(id).PerformClick(),nameof(View.PerformClick)));
            // AlertDialog posts its button callback and dismissal after PerformClick returns.
            runner.WaitForIdleSync();
        }
        void Create() { Tap(Resource.Id.folder_new); runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=name); Tap(global::Android.Resource.Id.Button1); }
        try {
            Open(); Navigation(runner,main,reads,start,Tap);
            PartialSearch(runner,main,start,name);
            Open(); runner.RunOnMainSync(picker.Back);
            Check.Require(exits==1 && result==false,"Back committed or failed to return");
            Open(); Tap(Resource.Id.folder_cancel); Check.Require(exits==2 && result==false,"Cancel committed or failed to return");
            Open(); Create(); Check.Require(reads.Last()==start+"/"+name && exits==2,"Create failed to enter the folder or committed a choice");
            Tap(Resource.Id.folder_save); Check.Require(result==true && exits==3,"Save discarded the draft");
            Open(); changed=true; runner.RunOnMainSync(picker.Back);
            Check.Require(exits==3,"Back discarded without confirmation");
            Tap(global::Android.Resource.Id.Button2); Check.Require(exits==3,"Keep editing closed the picker");
            runner.RunOnMainSync(picker.Back); Tap(global::Android.Resource.Id.Button1);
            Check.Require(result==false && exits==4,"Confirmed discard did not cancel"); changed=false;
            Open(); reply=ApiResult.Conflict; Create(); Conflict(runner,main,name); Tap(global::Android.Resource.Id.Button2);
            foreach(var status in new[]{ApiResult.Unknown,nameof(OperationCanceledException)}) {
                reply=status; hold=new(); var count=reads.Count; var sent=writes.Count; Create();
                Check.Require(reads.Count==count+1 && reads.Last()==start && writes.Count==sent+1,"Uncertain create was retried or not reconciled in the original parent");
                runner.RunOnMainSync(()=>Check.Require(!Find<View>(Resource.Id.folder_new).Enabled,"Create enabled before refresh"));
                runner.RunOnMainSync(()=>hold.SetResult(new ApiResult(ApiResult.Ok,new FolderCursor(null)))); runner.WaitForIdleSync(); hold=null;
                runner.RunOnMainSync(()=>Check.Require(Find<View>(Resource.Id.folder_new).Enabled && writes.Count==sent+1,"Refresh did not allow explicit retry, or submitted another create"));
            }
        } finally { runner.RunOnMainSync(()=>{ picker.Detach(); main.Navigation.SelectedItemId=Resource.Id.tab_settings; main.Navigation.SelectedItemId=Resource.Id.tab_pairs; }); }
    }

    private static void PartialSearch(Instrumentation runner,Main main,string start,string name) => runner.RunOnMainSync(()=>{
        async Task<ApiResult> Search(string method,object args,CancellationToken token,Func<JsonElement,Task> page) {
            Check.Require(args is ItemSearch,nameof(ItemSearch));
            await page(JsonSerializer.SerializeToElement(new[]{new FolderChild(name,true,Folder:start),new FolderChild(name,true,Folder:name)},JsonSerializerOptions.Web));
            return new ApiResult(ApiResult.Partial);
        }
        var picker=PairBrowser.AccountRoot(main,name,name,Search);
        picker.Children=_=>throw new IOException(nameof(FolderChildren));
        picker.Show(start,name,_=>{},()=>false);
        Check.Require(Find<LinearLayout>(Resource.Id.folder_children).ChildCount==2 && Find<TextView>(Resource.Id.folder_message).Text==main.GetString(Resource.String.editor_partial),nameof(ApiResult.Partial));
        picker.Detach();
    });

    private static T Find<T>(int id) where T:View => WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<T>(id)).Last(v=>v?.IsShown==true)!;

    private static void Conflict(Instrumentation runner,Main main,string name) => runner.RunOnMainSync(()=>{
        var input=Find<EditText>(Resource.Id.picker_child_name);
        View? parent=input;
        while(parent!=null && parent is not Google.Android.Material.TextField.TextInputLayout) parent=parent.Parent as View;
        var field=(Google.Android.Material.TextField.TextInputLayout?)parent;
        Check.Require(input.Text==name && field?.Error==main.GetString(Resource.String.picker_conflict),"Conflict lost the name or its explanation");
    });

    private static void Navigation(Instrumentation runner,Main main,List<string> reads,string start,Action<int> tap)
    {
        Check.Require(reads.SequenceEqual(new[]{start}),"Browser did not open at the current path");
        runner.RunOnMainSync(()=>{
            var crumbs=main.FindViewById<LinearLayout>(Resource.Id.folder_crumbs)!;
            var parent=(Button)crumbs.GetChildAt(1)!;
            Check.Require(parent.PerformClick() && reads.Last()==PathNames.Parent(start),nameof(PathNames.Parent));
            var root=(Button)crumbs.GetChildAt(0)!;
            Check.Require(root.Text=="/" && root.PerformClick(),"Root breadcrumb unavailable");
            Check.Require(reads.Last()=="" && !crumbs.GetChildAt(0)!.Enabled,nameof(Resource.Id.folder_crumbs));
            var search=main.FindViewById(Resource.Id.folder_search_box)!;
            Check.Require(!search.IsShown,nameof(Resource.Id.folder_search_box));
            main.FindViewById(Resource.Id.folder_search)!.PerformClick();
            Check.Require(search.IsShown,nameof(Resource.Id.folder_search));
        });
    }
}
