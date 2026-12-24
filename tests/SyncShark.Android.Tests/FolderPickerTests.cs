using Android.App;
using Android.Views;
using Android.Views.InputMethods;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using System.Text.Json;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Storage;
using SyncShark.Dropbox;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

internal static class FolderPickerTests
{
    /// <summary>The folders of the phone themselves: what can be made, opened and chosen in Android's own picker.</summary>
    internal static void Run(Instrumentation runner,Activity activity)
    {
        const string child="picker-child";
        using var disk=new TestStorage(activity);
        var target=FolderAccess.Create(disk.Root,child);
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

    /// <summary>The phone's folder page over the page it was opened from.</summary>
    private static void Phone(Instrumentation runner,Main main)
    {
        bool? kept=null;
        using var disk=new TestStorage(main);
        var sent=new List<(string Parent,string Name)>(); Func<string,string,ApiResult> answer=(parent,name)=>{ FolderAccess.Create(parent,name); return new(ApiResult.Ok); };
        void Open() => runner.RunOnMainSync(()=>new PhoneFolderPicker(main,value=>kept=value,null,null,(parent,name)=>{ sent.Add((parent,name)); return Task.FromResult(answer(parent,name)); },null,()=>false).Show(disk.Root));
        void Tap(int id) { runner.WaitForIdleSync(); runner.RunOnMainSync(()=>Check.Require(Find<View>(id).PerformClick(),nameof(View.PerformClick))); }
        LinearLayout under=null!; string title=null!; runner.RunOnMainSync(()=>{ under=main.Page; title=main.Title!; });
        Open(); var root=new Java.IO.File(disk.Root).CanonicalPath;
        runner.RunOnMainSync(()=>Check.Require(main.Page!=under && main.Title=="Choose Phone Folder" && main.Subtitle==main.GetString(Resource.String.picker_storage) &&
            Find<TextView>(Resource.Id.folder_hint).Text==ClientText.Get(ClientKey.PickerTick) && Names().First()==Path.GetFileName(root) &&
            Crumbs().First().Text==main.GetString(Resource.String.picker_storage) && Crumbs().All(c=>c.Enabled),"The phone page does not say where it is"));
        Tap(Resource.Id.folder_new);
        const string child="picker-child", reason="the host's reason", lost="picker-lost";
        void Name(string name) => runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=name);
        Name(child); Tap(global::Android.Resource.Id.Button1);
        var target=Path.Combine(disk.Root,child);
        Check.Require(sent.SequenceEqual([(root,child)]) && Directory.Exists(target),"New folder did not go through the host's command once");
        Tap(Resource.Id.folder_cancel);
        runner.RunOnMainSync(()=>Check.Require(main.Page==under && under.IsAttachedToWindow && main.Title==title && !main.FindViewById(Resource.Id.page_actions)!.IsShown,"Cancel did not bring the page below back"));
        // A refusal stays in its field; a lost answer is settled by the folder's list and is not sent again.
        var create=answer; Open(); answer=(_,_)=>new(ApiResult.Failed,Reason:reason);
        Tap(Resource.Id.folder_new); Name(lost); Tap(global::Android.Resource.Id.Button1);
        runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(Find<EditText>(Resource.Id.picker_child_name).RootView!).OfType<Google.Android.Material.TextField.TextInputLayout>().Any(v=>v.Error==reason),"A refused new folder hides its reason"));
        answer=(parent,name)=>{ create(parent,name); return new(ApiResult.Unknown); }; Tap(global::Android.Resource.Id.Button1);
        runner.RunOnMainSync(()=>Check.Require(sent.Count==3 && Row(lost)!=null && Line()==main.GetString(Resource.String.picker_uncertain),"An unconfirmed new folder is not shown, or was sent again"));
        answer=create; Tap(Resource.Id.folder_cancel); Directory.Delete(Path.Combine(disk.Root,lost));
        Check.Require(kept==false && Directory.Exists(target),"Cancel changed selection or undid creation");
        Open(); Tap(Resource.Id.folder_search);
        runner.RunOnMainSync(()=>{
            var query=Find<EditText>(Resource.Id.folder_query);query.Text=child;
            Check.Require(Names().Skip(1).SequenceEqual([child]),nameof(query));
            query.Text="no-such-folder"; Check.Require(Names().Length==1 && Says(ClientText.Format(ClientKey.FilesNoResults,query.Text)),"A search without a hit does not say so");
            query.Text="";
        });
        Tap(Resource.Id.folder_save); Check.Require(kept==true,"Save did not keep the draft");
        LoadingPhone(runner,main,disk.Root,child);
        // Listed, then gone: the tap says why, and the folder on screen stays.
        var gone=Directory.CreateDirectory(Path.Combine(disk.Root,"picker-gone")).FullName; Open(); Directory.Delete(gone);
        runner.RunOnMainSync(()=>{
            Check.Require(Row("picker-gone")!.PerformClick() && Row(child)!=null && Line()==global::SyncShark.Core.Contracts.Text.Get(TextKey.RootLocalAccessDenied),"A folder that cannot be opened gives no reason");
        });
        // Another page of the app ends the choice as Cancel does, and Back belongs to that page again.
        kept=null; int here=0; runner.RunOnMainSync(()=>{ here=main.Navigation.SelectedItemId; main.Navigation.SelectedItemId=here==Resource.Id.tab_home ? Resource.Id.tab_pairs : Resource.Id.tab_home; });
        runner.RunOnMainSync(()=>{
            Check.Require(kept==false && main.Page!=under && Shown<View>(Resource.Id.folder_cancel)==null,"The folder page outlived the page it was opened over");
            main.Navigation.SelectedItemId=here;
        });
    }

    /// <summary>The phone page says that it is loading until the folder has answered, then shows the rows, that there are none, or why it failed. Retry reads the folder again and keeps the ticks.</summary>
    private static void LoadingPhone(Instrumentation runner,Main main,string root,string child)
    {
        string empty=main.GetString(Resource.String.editor_empty)!,loading=ClientText.Get("LoadingRows");
        foreach(var (rows,failure,line) in new (FolderChild[],Exception?,string)[]{([new(child,true)],null,""),([],null,empty),([],new System.ComponentModel.WarningException(root),root)}) {
            var held=new TaskCompletionSource<FolderChild[]>(); var fault=failure; int reads=0; var ticked=new HashSet<string>();
            runner.RunOnMainSync(()=>new PhoneFolderPicker(main,_=>{},(path,_,refresh)=>new(null,ticked.Contains(path),false,()=>{ ticked.Add(path); refresh(); }),
                async _=>{ reads++; var read=await held.Task; return fault==null ? read : throw fault; },null,null,()=>false).Show(root));
            void Shows(string text,int count) => runner.RunOnMainSync(()=>Check.Require((text.Length==0 || Says(text)) && Says(loading)==(text==loading) &&
                (Retry()!=null)==(fault!=null && text!=loading) && Names().Length==count+1,"Wrong phone page, not: "+text));
            runner.WaitForIdleSync(); Shows(loading,0);
            runner.RunOnMainSync(()=>held.SetResult(rows));
            runner.WaitForIdleSync(); Shows(line,rows.Length);
            if(failure!=null) {
                var name=Path.GetFileName(new Java.IO.File(root).CanonicalPath);
                runner.RunOnMainSync(()=>{
                    Check.Require(((CompoundButton)ListRow.Trailing(Row(name)!).GetChildAt(0)!).PerformClick() && Tick(name)==true && Retry()!=null && reads==1,"The folder on screen has no tick of its own, or the tick took Retry away");
                    fault=null; Check.Require(Retry()!.PerformClick(),"Cannot read the folder again");
                });
                runner.WaitForIdleSync(); Shows(empty,0);
                runner.RunOnMainSync(()=>Check.Require(reads==2 && Tick(name)==true,"Retry lost the tick, or did not read once"));
            }
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel)); runner.WaitForIdleSync();
        }
    }

    internal static async Task RefusedSystemTree(Instrumentation runner,PairActivity editor)
    {
        runner.RunOnMainSync(()=>FolderSettingsTests.Expand(editor,SyncShark.Cli.Shared.OptionKeys.LocalValue));
        using var data=new Intent();
        data.SetData(global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,"removable:child"));
        using var filter=new IntentFilter(Intent.ActionOpenDocumentTree);
        var monitor=runner.AddMonitor(filter,new Instrumentation.ActivityResult(Result.Ok,data),true)!; var logged=UpdateCheckTests.Results(nameof(FolderAccess.FromTree));
        try {
            runner.RunOnMainSync(()=>Check.Require(Find<View>(Resource.Id.folder_system).PerformClick(),nameof(Resource.Id.folder_system)));
            await UiWait.Rendered(runner,editor,()=>Line()==editor.GetString(Resource.String.picker_primary),"Phone page explains the refused System tree");
            Check.Require(logged().Length==1,"The refused System tree is not in the log once: "+string.Join(", ",logged()));
        } finally { runner.RemoveMonitor(monitor); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel)); }
    }

    internal static async Task Account(Instrumentation runner,Main main)
    {
        Phone(runner,main);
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
            WalkerReads(runner,main); WalkerCreates(runner,main,Tap);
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
            await UiWait.Rendered(runner,main,()=>Says(main.GetString(Resource.String.editor_partial)!));
            runner.RunOnMainSync(()=>Check.Require(Names().Length==3 && Retry()!=null,nameof(ItemSearch)));
        } finally { runner.RunOnMainSync(picker.Detach); }
    }

    /// <summary>Late, failed and cancelled reads of the pair's own listing, through a stand-in that counts them.</summary>
    private static void WalkerReads(Instrumentation runner,Main main)
    {
        const string top="walked",inner="inner",deep=top+"/"+inner,other="other",late="late",on="on",off="off";
        FolderChild[] listed=[new(inner,true),new(other,true)];
        var reads=new List<string>(); var painted=new List<string>(); bool ticked=true; int exits=0,dropped=0;
        var held=new TaskCompletionSource<FolderChild[]>(); Func<Task<FolderChild[]>> answer=()=>held.Task;
        var picker=PairBrowser.AccountRoot(main,top,top,(method,_,_,_)=>throw new InvalidDataException(method));
        picker.Children=path=>{ reads.Add(path); return path==top?Task.FromResult(listed):answer(); };
        picker.Model=(path,_,refresh)=>{ painted.Add(path); return new(ticked?on:off,ticked,false,()=>{ ticked=!ticked; refresh(); }); };
        picker.Created=()=>dropped++;
        void Open(PairBrowser browser) => runner.RunOnMainSync(()=>browser.Show(deep,"",_=>{ exits++; main.StartPage(top); },()=>false));
        void Up() => Check.Require(Crumbs()[1].PerformClick(),"Cannot go to the parent folder");
        void Shows(string line,params string[] rows) {
            var loading=ClientText.Get("LoadingRows");
            Check.Require(Names().Length==rows.Length+1 && rows.All(r=>Row(r)!=null) && (line.Length==0 || Says(line)) && Says(loading)==(line==loading) &&
                (Retry()!=null)==(line.Length!=0 && line!=loading) && Find<View>(Resource.Id.folder_new).Enabled==(rows.Length!=0),"Wrong folder shown: "+line);
        }
        var direct=default(CancellationToken); var listing=new TaskCompletionSource<ApiResult>(); var sent=new List<object>();
        var account=PairBrowser.AccountRoot(main,top,top,(_,args,token,_)=>{ sent.Add(args); direct=token; return listing.Task; });
        try {
            Open(picker);
            runner.RunOnMainSync(()=>{ Shows(ClientText.Get("LoadingRows")); Up(); Shows("",inner,other); held.SetResult([new(late,true)]); });
            runner.WaitForIdleSync();
            runner.RunOnMainSync(()=>{
                Shows("",inner,other);
                Check.Require(reads.SequenceEqual([deep,top]) && !painted.Contains(PathNames.Child(deep,late)),"A late reply drew over the newer folder");
                Check.Require(Tick(other)==true && ((CompoundButton)ListRow.Trailing(Row(other)!).GetChildAt(0)!).PerformClick(),"Cannot change a tick");
                // Both rows show the one tick, so the untouched row proves that the list was redrawn.
                Check.Require(new[]{inner,other}.All(r=>Tick(r)==false && Row(r)!.FindViewById<TextView>(Resource.Id.row_detail)!.Text==off) && reads.Count==2,"A tick did not redraw its rows, or read the folder again");
                Check.Require(Find<View>(Resource.Id.folder_refresh).PerformClick() && dropped==1 && reads.Count==3 && reads.Last()==top && Tick(inner)==false,"Refresh did not read the folder once, or lost the ticks");
                Shows("",inner,other);
            });
            answer=()=>throw new System.ComponentModel.WarningException(late);
            Open(picker); runner.RunOnMainSync(()=>{
                Shows(late); int before=reads.Count; answer=()=>Task.FromResult<FolderChild[]>([new(late,true)]);
                Check.Require(Retry()!.PerformClick() && reads.Count==before+1 && reads.Last()==deep && Tick(late)==false,"Retry did not read the same folder once, or lost the ticks"); Shows("",late);
            });
            answer=()=>Task.FromException<FolderChild[]>(new IOException(late));
            Open(picker);
            runner.RunOnMainSync(()=>{ Shows(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)); Up(); Shows("",inner,other); });
            held=new(); answer=()=>held.Task; Open(picker);
            LinearLayout rows=null!,below=null!; View? loader=null;
            (int,View?) Page() => (rows.ChildCount,below.GetChildAt(0));
            var before=default((int,View?));
            runner.RunOnMainSync(()=>{
                rows=Find<LinearLayout>(Resource.Id.folder_children); below=Find<LinearLayout>(Resource.Id.folder_below); loader=below.GetChildAt(0);
                before=Page(); painted.Clear();
                Check.Require(Find<View>(Resource.Id.folder_cancel).PerformClick() && exits==1,"Cancel did not close once");
                held.SetResult(listed);
            });
            runner.WaitForIdleSync();
            runner.RunOnMainSync(()=>Check.Require(loader!=null && before==Page() && painted.Count==0 && exits==1,"A closed browser still changed its page"));
            Open(account);
            runner.RunOnMainSync(()=>{
                var first=direct; Check.Require(first.CanBeCanceled && !first.IsCancellationRequested,"The account listing cannot be cancelled");
                Find<View>(Resource.Id.folder_search).PerformClick(); var box=Find<EditText>(Resource.Id.folder_query);
                for(int i=1;i<=late.Length;i++) box.Text=late[..i];
                Check.Require(sent.Count==1 && !first.IsCancellationRequested,"Typing started a search or stopped the account listing");
                box.OnEditorAction(ImeAction.Search); var second=direct;
                Check.Require(sent.Count==2 && sent[1] is ItemSearch { Query:late } && first.IsCancellationRequested && !second.IsCancellationRequested,"A search did not replace the account listing");
                Submit(box,other); var third=direct;
                Check.Require(sent.Count==3 && sent[2] is ItemSearch { Query:other } && second.IsCancellationRequested && !third.IsCancellationRequested,"A new search did not replace the running one");
                box.Text="";
                Check.Require(sent.Count==4 && sent[3] is FolderChildren { Path:deep } && third.IsCancellationRequested,"Emptying the search did not bring the listing back");
                box.Text=late; foreach(var action in new[]{KeyEventActions.Down,KeyEventActions.Up}) box.DispatchKeyEvent(new KeyEvent(action,Keycode.Enter));
                Check.Require(sent.Count==5 && sent[4] is ItemSearch { Query:late },"The Enter key of a keyboard did not send one search");
                Check.Require(Find<View>(Resource.Id.folder_cancel).PerformClick() && direct.IsCancellationRequested && exits==2,"Cancel left the search running");
                listing.SetResult(new(ApiResult.Ok,new FolderCursor(null)));
            });
            runner.WaitForIdleSync();
        } finally { runner.RunOnMainSync(()=>{ picker.Detach(); account.Detach(); }); }
    }

    /// <summary>The pair's list is thrown away before the one read that follows a create, and a refusal reads nothing.</summary>
    private static void WalkerCreates(Instrumentation runner,Main main,Action<int> tap)
    {
        const string parent="walked",name="created";
        var steps=new List<string>(); Func<Task<ApiResult>> reply=null!;
        var picker=PairBrowser.AccountRoot(main,parent,parent,(_,args,_,_)=>{
            Check.Require(args is CreateFolder,nameof(CreateFolder)); steps.Add(nameof(CreateFolder)); return reply();
        });
        picker.Children=path=>{ steps.Add(path); return Task.FromResult(Array.Empty<FolderChild>()); };
        picker.Created=()=>steps.Add(nameof(picker.Created));
        static Task<ApiResult> Reply(string status,string? path=null) => Task.FromResult(new ApiResult(status,path));
        string empty=main.GetString(Resource.String.editor_empty)!,uncertain=main.GetString(Resource.String.picker_uncertain)!;
        try {
            foreach(var (answer,after,line) in new (Func<Task<ApiResult>>,string[],string)[]{
                (()=>Reply(ApiResult.Ok,"/"+parent+"/"+name),[nameof(picker.Created),parent+"/"+name],empty),
                (()=>Reply(ApiResult.Unknown),[nameof(picker.Created),parent],uncertain),
                (()=>Task.FromException<ApiResult>(new IOException(name)),[nameof(picker.Created),parent],uncertain),
                (()=>Reply(ApiResult.Conflict),[],empty)}) {
                runner.RunOnMainSync(()=>picker.Show(parent,"",_=>{},()=>false));
                steps.Clear(); reply=answer; var logged=UpdateCheckTests.Results(nameof(CreateFolder)); bool thrown=answer().IsFaulted;
                tap(Resource.Id.folder_new); runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=name); tap(global::Android.Resource.Id.Button1);
                Check.Require(steps.SequenceEqual(after.Prepend(nameof(CreateFolder))),"Wrong steps after a create: "+string.Join(", ",steps));
                Check.Require(logged().Length==(thrown ? 1 : 0),"A create that failed is not in the log once: "+string.Join(", ",logged()));
                if(after.Length==0) { Conflict(runner,main,name); tap(global::Android.Resource.Id.Button2); }
                runner.RunOnMainSync(()=>Check.Require(Says(empty) && Line()==(line==empty ? "" : line) && Find<View>(Resource.Id.folder_new).Enabled,"Wrong line after a create: "+line));
            }
        } finally { runner.RunOnMainSync(picker.Detach); }
    }

    private static void Submit(EditText box,string text) { box.Text=text; box.OnEditorAction(ImeAction.Search); }

    private static T? Shown<T>(int id) where T:View => WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<T>(id)).LastOrDefault(v=>v?.IsShown==true);
    private static T Find<T>(int id) where T:View => Shown<T>(id) ?? throw new InvalidDataException("Not on screen: "+id);
    /// <summary>The message above the rows; a page without one hides it.</summary>
    private static string Line() => Shown<TextView>(Resource.Id.folder_message)?.Text ?? "";
    private static IEnumerable<View> Below() => Shown<LinearLayout>(Resource.Id.folder_below) is {} below ? UiWait.Tree(below) : [];
    /// <summary>Whether this stands below the rows.</summary>
    private static bool Says(string text) => Below().OfType<TextView>().Any(v=>v.IsShown && v.Text==text);
    private static Button? Retry() => Below().OfType<Button>().SingleOrDefault(b=>b.IsShown && b.Text==ClientText.Get(ClientKey.Retry));
    /// <summary>The folder on screen, then its rows.</summary>
    private static string[] Names() => Shown<LinearLayout>(Resource.Id.folder_children) is {} list ? [..Enumerable.Range(0,list.ChildCount).Select(i=>list.GetChildAt(i)!)
        .Where(v=>v.Id!=Resource.Id.folder_system).Select(v=>v.FindViewById<TextView>(Resource.Id.row_title)?.Text).OfType<string>()] : [];
    /// <summary>The folders above the one on screen.</summary>
    private static Button[] Crumbs() => Shown<LinearLayout>(Resource.Id.folder_crumbs) is {} bar ? [..UiWait.Tree(bar).OfType<Button>()] : [];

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
            var top=ClientText.Get(ClientKey.DropboxTop);
            Check.Require(main.Title==ClientText.Get(ClientKey.DropboxFolderBrowserTitle) && main.Subtitle=="picker-account" && Names().First()==PathNames.Name(start),"The page does not say where it is");
            Check.Require(Crumbs().Length==2 && Crumbs()[1].PerformClick() && reads.Last()==PathNames.Parent(start),nameof(PathNames.Parent));
            Check.Require(Crumbs().Single() is {} root && root.Text==top && root.PerformClick(),"Root breadcrumb unavailable");
            Check.Require(reads.Last()=="" && Crumbs().Length==0 && Names().First()==top,nameof(Resource.Id.folder_crumbs));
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
            runner.RunOnMainSync(()=>FolderSettingsTests.Expand(activity,SyncShark.Cli.Shared.OptionKeys.LocalValue));
            await UiWait.Rendered(runner,activity,()=>Row(both)!=null);
            runner.RunOnMainSync(()=>Check.Require(!((CompoundButton)ListRow.Trailing(Row(both)!).GetChildAt(0)!).Checked,"Discard did not restore the opening rule"));
            await LoggedCreate(runner,activity,target);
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
                Check.Require(Crumbs().Skip(1).Select(c=>c.Text).Append(Names().First()).SequenceEqual(path.Split('/')),"System result opened the wrong logical path");
                Check.Require(Crumbs()[^1].PerformClick(),"Cannot return to the pair root");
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
        await SavedDropbox(runner,main,fixture,saved);
        await CreatedDropbox(runner,main,fixture);
    }

    /// <summary>New folder on the phone page of a pair is written to the app's log, once.</summary>
    private static async Task LoggedCreate(Instrumentation runner,PairActivity activity,string parent)
    {
        const string name="logged-create";
        var logged=UpdateCheckTests.Results(nameof(CreateFolder));
        try {
            runner.RunOnMainSync(()=>Check.Require(Row(Path.GetFileName(parent))!.PerformClick(),"Cannot open the phone folder"));
            await UiWait.Rendered(runner,activity,()=>Row("chosen-child")!=null);
            runner.RunOnMainSync(()=>Check.Require(Find<View>(Resource.Id.folder_new).PerformClick(),nameof(Resource.Id.folder_new)));
            await UiWait.Rendered(runner,activity,()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById(Resource.Id.picker_child_name)?.IsShown==true));
            runner.RunOnMainSync(()=>{ Find<EditText>(Resource.Id.picker_child_name).Text=name; ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
            await UiWait.Rendered(runner,activity,()=>Names().FirstOrDefault()==name);
            Check.Require(logged().SequenceEqual([ApiResult.Ok+"|"+nameof(CreateLocalFolder)]),"The new folder is not in the app's log once: "+string.Join(", ",logged()));
            runner.RunOnMainSync(()=>Check.Require(Crumbs()[^2].PerformClick(),"Cannot return to the pair's folder"));
            await UiWait.Rendered(runner,activity,()=>Row(Path.GetFileName(parent))!=null);
        } finally { Directory.Delete(Path.Combine(parent,name)); }
    }

    private static async Task CheckSavedListing(Instrumentation runner,PairActivity activity,Main main,PairDef saved,FakeDropbox cloud,string both,string only) {
        cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,2,FaultKind.ListingFailed));
        runner.RunOnMainSync(()=>FolderSettingsTests.FirstSync(activity,false));
        // The Dropbox side cannot answer while its tree is locked: the phone's own rows are shown all the same, and the mark follows.
        using(var release=new ManualResetEventSlim()) {
            var locked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var holder=Task.Run(()=>{ lock(cloud.Tree.Lock) { locked.SetResult(); release.Wait(); } });
            try {
                await locked.Task;
                runner.RunOnMainSync(()=>FolderSettingsTests.Expand(activity,SyncShark.Cli.Shared.OptionKeys.LocalValue));
                await UiWait.Rendered(runner,activity,()=>Row(only)!=null,"the phone's rows do not wait for Dropbox");
            } finally { release.Set(); await holder; }
        }
        await UiWait.Rendered(runner,activity,()=>Row(both)?.FindViewById<TextView>(Resource.Id.row_detail)!.GetCompoundDrawablesRelative()[0]!=null,"the mark from the Dropbox side");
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

    /// <summary>Search, walking and a new activity keep the draft and the pair's cached Dropbox listing.</summary>
    private static async Task SavedDropbox(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string on="listed-on",off="listed-off",leaf="listed-child",padded=" "+leaf+" "; var general=global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed);
        var cloud=fixture.Accounts[saved.ConnectionId];
        string Remote(string path) => PathNames.RootedDropboxPath(saved.RemoteRoot,path);
        PairActivity activity=null!;
        EditText? Query() => activity.FindViewById<EditText>(Resource.Id.folder_query);
        bool SearchFailed(string text) => Query()?.Text==text && Says(general);
        void Expand() => FolderSettingsTests.Expand(activity,SetExclusion.Remote);
        cloud.User.CreateFolder(Remote(on+"/"+leaf)); cloud.User.CreateFolder(Remote(off));
        try {
            await StageLimit.Run("store seeds the saved Dropbox rule",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules with {FirstSynced=true,Exclusions=[new(off,Kept.Remote)]},token));
            activity=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id));
            await UiWait.Rendered(runner,activity,()=>activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true && activity.Pairs.Any(p=>p.Definition.Rules.Exclusions.Any(e=>e.Path==off)));
            await InlineSearch(runner,activity,on); runner.RunOnMainSync(Expand);
            await UiWait.Rendered(runner,activity,()=>Row(on)!=null && Row(off)!=null);
            // The first listing is done: any other one takes this fault.
            cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,1,FaultKind.ListingFailed));
            runner.RunOnMainSync(()=>{
                Check.Require(Tick(on)==true && Tick(off)==false,"Dropbox chooser lost the pair's ticks");
                Check.Require(((CompoundButton)ListRow.Trailing(Row(on)!).GetChildAt(0)!).PerformClick() && Tick(on)==false,"Cannot stage the Dropbox tick");
                activity.FindViewById(Resource.Id.folder_search)!.PerformClick(); Submit(Query()!,on);
            });
            await UiWait.Rendered(runner,activity,()=>SearchFailed(on));
            runner.RunOnMainSync(()=>{
                Check.Require(Names().Length==1 && !activity.FindViewById(Resource.Id.folder_new)!.Enabled,"A failed search showed rows or offered a new folder");
                Query()!.Text="";
            });
            await UiWait.Rendered(runner,activity,()=>Row(on)!=null && Row(off)!=null);
            runner.RunOnMainSync(()=>Check.Require(Tick(on)==false && Tick(off)==false && activity.FindViewById(Resource.Id.folder_new)!.Enabled,"Search lost the staged Dropbox tick"));
            Check.Require(cloud.Faults.PendingCount==1,"Clearing the search listed Dropbox again");
            var next=await main.Host.Request(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(saved.Id,SetExclusion.Remote,"",SingleSide:true));
            Check.Require(next.Status==ApiResult.Partial && cloud.Faults.PendingCount==0,"The unused listing fault was not taken");

            // The page and the row of the tree read through one listing: the failure is said here and logged once.
            cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,1,FaultKind.ListingFailed)); var failed=UpdateCheckTests.Results(nameof(FolderChildren));
            runner.RunOnMainSync(()=>Check.Require(Row(on)!.PerformClick(),"Cannot open the folder that fails"));
            await UiWait.Rendered(runner,activity,()=>Says(general),"the folder page says why it shows no rows");
            Check.Require(failed().Length==1,"The failed folder is not in the log once: "+string.Join(", ",failed()));
            runner.RunOnMainSync(()=>Check.Require(Crumbs()[^1].PerformClick(),"Cannot leave the folder that failed"));
            await UiWait.Rendered(runner,activity,()=>Row(on)!=null);
            runner.RunOnMainSync(()=>Check.Require(Row(on)!.PerformClick(),"Cannot open a Dropbox folder"));
            await UiWait.Rendered(runner,activity,()=>Row(leaf)!=null);
            runner.RunOnMainSync(()=>Submit(Query()!,padded));
            await UiWait.Rendered(runner,activity,()=>SearchFailed(padded));
            activity=await UiWait.Opened<PairActivity>(runner,activity.Recreate);
            await UiWait.Rendered(runner,activity,()=>SearchFailed(leaf));
            runner.RunOnMainSync(()=>{
                Check.Require(Crumbs().Skip(1).Select(c=>c.Text).Append(Names().First()).SequenceEqual(Remote(on).Trim('/').Split('/')),"Recreation opened another folder");
                Query()!.Text="";
            });
            await UiWait.Rendered(runner,activity,()=>Row(leaf)!=null);
            runner.RunOnMainSync(()=>Check.Require(Crumbs()[^1].PerformClick(),"Cannot return to the pair root"));
            await UiWait.Rendered(runner,activity,()=>Row(on)!=null);
            runner.RunOnMainSync(()=>{
                Check.Require(Tick(on)==false && Tick(off)==false,"Recreation lost the staged Dropbox tick");
                activity.OnBackPressedDispatcher.OnBackPressed();
            });
            await UiWait.Rendered(runner,activity,()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)?.Text==activity.GetString(Resource.String.picker_discard)));
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,activity,()=>Row(on)==null && activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true);
            runner.RunOnMainSync(Expand);
            await UiWait.Rendered(runner,activity,()=>Row(on)!=null);
            runner.RunOnMainSync(()=>Check.Require(Tick(on)==true && Tick(off)==false,"Discard did not restore the opening Dropbox ticks"));
        } finally {
            if(activity!=null)runner.RunOnMainSync(activity.Finish);
            await StageLimit.Run("store restores the saved rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            cloud.User.Delete(Remote(on)); cloud.User.Delete(Remote(off));
        }
    }

    /// <summary>The Dropbox tree of the editor keeps its rows while a word is typed; submitting it starts the search, which says that it is loading and then why it shows no rows; emptying the box brings the rows back. A phone search without a hit says so.</summary>
    private static async Task InlineSearch(Instrumentation runner,PairActivity activity,string text)
    {
        bool Says(View tree,string line) => UiWait.Tree(tree).OfType<TextView>().Any(v=>v.IsShown && v.Text==line);
        View found=null!;
        runner.RunOnMainSync(()=>{
        var tree=FolderSettingsTests.Card(activity,SetExclusion.Remote);
        int Rows() => UiWait.Tree(tree).Count(v=>v.Id==Resource.Id.row_title);
        var box=UiWait.Tree(tree).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query); int listed=Rows();
        UiWait.Tree(tree).Single(v=>v.Id==Resource.Id.folder_search).PerformClick();
        for(int i=1;i<=text.Length;i++) box.Text=text[..i];
        Check.Require(listed!=0 && Rows()==listed,"Typing started a search in the Dropbox tree");
        box.OnEditorAction(ImeAction.Search); Check.Require(Rows()==0 && Says(tree,ClientText.Get("LoadingRows")),"Submitting did not start the search in the Dropbox tree, or shows a blank tree");
        found=tree;
        });
        await UiWait.Rendered(runner,activity,()=>Says(found,global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)),"the failed search says so in its tree");
        runner.RunOnMainSync(()=>{
            var box=UiWait.Tree(found).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
            box.Text=""; Check.Require(UiWait.Tree(found).Any(v=>v.Id==Resource.Id.row_title) && !Says(found,global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)),"Emptying the search did not bring the Dropbox tree back");
            var phone=FolderSettingsTests.Card(activity,SyncShark.Cli.Shared.OptionKeys.LocalValue);
            var local=UiWait.Tree(phone).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
            local.Text="no-such-folder"; Check.Require(Says(phone,activity.GetString(Resource.String.editor_empty)),"A phone search without a hit shows a blank tree"); local.Text="";
        });
    }

    /// <summary>Creates folders in the real pair page. The pair is its own: only a registered account can create.</summary>
    private static async Task CreatedDropbox(Instrumentation runner,Main main,TestHost fixture)
    {
        const string remote="/Created",label="creating account",first="first-created",second="second-created";
        var id=Connections.CreateConnectionId(label); var connections=new Connections(); string root=fixture.Disk.State,readRoot=root;
        PairActivity activity=null!;
        bool Ready() => activity.FindViewById(Resource.Id.folder_new)?.Enabled==true;
        async Task Create(string name) {
            runner.RunOnMainSync(()=>Check.Require(activity.FindViewById(Resource.Id.folder_new)!.PerformClick(),nameof(Resource.Id.folder_new)));
            await UiWait.Rendered(runner,activity,()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById(Resource.Id.picker_child_name)?.IsShown==true));
            runner.RunOnMainSync(()=>{ Find<EditText>(Resource.Id.picker_child_name).Text=name; ScreensTests.ClickDialog(global::Android.Resource.Id.Button1); });
        }
        try {
            await fixture.Add(id,remote);
            await StageLimit.Run("store pauses the creating pair",token=>fixture.Store.Pairs.SetPausedAsync([id],true,token));
            connections.SetConnected(root,ref readRoot,id,true,label);
            var faults=fixture.Accounts[id].Faults;
            activity=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,id));
            await UiWait.Rendered(runner,activity,()=>activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true && activity.Pairs.Any(p=>p.Definition.Id==id));
            await LostInlineCreate(runner,activity,faults);
            runner.RunOnMainSync(()=>FolderSettingsTests.Expand(activity,SetExclusion.Remote));
            await UiWait.Rendered(runner,activity,Ready);
            // Waits for a second create: a repeat of the first would take it, and the next deliberate one does.
            faults.Add(new(nameof(IRemoteWriter.CreateFoldersAsync),0,2,FaultKind.LostAfterWrite));
            await Create(first);
            await UiWait.Rendered(runner,activity,()=>Ready() && Names().FirstOrDefault()==first);
            Check.Require(faults.PendingCount==1,"A confirmed create was sent again");
            runner.RunOnMainSync(()=>{
                Check.Require(Says(activity.GetString(Resource.String.editor_empty)!),"The new folder is not shown as empty");
                Check.Require(Crumbs()[^1].PerformClick(),"Cannot leave the new folder");
            });
            await UiWait.Rendered(runner,activity,()=>Ready() && Row(first)!=null);
            faults.Add(new(nameof(IRemoteWriter.CreateFoldersAsync),0,2,FaultKind.LostAfterWrite));
            faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,2,FaultKind.ListingFailed));
            await Create(second);
            await UiWait.Rendered(runner,activity,()=>Ready() && Row(second)!=null && Row(first)!=null && Line()==activity.GetString(Resource.String.picker_uncertain));
            Check.Require(faults.PendingCount==2,"An unconfirmed create was sent again, or its folder listed more than once");
        } finally {
            if(activity!=null)runner.RunOnMainSync(activity.Finish);
            connections.SetConnected(root,ref readRoot,id,false);
            await StageLimit.Run("store removes the creating pair",token=>fixture.Store.Pairs.RemoveAsync(id,token));
            fixture.Accounts.Remove(id);
            await ScreensTests.RefreshPairs(runner,main);
        }
    }

    /// <summary>New folder in the Dropbox tree whose answer is lost: the tree is read again and shows the folder, nothing is sent twice, and the reason stands on the page.</summary>
    private static async Task LostInlineCreate(Instrumentation runner,PairActivity activity,Faults faults)
    {
        var name=ClientText.Get(ClientKey.NewFolder);
        ViewGroup Tree() => FolderSettingsTests.Card(activity,SetExclusion.Remote);
        faults.Add(new(nameof(IRemoteWriter.CreateFoldersAsync),0,1,FaultKind.LostAfterWrite));
        runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(Tree()).Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick(),"Cannot create in the Dropbox tree"));
        await UiWait.Rendered(runner,activity,()=>InlineTreeTests.Row(Tree(),name)!=null,"the tree shows the folder whose creation was not confirmed");
        Check.Require(faults.PendingCount==0,"The create did not lose its answer");
        runner.RunOnMainSync(()=>{
            Check.Require(UiWait.Tree(Tree()).OfType<TextView>().Count(v=>v.Id==Resource.Id.row_title && v.Text!.StartsWith(name,StringComparison.Ordinal))==1,"The unconfirmed create was sent again");
            var line=activity.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(line.IsShown && line.Text!=global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed) && Tree().FindViewById(Resource.Id.editor_input)==null,"The unconfirmed create is not named, or offers a rename");
        });
    }

    private static bool? Tick(string title) => Row(title) is {} row ? ((CompoundButton)ListRow.Trailing(row).GetChildAt(0)!).Checked : null;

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
