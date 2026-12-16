using Android.App;
using Android.Views;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using System.Text.Json;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Host.Presentation;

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
        var primary=FolderAccess.SharedRoot;
        var tree=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,FolderAccess.PrimaryVolume+Path.GetRelativePath(primary,new Java.IO.File(target).CanonicalPath));
        Check.Require(FolderAccess.FromTree(tree)==new Java.IO.File(target).CanonicalPath,"Primary selection did not map to its directory");
        var other=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,"removable:child");
        try { FolderAccess.FromTree(other); throw new InvalidDataException("Removable tree accepted"); }
        catch(UnauthorizedAccessException) { }
        try { FolderAccess.RequireAvailable(disk.State); throw new InvalidDataException("Private state accepted"); }
        catch(UnauthorizedAccessException) { }
    }

    internal static async Task RefusedSystemTree(Instrumentation runner,PairActivity editor)
    {
        runner.RunOnMainSync(()=>FolderSettingsTests.Expand(editor,Resource.String.expand_phone));
        using var data=new Intent();
        data.SetData(global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,"removable:child"));
        using var filter=new IntentFilter(Intent.ActionOpenDocumentTree);
        var monitor=runner.AddMonitor(filter,new Instrumentation.ActivityResult(Result.Ok,data),true)!;
        try {
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_system));
            await UiWait.Rendered(runner,editor,()=>Find<TextView>(Resource.Id.folder_message).Text==editor.GetString(Resource.String.picker_primary),"Phone dialog explains the refused System tree");
        } finally { runner.RemoveMonitor(monitor); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel)); }
    }

    internal static async Task Account(Instrumentation runner,Main main)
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
            Open(); await UiWait.Rendered(runner,main,()=>Find<View>(Resource.Id.folder_new).Enabled); Navigation(runner,main,reads,start);
            await PartialSearch(runner,main,start,name);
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
                runner.RunOnMainSync(()=>hold.SetResult(new ApiResult(ApiResult.Ok,new FolderCursor(null)))); await UiWait.Rendered(runner,main,()=>Find<View>(Resource.Id.folder_new).Enabled); hold=null;
                runner.RunOnMainSync(()=>Check.Require(Find<View>(Resource.Id.folder_new).Enabled && writes.Count==sent+1,"Refresh did not allow explicit retry, or submitted another create"));
            }
        } finally { runner.RunOnMainSync(()=>{ picker.Detach(); main.Navigation.SelectedItemId=Resource.Id.tab_settings; main.Navigation.SelectedItemId=Resource.Id.tab_pairs; }); }
    }

    private static async Task PartialSearch(Instrumentation runner,Main main,string start,string name) {
        async Task<ApiResult> Search(string method,object args,CancellationToken token,Func<JsonElement,Task> page) {
            Check.Require(args is ItemSearch,nameof(ItemSearch));
            await page(JsonSerializer.SerializeToElement(new[]{new FolderChild(name,true,Folder:start),new FolderChild(name,true,Folder:name)},JsonSerializerOptions.Web));
            return new ApiResult(ApiResult.Partial);
        }
        var picker=PairBrowser.AccountRoot(main,name,name,Search);
        runner.RunOnMainSync(()=>picker.Show(start,name,_=>{},()=>false));
        try {
            await UiWait.Rendered(runner,main,()=>Find<TextView>(Resource.Id.folder_message).Text==main.GetString(Resource.String.editor_partial));
            runner.RunOnMainSync(()=>Check.Require(Find<LinearLayout>(Resource.Id.folder_children).ChildCount==2,nameof(ItemSearch)));
        } finally { runner.RunOnMainSync(picker.Detach); }
    }

    private static T Find<T>(int id) where T:View => WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<T>(id)).Last(v=>v?.IsShown==true)!;

    private static void Conflict(Instrumentation runner,Main main,string name) => runner.RunOnMainSync(()=>{
        var input=Find<EditText>(Resource.Id.picker_child_name);
        View? parent=input;
        while(parent!=null && parent is not Google.Android.Material.TextField.TextInputLayout) parent=parent.Parent as View;
        var field=(Google.Android.Material.TextField.TextInputLayout?)parent;
        Check.Require(input.Text==name && field?.Error==main.GetString(Resource.String.picker_conflict),"Conflict lost the name or its explanation");
    });

    private static void Navigation(Instrumentation runner,Main main,List<string> reads,string start)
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

    internal static async Task SavedPhone(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string both="ruled-both",only="ruled-phone",leaf="chosen-child";
        var target=Directory.CreateDirectory(Path.Combine(saved.LocalRoot,both)).FullName;
        Directory.CreateDirectory(Path.Combine(target,leaf));Directory.CreateDirectory(Path.Combine(saved.LocalRoot,only));
        var cloud=fixture.Accounts[saved.ConnectionId];cloud.User.CreateFolder(PathNames.RootedDropboxPath(saved.RemoteRoot,both));
        await StageLimit.Run("store seeds the saved Phone folder",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id,[new(both,fixture.Disk.Files.Read(saved,both))],null,token));
        await StageLimit.Run("store seeds the saved rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules with {FirstSynced=true,Exclusions=[new(both,Kept.Remote),new(only,Kept.Both)]},token));
        PairActivity? activity=null;
        try {
            activity=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id));
            await UiWait.Rendered(runner,activity,()=>activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true && activity.Pairs.Any(p=>p.Definition.Rules.Exclusions.Any(e=>e.Path==both)));
            await CheckSavedListing(runner,activity,main,saved,cloud,both,only);
            activity=await UiWait.Opened<PairActivity>(runner,activity.Recreate);
            await UiWait.Rendered(runner,activity,()=>Row(both)!=null);
            runner.RunOnMainSync(()=>Check.Require(Row(only)==null && ((CompoundButton)ListRow.Trailing(Row(both)!).GetChildAt(0)!).Checked,"Recreation lost staged Phone tick"));
            runner.SendKeyDownUpSync(Keycode.Back);
            await UiWait.Rendered(runner,activity,()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)?.Text==activity.GetString(Resource.String.picker_discard)));
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,activity,()=>Row(both)==null && activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true);
            runner.RunOnMainSync(()=>FolderSettingsTests.Expand(activity,Resource.String.expand_phone));
            await UiWait.Rendered(runner,activity,()=>Row(both)!=null);
            runner.RunOnMainSync(()=>Check.Require(!((CompoundButton)ListRow.Trailing(Row(both)!).GetChildAt(0)!).Checked,"Discard did not restore the opening rule"));
            runner.RunOnMainSync(()=>Check.Require(((CompoundButton)ListRow.Trailing(Row(both)!).GetChildAt(0)!).PerformClick(),"Cannot stage the Phone tick"));
            var stagedText="";
            runner.RunOnMainSync(()=>{
                var row=Row(both)!;
                Check.Require(((CompoundButton)ListRow.Trailing(row).GetChildAt(0)!).Checked,"Draft did not stage the Phone tick");
                stagedText=row.FindViewById<TextView>(Resource.Id.row_detail)!.Text!;
            });
            var path=Path.GetRelativePath(FolderAccess.SharedRoot,new Java.IO.File(target).CanonicalPath);
            var picker=await OpenSystemPicker(runner);
            try {
                var original=activity;
                activity=await UiWait.Opened<PairActivity>(runner,original.Recreate);
                Check.Require(original.IsDestroyed && !ReferenceEquals(original,activity),"Expected a replacement editor");
                ReturnFolder(runner,picker,path);
                await UiWait.Rendered(runner,activity,()=>Row(leaf)!=null);
            } finally { runner.RunOnMainSync(()=>{if(!picker.IsFinishing)picker.Finish();}); }
            runner.RunOnMainSync(()=>{
                var crumbs=Find<LinearLayout>(Resource.Id.folder_crumbs);
                Check.Require(Enumerable.Range(1,crumbs.ChildCount-1).Select(i=>((Button)crumbs.GetChildAt(i)!).Text).SequenceEqual(path.Split('/')),"System result opened the wrong logical path");
                Check.Require(((Button)crumbs.GetChildAt(crumbs.ChildCount-2)!).PerformClick(),"Cannot return to the pair root");
            });
            await UiWait.Rendered(runner,activity,()=>Row(both)!=null);
            runner.RunOnMainSync(()=>{
                var row=Row(both)!;
                Check.Require(((CompoundButton)ListRow.Trailing(row).GetChildAt(0)!).Checked && row.FindViewById<TextView>(Resource.Id.row_detail)!.Text==stagedText &&
                    !((CompoundButton)ListRow.Trailing(Row(only)!).GetChildAt(0)!).Checked,"System result changed the staged draft");
                ScreensTests.ClickDialog(Resource.Id.folder_cancel);
            });
            await StageLimit.Run("store records the root-changed error",token=>fixture.Store.Pairs.SetPairErrorAsync(saved.Id,nameof(TextKey.FailRootChanged),token));
            activity=await UiWait.Opened<PairActivity>(runner,activity.Recreate);
            await UiWait.Rendered(runner,activity,()=>activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true);
            runner.RunOnMainSync(()=>FolderSettingsTests.FirstSync(activity,true));
        } finally {
            if(activity!=null)runner.RunOnMainSync(activity.Finish);
            await StageLimit.Run("store restores the saved error",token=>fixture.Store.Pairs.SetPairErrorAsync(saved.Id,saved.LastError,token));
            await StageLimit.Run("store restores the saved rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            cloud.User.Delete(PathNames.RootedDropboxPath(saved.RemoteRoot,both));
            Directory.Delete(target,true);Directory.Delete(Path.Combine(saved.LocalRoot,only));
            await StageLimit.Run("store clears the saved Phone folder",token=>fixture.Store.Observed.ApplyLocalAsync(saved.Id,[new(both,null)],null,token));
        }
    }

    private static async Task CheckSavedListing(Instrumentation runner,PairActivity activity,Main main,PairDef saved,FakeDropbox cloud,string both,string only) {
        cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,2,FaultKind.ListingFailed));
        runner.RunOnMainSync(()=>{FolderSettingsTests.FirstSync(activity,false);FolderSettingsTests.Expand(activity,Resource.String.expand_phone);});
        await UiWait.Rendered(runner,activity,()=>Row(only)!=null);
        runner.RunOnMainSync(()=>{
            var row=Row(both)!;var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!;
            var tick=(CompoundButton)ListRow.Trailing(row).GetChildAt(0)!;
            Check.Require(!tick.Checked && detail.Text==FolderChangeText.StateName(FolderStateChange.NotSynced,DeviceWords.Device) && detail.GetCompoundDrawablesRelative()[0]!=null &&
                Row(only)!.FindViewById<TextView>(Resource.Id.row_detail)!.GetCompoundDrawablesRelative()[0]==null,"Wrong reappeared state or broken-folder marker");
            var panel=row.RootView!;
            panel.FindViewById(Resource.Id.folder_search)!.PerformClick();
            panel.FindViewById<EditText>(Resource.Id.folder_query)!.Text=both;
            Check.Require(Row(only)==null && ((CompoundButton)ListRow.Trailing(Row(both)!).GetChildAt(0)!).PerformClick(),"Filtered tick did not reach the saved folder");
        });
        // Exactly one opposite parent enumeration: the next host call must hit occurrence two.
        var next=await main.Host.Request(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(saved.Id,SetExclusion.Remote,"",SingleSide:true));
        Check.Require(next.Status==ApiResult.Partial,"Saved Phone listing skipped or repeated the opposite parent");
    }

    private static View? Row(string title) {
        var list=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<LinearLayout>(Resource.Id.folder_children)).LastOrDefault(v=>v?.IsShown==true);
        return list==null?null:Enumerable.Range(0,list.ChildCount).Select(i=>list.GetChildAt(i)!).SingleOrDefault(v=>v.FindViewById<TextView>(Resource.Id.row_title)?.Text==title);
    }

    private static async Task<SystemPickerStandIn> OpenSystemPicker(Instrumentation runner) {
        using var redirect=new SystemPickerStandIn.Redirect();
        runner.AddMonitor(redirect);
        try {
            return await UiWait.Opened<SystemPickerStandIn>(runner,()=>Check.Require(
                Find<View>(Resource.Id.folder_system).PerformClick(),nameof(Intent.ActionOpenDocumentTree)));
        } finally { runner.RemoveMonitor(redirect); }
    }

    private static void ReturnFolder(Instrumentation runner,SystemPickerStandIn picker,string path) {
        var uri=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,FolderAccess.PrimaryVolume+path);
        using var data=new Intent();data.SetData(uri);
        runner.RunOnMainSync(()=>{ picker.SetResult(Result.Ok,data);picker.Finish(); });
    }
}
