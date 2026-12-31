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
        // Java refuses a path with this character. Notices a failure that names the folder, which a caller would write to the log.
        try { FolderAccess.RequireAvailable(target+'\0'); throw new InvalidDataException("Unusable path accepted"); }
        catch(IOException e) { Check.Require(!e.ToString().Contains(child),"The failure holds the folder's path"); }
    }

    /// <summary>The phone's folder page over the page it was opened from.</summary>
    private static async Task Phone(Instrumentation runner,Main main)
    {
        bool? kept=null;
        using var disk=new TestStorage(main);
        var sent=new List<(string Parent,string Name)>(); Func<string,string,ApiResult> answer=(parent,name)=>{ FolderAccess.Create(parent,name); return new(ApiResult.Ok); };
        void Open() => runner.RunOnMainSync(()=>new PhoneFolderPicker(main,value=>kept=value,null,path=>Task.Run(()=>FolderAccess.Children(path).Select(name=>new FolderChild(name,true)).ToArray()),(parent,name)=>{ sent.Add((parent,name)); return Task.FromResult(answer(parent,name)); },null,()=>false).Show(disk.Root));
        void Tap(int id) { UiWait.Rest(runner); runner.RunOnMainSync(()=>Check.Require(Find<View>(id).PerformClick(),nameof(View.PerformClick))); }
        Task Listed(string name)=>UiWait.Rendered(runner,main,()=>Row(name)!=null,"the phone page lists "+name);
        LinearLayout under=null!; string title=null!; runner.RunOnMainSync(()=>{ under=main.Page; title=main.Title!; });
        Open(); var root=new Java.IO.File(disk.Root).CanonicalPath;
        runner.RunOnMainSync(()=>Check.Require(main.Page!=under && main.Title=="Choose Phone Folder" && string.IsNullOrEmpty(main.SupportActionBar!.Subtitle) &&
            Find<TextView>(Resource.Id.folder_hint).Text==ClientText.Get(ClientKey.PickerTick) && Names().First()==Path.GetFileName(root) &&
            Crumbs().First().Text==main.GetString(Resource.String.picker_storage) && Crumbs().All(c=>c.Enabled),"The phone page does not say where it is"));
        Tap(Resource.Id.folder_new);
        const string child="picker-child", reason="the host's reason", lost="picker-lost";
        void Name(string name) => runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=name);
        var rejected=UpdateCheckTests.Results(nameof(ClientKey.NewFolderAction),action:true);
        Name("bad/name"); Tap(global::Android.Resource.Id.Button1);
        Check.Require(sent.Count==0 && rejected().SequenceEqual([ApiResult.Invalid+"||"]),"Invalid folder name sent, exposed or not logged once");
        Name(child); Tap(global::Android.Resource.Id.Button1);
        var target=Path.Combine(disk.Root,child);
        Check.Require(sent.SequenceEqual([(root,child)]) && Directory.Exists(target),"New folder did not go through the host's command once");
        Tap(Resource.Id.folder_cancel);
        runner.RunOnMainSync(()=>Check.Require(main.Page==under && under.IsAttachedToWindow && main.Title==title && !main.FindViewById(Resource.Id.page_actions)!.IsShown,"Cancel did not bring the page below back"));
        // A refusal stays in its field; a lost answer is settled by the folder's list and is not sent again.
        var create=answer; Open(); answer=(_,_)=>new(ApiResult.Failed,Reason:reason);
        Tap(Resource.Id.folder_new); Name(lost); Tap(global::Android.Resource.Id.Button1);
        runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(Find<EditText>(Resource.Id.picker_child_name).RootView!).OfType<Google.Android.Material.TextField.TextInputLayout>().Any(v=>v.Error==reason),"A refused new folder hides its reason"));
        answer=(parent,name)=>{ create(parent,name); return new(ApiResult.Unknown); }; Tap(global::Android.Resource.Id.Button1); await Listed(lost);
        runner.RunOnMainSync(()=>Check.Require(sent.Count==3 && Row(lost)!=null && Line()==main.GetString(Resource.String.picker_uncertain),"An unconfirmed new folder is not shown, or was sent again"));
        answer=create; Tap(Resource.Id.folder_cancel); Directory.Delete(Path.Combine(disk.Root,lost));
        Check.Require(kept==false && Directory.Exists(target),"Cancel changed selection or undid creation");
        Open(); await Listed(child); Tap(Resource.Id.folder_search);
        runner.RunOnMainSync(()=>{
            var query=Find<EditText>(Resource.Id.folder_query);query.Text=child;
            Check.Require(Names().Skip(1).SequenceEqual([child]),nameof(query));
            query.Text="no-such-folder"; Check.Require(Names().Length==1 && Says(ClientText.Format(ClientKey.FilesNoResults,query.Text)),"A search without a hit does not say so");
            query.Text="";
        });
        Tap(Resource.Id.folder_save); Check.Require(kept==true,"Save did not keep the draft");
        await LoadingPhone(runner,main,disk.Root,child); runner.RunOnMainSync(()=>LittleRoom(main));
        ManyFolders(runner,main,(rows,model)=>new PhoneFolderPicker(main,_=>{},model,_=>Task.FromResult(rows),null!,null,()=>false).Show(disk.Root)); Tap(Resource.Id.folder_cancel);
        // Listed, then gone: the tap says why, and the folder on screen stays. Notices a log that gets more than the kind of the failure.
        var gone=Directory.CreateDirectory(Path.Combine(disk.Root,"picker-gone")).FullName; Open(); await Listed("picker-gone"); Directory.Delete(gone); var refused=UpdateCheckTests.Results(nameof(FolderChildren));
        runner.RunOnMainSync(()=>{
            Check.Require(Row("picker-gone")!.PerformClick() && Row(child)!=null && Line()==global::SyncShark.Core.Contracts.Text.Get(TextKey.RootLocalAccessDenied),"A folder that cannot be opened gives no reason");
        });
        Check.Require(refused() is [var line] && line.StartsWith(ApiResult.Failed+"|"+nameof(UnauthorizedAccessException)) && !line.Contains(global::SyncShark.Core.Contracts.Text.Get(TextKey.RootLocalAccessDenied)),"The folder that cannot be opened is not in the log once, by its kind: "+string.Join(", ",refused()));
        // Another page of the app ends the choice as Cancel does, and Back belongs to that page again.
        kept=null; int here=0; runner.RunOnMainSync(()=>{ here=main.Navigation.SelectedItemId; main.Navigation.SelectedItemId=here==Resource.Id.tab_home ? Resource.Id.tab_pairs : Resource.Id.tab_home; });
        runner.RunOnMainSync(()=>{
            Check.Require(kept==false && main.Page!=under && Shown<View>(Resource.Id.folder_cancel)==null,"The folder page outlived the page it was opened over");
            main.Navigation.SelectedItemId=here;
        });
    }

    /// <summary>The phone page says that it is loading until the folder has answered, then shows the rows, that there are none, or why it failed. Retry reads the folder again and keeps the ticks. Notices a failure that is missing in the log or named there with its text, which can hold the folder's path.</summary>
    private static async Task LoadingPhone(Instrumentation runner,Main main,string root,string child)
    {
        string empty=main.GetString(Resource.String.editor_empty)!,loading=ClientText.Get("LoadingRows");
        foreach(var (rows,failure,line) in new (FolderChild[],Exception?,string)[]{([new(child,true)],null,""),([],null,empty),([],new System.ComponentModel.WarningException(root),root)}) {
            var held=new TaskCompletionSource<FolderChild[]>(); var fault=failure; int reads=0; var ticked=new HashSet<string>(); var logged=UpdateCheckTests.Results(nameof(FolderChildren));
            runner.RunOnMainSync(()=>new PhoneFolderPicker(main,_=>{},(path,_,refresh)=>new(null,ticked.Contains(path),false,()=>{ ticked.Add(path); refresh(); }),
                async _=>{ reads++; var read=await held.Task; return fault==null ? read : throw fault; },null!,null,()=>false).Show(root));
            void Shows(string text,int count) => runner.RunOnMainSync(()=>Check.Require((text.Length==0 || Says(text)) && Says(loading)==(text==loading) &&
                (Retry()!=null)==(fault!=null && text!=loading) && Names().Length==count+1,"Wrong phone page, not: "+text));
            await Loading(runner,main); Shows(loading,0);
            runner.RunOnMainSync(()=>held.SetResult(rows));
            UiWait.Rest(runner); Shows(line,rows.Length);
            if(failure!=null) {
                Check.Require(logged() is [var entry] && entry.StartsWith(ApiResult.Failed+"|") && !entry.Contains(root),"The failed folder is not in the log once, or its path is");
                var name=Path.GetFileName(new Java.IO.File(root).CanonicalPath);
                runner.RunOnMainSync(()=>{
                    Check.Require(((CompoundButton)ListRow.Trailing(Row(name)!).GetChildAt(0)!).PerformClick() && Tick(name)==true && Retry()!=null && reads==1,"The folder on screen has no tick of its own, or the tick took Retry away");
                    fault=null; Check.Require(Retry()!.PerformClick(),"Cannot read the folder again");
                });
                UiWait.Rest(runner); Shows(empty,0);
                runner.RunOnMainSync(()=>Check.Require(reads==2 && Tick(name)==true,"Retry lost the tick, or did not read once"));
            }
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel)); UiWait.Rest(runner);
        }
    }

    /// <summary>What Files picks: files in Android's window, and a folder there or on the app's own page. Would notice a second file that is lost, a closed window that gives something,
    /// an answer that ends with the page that was turned away, a page that saves a tick it does not show, a page that speaks of sync, a refused folder without a reason, a folder that the log names, and a window that is missing in the log or named there with what it gave.</summary>
    internal static async Task Picking(Instrumentation runner)
    {
        const string action="Download",name="picked-child"; var context=runner.TargetContext!;
        using var disk=new TestStorage(new SharedStorage(context)); var root=new Java.IO.File(disk.Root).CanonicalPath; var child=Directory.CreateDirectory(Path.Combine(root,name)).FullName;
        using var intent=new Intent(context,typeof(Main)).AddFlags(ActivityFlags.NewTask)!; var main=UiWait.Start<Main>(runner,intent);
        string choose=ClientText.Get(ClientKey.ChooseFolder),storage=main.GetString(Resource.String.picker_storage);
        string asked=LogLine.Requested+"|",closed=LogLine.Stopped+"|"; static string Gave(int count)=>LogLine.EndedOutcome+"|"+LogLine.OperationCounts(count,0,0,0);
        static Button? Entry(string label)=>WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<Button>().LastOrDefault(b=>b.IsShown && b.Text==label);
        Task<T> Start<T>(Func<Task<T>> ask) { Task<T> answer=null!; runner.RunOnMainSync(()=>answer=ask()); return answer; }
        static Task<T> End<T>(string step,Task<T> answer)=>StageLimit.Run(step,token=>answer.WaitAsync(token));
        // Android's window answers at once with this.
        async Task<T> Answered<T>(string window,string? type,Intent? data,Func<Task<T>> ask) {
            using var filter=new IntentFilter(window); if(type!=null) filter.AddDataType(type);
            var monitor=runner.AddMonitor(filter,new Instrumentation.ActivityResult(data==null ? Result.Canceled : Result.Ok,data),true)!;
            try { var given=await ask(); Check.Require(monitor.Hits==1,"Android's window did not open once: "+window); return given; } finally { runner.RemoveMonitor(monitor); }
        }
        async Task<Task<string?>> Asked() {
            var folder=Start(()=>PhoneChoice.Folder(action,root)); await UiWait.Rendered(runner,main,()=>Entry(choose)!=null && Entry(storage)!=null,"the two places for a folder"); return folder;
        }
        async Task Own() {
            runner.RunOnMainSync(()=>Check.Require(Entry(storage)!.PerformClick(),storage)); await UiWait.Rendered(runner,main,()=>Row(name)!=null,"the app's own folder page");
            runner.RunOnMainSync(()=>Check.Require(main.Title==action && main.Page.FindViewById(Resource.Id.folder_hint) is {Visibility:ViewStates.Gone} && Names().First()==Path.GetFileName(root),"The folder page has another title or folder, or speaks of sync"));
        }
        Task<string?> Window(Intent? data)=>Answered(Intent.ActionOpenDocumentTree,null,data,async ()=>{
            var folder=await Asked(); runner.RunOnMainSync(()=>Check.Require(Entry(choose)!.PerformClick(),choose)); return await End("the answer of Android's folder window",folder);
        });
        try {
            main=await ShellNavigationTests.LivingMain(runner,main,current=>current.HasWindowFocus,"the app in front");
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_files);
            var logged=UpdateCheckTests.Results(nameof(ClientKey.ChooseFileTitle));
            string[] files=["content://example/first","content://example/second"];
            using var several=new Intent(); var clip=ClipData.NewRawUri("",global::Android.Net.Uri.Parse(files[0]))!; clip.AddItem(new ClipData.Item(global::Android.Net.Uri.Parse(files[1]))); several.ClipData=clip;
            Task<global::Android.Net.Uri[]> Files()=>End("the answer of Android's file window",Start(SystemWindow.Files));
            var picked=await Answered(Intent.ActionOpenDocument,"*/*",several,Files);
            Check.Require(picked.Select(file=>file.ToString()).SequenceEqual(files),"The picked files are others: "+picked.Length);
            Check.Require((await Answered(Intent.ActionOpenDocument,"*/*",null,Files)).Length==0,"A closed window gave a file");
            Check.Require(logged().SequenceEqual([asked,Gave(2),asked,closed]),"The file windows are not in the log: "+string.Join(", ",logged()));

            logged=UpdateCheckTests.Results(nameof(ClientKey.ChooseFolderTitle));
            var folder=await Asked(); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            Check.Require(await End("the closed question",folder)==null && logged().Length==0,"A closed question gave a folder or opened a window");
            folder=await Asked(); await Own(); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel));
            Check.Require(await End("the cancelled folder page",folder)==null,"A cancelled folder page gave a folder");
            // Saved without a tick, the question comes again.
            folder=await Asked(); await Own(); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_save));
            await UiWait.Rendered(runner,main,()=>Entry(choose)!=null,"the question after a page without a tick"); await Own();
            runner.RunOnMainSync(()=>{ Check.Require(((CompoundButton)ListRow.Trailing(Row(name)!).GetChildAt(0)!).PerformClick(),name); ScreensTests.ClickDialog(Resource.Id.folder_save); });
            Check.Require(await End("the ticked folder",folder)==child,"The folder page gave another folder than the ticked one");
            Check.Require(logged().SequenceEqual([asked,closed,asked,closed,asked,Gave(1)]),"The folder pages are not in the log: "+string.Join(", ",logged()));
            // A tick in a folder below is on the page again after the phone was turned; in another folder it is gone, so Save asks again.
            const string inner="picked-inner"; Directory.CreateDirectory(Path.Combine(child,inner));
            folder=await Asked(); await Own(); runner.RunOnMainSync(()=>Check.Require(Row(name)!.PerformClick(),name)); await UiWait.Rendered(runner,main,()=>Row(inner)!=null,"the folder below");
            runner.RunOnMainSync(()=>Check.Require(((CompoundButton)ListRow.Trailing(Row(inner)!).GetChildAt(0)!).PerformClick(),inner)); var upright=main; main=await UiWait.Opened<Main>(runner,upright.Recreate);
            await UiWait.Rendered(runner,main,()=>Tick(inner)==true,"the tick on the page of the turned phone");
            runner.RunOnMainSync(()=>Check.Require(Crumbs().Last().PerformClick(),"the folder above")); await UiWait.Rendered(runner,main,()=>Row(name)!=null && Row(inner)==null,"the folder above");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_save)); await UiWait.Rendered(runner,main,()=>Entry(choose)!=null,"the question again, because the page showed no tick");
            runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2)); Check.Require(await End("the closed question after the hidden tick",folder)==null,"A folder was given whose tick was not on the page");
            // The same for a tick that a search hides, and for a folder that is gone when the page of the turned phone reads again.
            foreach(var search in new[]{true,false}) {
                const string gone="picked-elsewhere"; var away=Path.Combine(root,gone);
                folder=await Asked(); await Own(); runner.RunOnMainSync(()=>Check.Require(((CompoundButton)ListRow.Trailing(Row(name)!).GetChildAt(0)!).PerformClick(),name));
                if(search) { runner.RunOnMainSync(()=>{ Check.Require(Find<View>(Resource.Id.folder_search).PerformClick(),"search"); Find<EditText>(Resource.Id.folder_query).Text=gone; }); await UiWait.Rendered(runner,main,()=>Row(name)==null,"the search without the ticked folder"); }
                else { Directory.Move(child,away); var before=main; main=await UiWait.Opened<Main>(runner,before.Recreate); await UiWait.Rendered(runner,main,()=>Row(gone)!=null && Row(name)==null,"the folders read again"); }
                runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_save)); await UiWait.Rendered(runner,main,()=>Entry(choose)!=null,"the question again, because the ticked folder is not shown");
                runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2)); Check.Require(await End("the closed question after the folder that is not shown",folder)==null,"A folder was given that the page did not show"); if(!search) Directory.Move(away,child);
            }

            logged=UpdateCheckTests.Results(nameof(ClientKey.ChooseFolderTitle));
            Check.Require(await Window(null)==null,"A closed window gave a folder");
            using var card=new Intent(); card.SetData(global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,"removable:child"));
            Check.Require(await Window(card)==null,"A folder that cannot be used was given");
            await UiWait.Rendered(runner,main,()=>main.FindViewById<TextView>(Resource.Id.screen_message) is {IsShown:true} said && said.Text==main.GetString(Resource.String.picker_primary),"why the folder cannot be used");
            // Java refuses a path with this character.
            const string secret="Private plan"; card.SetData(global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,FolderAccess.PrimaryVolume+secret+'\0'));
            var failed=UpdateCheckTests.Results(nameof(FolderAccess.FromTree)); Check.Require(await Window(card)==null,"A folder without a usable path was given");
            await UiWait.Rendered(runner,main,()=>main.FindViewById<TextView>(Resource.Id.screen_message) is {IsShown:true} said && said.Text==InlineFolderLoad.General,"that the folder cannot be used");
            Check.Require(failed() is [var line] && line.StartsWith(ApiResult.Failed+"|") && !line.Contains(secret),"The refused folder is not in the log, or its path is");
            // The phone is turned while Android's window is open.
            folder=await Asked(); SystemPickerStandIn window; using var redirect=new SystemPickerStandIn.Redirect(); runner.AddMonitor(redirect);
            try { window=await UiWait.Opened<SystemPickerStandIn>(runner,()=>Check.Require(Entry(choose)!.PerformClick(),choose)); } finally { runner.RemoveMonitor(redirect); }
            try {
                var turned=main; main=await UiWait.Opened<Main>(runner,turned.Recreate); Check.Require(turned!=main && !folder.IsCompleted,"The turn answered the window");
                ReturnFolder(runner,window,Path.GetRelativePath(FolderAccess.SharedRoot,child));
                Check.Require(await End("the answer after the turn",folder)==child,"The turned page got another folder");
            } finally { runner.RunOnMainSync(()=>{ if(!window.IsFinishing) window.Finish(); }); }
            Check.Require(logged().SequenceEqual([asked,closed,asked,Gave(1),asked,Gave(1),asked,Gave(1)]),"The folder windows are not in the log: "+string.Join(", ",logged()));
        } finally { runner.RunOnMainSync(()=>{ if(!main.IsFinishing) main.Finish(); }); }
    }

    internal static async Task RefusedSystemTree(Instrumentation runner,PairActivity editor)
    {
        runner.RunOnMainSync(()=>FolderSettingsTests.Expand(editor,SyncShark.Cli.Shared.OptionKeys.LocalValue));
        using var data=new Intent();
        data.SetData(global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,"removable:child"));
        using var filter=new IntentFilter(Intent.ActionOpenDocumentTree);
        var monitor=runner.AddMonitor(filter,new Instrumentation.ActivityResult(Result.Ok,data),true)!; var logged=UpdateCheckTests.Results(nameof(FolderAccess.FromTree));
        try {
            runner.RunOnMainSync(()=>Check.Require(SystemRow().PerformClick(),nameof(Resource.Id.folder_system)));
            await UiWait.Rendered(runner,editor,()=>Line()==editor.GetString(Resource.String.picker_primary),"Phone page explains the refused System tree");
            Check.Require(logged().Length==1,"The refused System tree is not in the log once: "+string.Join(", ",logged()));
        } finally { runner.RemoveMonitor(monitor); runner.RunOnMainSync(()=>ScreensTests.ClickDialog(Resource.Id.folder_cancel)); }
    }

    internal static async Task Account(Instrumentation runner,Main main)
    {
        await Phone(runner,main);
        const string account="picker-account", start="parent/current", name="created";
        var reads=new List<string>(); var writes=new List<CreateFolder>(); var asked=new List<(string Method,object Args)>();
        var reply=ApiResult.Ok; TaskCompletionSource<ApiResult>? hold=null;
        Task<ApiResult> Request(string method,object args,CancellationToken token,Func<JsonElement,Task>? page)
        {
            asked.Add((method,args)); // A check that fails here would end the process: the app asks on the main thread.
            if(args is FolderChildren list) {
                reads.Add(list.Path); return hold?.Task ?? Task.FromResult(new ApiResult(ApiResult.Ok,new FolderCursor(null)));
            }
            if(args is not CreateFolder create) return Task.FromResult(new ApiResult(ApiResult.Failed));
            writes.Add(create);
            return reply==nameof(OperationCanceledException) ? Task.FromCanceled<ApiResult>(new CancellationToken(true)) :
                Task.FromResult(new ApiResult(reply,reply==ApiResult.Ok ? create.DropboxPath() : null));
        }
        var picker=PairBrowser.AccountRoot(main,account,Request);
        bool? result=null; int exits=0; bool changed=false;
        void Open() => runner.RunOnMainSync(()=>picker.Show("/"+start,"",p=>{ result=p; exits++; },()=>changed));
        void Press(int id) => runner.RunOnMainSync(()=>Check.Require(Find<View>(id).PerformClick(),nameof(View.PerformClick)));
        void Tap(int id) {
            Press(id);
            // AlertDialog posts its button callback and dismissal after PerformClick returns.
            UiWait.Rest(runner);
        }
        void Fill() { Tap(Resource.Id.folder_new); runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=name); }
        void Create() { Fill(); Tap(global::Android.Resource.Id.Button1); }
        try {
            Open(); await UiWait.Rendered(runner,main,()=>Find<View>(Resource.Id.folder_new).Enabled); Navigation(runner,main,reads,start);
            await PartialSearch(runner,main,start,name);
            WalkerReads(runner,main); await WalkerMarks(runner,main,Tap); WalkerCreates(runner,main,Tap);
            PairBrowser? wide=null; ManyFolders(runner,main,(rows,model)=>{
                wide=PairBrowser.AccountRoot(main,account); wide.Children=_=>Task.FromResult(rows); wide.Model=model; wide.Show(start,"",_=>{},()=>false);
            }); runner.RunOnMainSync(wide!.Detach); await StartsAtTop(runner,main);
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
                reply=status; hold=new(); var count=reads.Count; var sent=writes.Count; Fill(); Press(global::Android.Resource.Id.Button1); await Loading(runner,main);
                Check.Require(reads.Count==count+1 && reads.Last()==start && writes.Count==sent+1,"Uncertain create was retried or not reconciled in the original parent");
                runner.RunOnMainSync(()=>Check.Require(!Find<View>(Resource.Id.folder_new).Enabled,"Create enabled before refresh"));
                runner.RunOnMainSync(()=>hold.SetResult(new ApiResult(ApiResult.Ok,new FolderCursor(null)))); await UiWait.Rendered(runner,main,()=>Find<View>(Resource.Id.folder_new).Enabled); hold=null;
                runner.RunOnMainSync(()=>Check.Require(Find<View>(Resource.Id.folder_new).Enabled && writes.Count==sent+1,"Refresh did not allow explicit retry, or submitted another create"));
            }
            foreach(var (method,args) in asked)
                if(args is FolderChildren list) Check.Require(method==ScreenHost.Method(nameof(FolderChildren)) && list.Account==account && list.Pair==null && list.Side==null,"Listing escaped account scope");
                else Check.Require(method==ScreenHost.Method(nameof(CreateFolder)) && args is CreateFolder create && create==new CreateFolder(account,start,name),"Unexpected Create target");
        } finally { runner.RunOnMainSync(()=>{ picker.Detach(); main.Navigation.SelectedItemId=Resource.Id.tab_settings; main.Navigation.SelectedItemId=Resource.Id.tab_pairs; }); }
    }

    private static async Task PartialSearch(Instrumentation runner,Main main,string start,string name) {
        var asked=new List<object>();
        async Task<ApiResult> Search(string method,object args,CancellationToken token,Func<JsonElement,Task>? page) {
            asked.Add(args);
            if(args is ItemSearch) await page!(JsonSerializer.SerializeToElement(new[]{new FolderChild(name,true,Folder:start),new FolderChild(name,true,Folder:name)},JsonSerializerOptions.Web));
            return new ApiResult(ApiResult.Partial);
        }
        var picker=PairBrowser.AccountRoot(main,name,Search);
        runner.RunOnMainSync(()=>picker.Show(start,name,_=>{},()=>false));
        try {
            await UiWait.Rendered(runner,main,()=>Says(main.GetString(Resource.String.editor_partial)!));
            runner.RunOnMainSync(()=>Check.Require(asked.All(args=>args is ItemSearch) && Names().Length==3 && Retry()!=null,nameof(ItemSearch)));
        } finally { runner.RunOnMainSync(picker.Detach); }
    }

    /// <summary>A folder with more folders than fit starts with its path and its hint in sight, with touch and without, also when it is opened from the end of such a list and its rows are there at once. Without touch the focus never leaves the list while the folder opens.
    /// Would notice a list that starts below its head, one that keeps the place of the folder before, and a focus that jumps to the bar, also when it comes back.</summary>
    private static async Task StartsAtTop(Instrumentation runner,Main main)
    {
        const string start="long-list"; FolderChild[] rows=[..Enumerable.Range(0,200).Select(at=>new FolderChild("item-"+at,true))]; var last=rows[^1].Name;
        bool found=false; runner.RunOnMainSync(()=>found=main.Window!.DecorView.IsInTouchMode); Exception? bodyFailure=null;
        try {
            foreach(var touch in new[]{false,true}) {
                var picker=PairBrowser.AccountRoot(main,start); picker.Children=_=>Task.FromResult(rows);
                void Top(string folder) { UiWait.Rest(runner); runner.RunOnMainSync(()=>{
                    var list=Find<ListView>(Resource.Id.folder_children); var first=list.GetChildAt(0)!;
                    Check.Require(list.CanScrollVertically(1) && list.FirstVisiblePosition==0 && first.Top==0 && Find<TextView>(Resource.Id.folder_hint).Text==ClientText.Get(ClientKey.PickerTick) && Crumbs().Length!=0 && Names().First()==folder,
                        $"{folder} does not start at its top, touch {touch}: line {list.FirstVisiblePosition} at {first.Top}");
                }); }
                // Android reports each change of focus right after it was made, also one that is undone later.
                bool stayed=true; ListView? folders=null; var window=main.Window!.DecorView.ViewTreeObserver!; void Moved(object? sender,ViewTreeObserver.GlobalFocusChangeEventArgs e) => stayed&=folders!.HasFocus;
                try {
                    await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"Main has the window focus");
                    await Enter(touch);
                    runner.RunOnMainSync(()=>picker.Show(start,"",_=>{},()=>false)); Top(start);
                    runner.RunOnMainSync(()=>{ var row=Reach(last)!; folders=Find<ListView>(Resource.Id.folder_children); window.GlobalFocusChange+=Moved; Check.Require((touch || row.RequestFocus()) && row.PerformClick(),last); }); Top(last);
                    runner.RunOnMainSync(()=>Check.Require(touch || stayed && Find<ListView>(Resource.Id.folder_children).HasFocus,"The focus left the list of the opened folder"));
                } finally { runner.RunOnMainSync(()=>{ window.GlobalFocusChange-=Moved; picker.Detach(); }); }
            }
        } catch(Exception error) { bodyFailure=error; throw; }
        finally {
            try { await Enter(found); }
            catch(Exception cleanup) when(bodyFailure!=null) { throw new AggregateException(bodyFailure!,cleanup); } // The first failure stays the first.
        }

        // An open window takes a requested mode in only at a new layout, so leave or enter it with a real key or touch.
        async Task Enter(bool touch) {
            bool inTouch=false; int[] at=new int[2]; int width=0,height=0;
            runner.RunOnMainSync(()=>{ var decor=main.Window!.DecorView; inTouch=decor.IsInTouchMode; decor.GetLocationOnScreen(at); width=decor.Width; height=decor.Height; });
            if(inTouch==touch) return;
            if(touch) {
                var when=global::Android.OS.SystemClock.UptimeMillis();
                using var down=MotionEvent.Obtain(when,global::Android.OS.SystemClock.UptimeMillis(),MotionEventActions.Down,at[0]+width/2f,at[1]+height/2f,0)!;
                using var cancel=MotionEvent.Obtain(when,global::Android.OS.SystemClock.UptimeMillis(),MotionEventActions.Cancel,at[0]+width/2f,at[1]+height/2f,0)!;
                try { runner.SendPointerSync(down); runner.SendPointerSync(cancel); } finally { down.Recycle(); cancel.Recycle(); }
            } else runner.SendKeyDownUpSync(Keycode.DpadDown);
            await UiWait.Rendered(runner,main,()=>main.Window!.DecorView.IsInTouchMode==touch,"touch "+touch);
        }
    }

    /// <summary>With text at 1.5, between all the bars of the pair page, with its title, its way back, the bell, Cancel and Save: a whole folder row can be scrolled to on a phone on its side. On an upright one with its keyboard open the search stays whole above the list, and a whole row can be scrolled to while the title has one line; with a title of two lines only the picture and the name of a folder have room.
    /// Would notice a path, a sign or a hint that keeps its room above the list, and a sign that got smaller.</summary>
    private static void LittleRoom(Main main)
    {
        const int longer=720,shorter=360; // The picture profile of large text, in dp.
        const int bars=24,keyboard=280; // The status bar and the line for gestures, each, and a keyboard above that line.
        var config=new global::Android.Content.Res.Configuration(main.Resources!.Configuration){FontScale=1.5f};
        using var context=new ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        var inflater=LayoutInflater.From(context)!; inflater.Factory2=main.LayoutInflater.Factory2; // Texts get the line height of the app.
        var chosen=ClientText.Get(ClientKey.DropboxFolderBrowserTitle);
        foreach(var (upright,title,lines) in new[]{(false,chosen,1),(true,"here",1),(true,chosen,2)}) {
            var shell=inflater.Inflate(Resource.Layout.screen_shell,null)!; var bar=shell.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!;
            // As the screens of the app set up their bar: long words take a second line.
            bar.ChildViewAdded+=(_,e)=>{ if(e.Child is TextView words) { words.SetSingleLine(false); words.SetMaxLines(2); } };
            bar.Title=title; bar.NavigationIcon=ActivityIcon.Sign(context,GlyphPaths.Next);
            var bell=bar.Menu!.Add(0,Resource.Id.notices_action,0,ClientText.Get(ClientKey.Notices))!; bell.SetShowAsAction(ShowAsAction.Always); bell.SetActionView(Resource.Layout.notice_bell);
            DetailSheet.Pair(shell.FindViewById<LinearLayout>(Resource.Id.page_buttons)!,ClientText.Get(ClientKey.Cancel),()=>{},ClientText.Get(ClientKey.Save),()=>{}); shell.FindViewById(Resource.Id.page_actions)!.Visibility=ViewStates.Visible;
            var body=shell.FindViewById<FrameLayout>(Resource.Id.screen_body)!; var root=inflater.Inflate(Resource.Layout.folder_task,body,false)!; body.AddView(root);
            FolderNavigation.Signs(root); var hint=root.FindViewById<TextView>(Resource.Id.folder_hint)!; hint.Text=ClientText.Get(ClientKey.PickerUntick);
            var items=new FolderItems(root,_=>{}); FolderNavigation.Search(root,"",()=>{});
            FolderNavigation.Crumbs(root,ClientText.Get(ClientKey.DropboxTop),"","above/here",PathNames.Child,_=>{},here:false);
            items.Update("here","here",[..Enumerable.Range(0,20).Select(at=>(new FolderChild("folder-"+at,true),"here/folder-"+at))],false,(_,_,_)=>new("state",true,false,()=>{}),()=>{});
            var list=root.FindViewById<ListView>(Resource.Id.folder_children)!; float unit=context.Resources!.DisplayMetrics!.Density;
            void Lay(int below) {
                int width=(int)((upright ? shorter : longer)*unit),height=(int)((upright ? longer : shorter)*unit); shell.SetPadding(0,(int)(bars*unit),0,(int)(below*unit));
                shell.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(height,MeasureSpecMode.Exactly)); shell.Layout(0,0,width,height);
            }
            Lay(bars); int stands=UiWait.Tree(bar).OfType<TextView>().Single(v=>v.Text==title).Layout!.LineCount; Check.Require(stands==lines,$"\"{title}\" stands on {stands} lines, upright {upright}");
            int target=context.Resources.GetDimensionPixelSize(Resource.Dimension.touch_target); var search=root.FindViewById(Resource.Id.folder_search)!;
            Check.Require(new[]{search,root.FindViewById(Resource.Id.folder_new)!}.All(sign=>sign.Width>=target && sign.Height>=target) && hint.Layout!.Height<=hint.Height,"A sign beside the path is smaller than a finger, or the hint is cut off");
            if(upright) {
                Check.Require(search.PerformClick(),nameof(Resource.Id.folder_search)); Lay(bars); var box=root.FindViewById(Resource.Id.folder_search_box)!; int whole=box.Height; Lay(bars+keyboard);
                Check.Require(whole>0 && box.Height==whole && box.Top>=0 && box.Bottom<=list.Top && list.Bottom<=body.Height,"The open search is not whole above the folders");
            }
            list.SetSelection(list.HeaderViewsCount+1); Lay(upright ? bars+keyboard : bars);
            var row=Enumerable.Range(0,list.ChildCount).Select(at=>list.GetChildAt(at)!).SingleOrDefault(v=>v.FindViewById<TextView>(Resource.Id.row_title)?.Text=="folder-0");
            bool Whole(View part) { using var seen=new global::Android.Graphics.Rect(); part.GetDrawingRect(seen); list.OffsetDescendantRectToMyCoords(part,seen); return part.Height>0 && seen.Top>=0 && seen.Bottom<=list.Height; }
            Check.Require(row!=null && (lines==2 ? new[]{row.FindViewById(Resource.Id.row_icon)!,row.FindViewById(Resource.Id.row_title)!} : [row]).All(Whole),$"No whole folder, upright {upright}, a title of {lines} lines: {row?.Top}-{row?.Bottom} of {list.Height} below a bar of {bar.Height}, at {unit}");
        }
    }

    /// <summary>A folder page with many folders builds only the rows that fit, also after scrolling through it; each row shows its own folder and tick, and the last one can be ticked. Files have no row there.
    /// Would notice a row for each folder, and a used row that keeps the folder or the tick of before.</summary>
    private static void ManyFolders(Instrumentation runner,Main main,Action<FolderChild[],Func<string,FolderChild,Action,FolderRow>> show)
    {
        const int many=200; static string Item(int at)=>$"item-{at:000}"; var ticked=new HashSet<string>(); string last=Item(many-1);
        FolderChild[] rows=[..Enumerable.Range(0,many).Select(at=>new FolderChild(Item(at),true)),..Enumerable.Range(0,many).Select(at=>new FolderChild("file-"+at,false))];
        runner.RunOnMainSync(()=>show(rows,(path,_,refresh)=>{ var name=path[(path.LastIndexOf('/')+1)..]; return new(name,ticked.Contains(name),false,()=>{ if(!ticked.Remove(name))ticked.Add(name); refresh(); }); }));
        UiWait.Rest(runner);
        runner.RunOnMainSync(()=>{
            var list=Find<ListView>(Resource.Id.folder_children); var lines=(FolderLines)((HeaderViewListAdapter)list.Adapter!).WrappedAdapter!; var line=(View row)=>lines[list.GetPositionForView(row)-list.HeaderViewsCount];
            // The rows on screen, each read against the folder it stands for.
            View[] Seen() {
                View[] seen=[..InlineTreeTests.Laid(list).Where(v=>v.Id==Resource.Id.row_title).Select(v=>(View)v.Parent!.Parent!).Where(v=>v.Id!=Resource.Id.folder_system)];
                foreach(var row in seen.Where(row=>line(row).Opens)) {
                    var name=line(row).Child!.Name;
                    Check.Require(row.FindViewById<TextView>(Resource.Id.row_title)!.Text==name && row.FindViewById<TextView>(Resource.Id.row_detail)!.Text==name && InlineTreeTests.Tick(row).Checked==ticked.Contains(name),"A row shows another folder or tick than its own: "+name);
                }
                return seen;
            }
            int top=InlineTreeTests.Line(list,Item(0));
            View At(int at) { list.SetSelection(top+at); Seen(); return Row(Item(at)) ?? throw new InvalidDataException("Not in the list: "+Item(at)); }
            var first=Seen(); int fit=list.Height/first.Min(row=>row.Height)+2; // One more can be cut at either end.
            Check.Require(Enumerable.Range(0,lines.Count).Count(at=>lines[at].Opens)==many && first.Length<=fit && fit<many,$"{first.Length} rows were built for {lines.Count} lines; {fit} fit");
            global::Android.Util.Log.Info("SyncTests",$"{nameof(ManyFolders)}: {first.Length} rows for {many} folders");
            var used=first.ToHashSet(); for(int at=0;at<many;at++) { At(at); used.UnionWith(Seen()); }
            Check.Require(used.Count<many/2,$"Scrolling built {used.Count} rows where {first.Length} are seen at once");
            var box=InlineTreeTests.Tick(At(many-1)); var before=Seen(); int place=list.FirstVisiblePosition;
            Check.Require(box.PerformClick() && !Seen().Except(before).Any() && ticked.SetEquals([last]) && list.FirstVisiblePosition==place,"The last folder cannot be ticked, or the tick built a row or moved the list");
            At(0); At(many-1);
        });
    }

    /// <summary>Late, failed and cancelled reads of the pair's own listing, through a stand-in that counts them.</summary>
    private static void WalkerReads(Instrumentation runner,Main main)
    {
        const string top="walked",inner="inner",deep=top+"/"+inner,other="other",late="late",on="on",off="off";
        FolderChild[] listed=[new(inner,true),new(other,true)];
        var reads=new List<string>(); var painted=new List<string>(); bool ticked=true; int exits=0,dropped=0;
        var held=new TaskCompletionSource<FolderChild[]>(); Func<Task<FolderChild[]>> answer=()=>held.Task;
        var unasked=new List<string>(); // The pair's own listing answers here, never the host.
        var picker=PairBrowser.AccountRoot(main,top,(method,_,_,_)=>{ unasked.Add(method); return Task.FromResult(new ApiResult(ApiResult.Failed)); });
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
        var account=PairBrowser.AccountRoot(main,top,(_,args,token,_)=>{ sent.Add(args); direct=token; return listing.Task; });
        try {
            Open(picker);
            runner.RunOnMainSync(()=>{ Shows(ClientText.Get("LoadingRows")); Up(); Shows("",inner,other); held.SetResult([new(late,true)]); });
            UiWait.Rest(runner);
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
            ListView rows=null!; LinearLayout below=null!; View? loader=null;
            (int,View?) Page() => (rows.ChildCount,below.GetChildAt(0));
            var before=default((int,View?));
            runner.RunOnMainSync(()=>{
                rows=Find<ListView>(Resource.Id.folder_children); below=Find<LinearLayout>(Resource.Id.folder_below); loader=below.GetChildAt(0);
                before=Page(); painted.Clear();
                Check.Require(Find<View>(Resource.Id.folder_cancel).PerformClick() && exits==1,"Cancel did not close once");
                held.SetResult(listed);
            });
            UiWait.Rest(runner);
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
            UiWait.Rest(runner); Check.Require(unasked.Count==0,string.Join(", ",unasked));
        } finally { runner.RunOnMainSync(()=>{ picker.Detach(); account.Detach(); }); }
    }

    /// <summary>The folder on screen has the mark of the row it was opened by, while its own rows are read, after Refresh and after a folder in it; only a new listing of the folder above changes it. A folder that was not opened by a row has no mark.</summary>
    private static async Task WalkerMarks(Instrumentation runner,Main main,Action<int> tap)
    {
        const string top="marked",inner="inner",deep="deep",made="made",path=top+"/"+inner;
        var marks=new Dictionary<string,bool>(); var created=""; bool appeared=true; TaskCompletionSource<FolderChild[]>? held=null; var asked=new List<object>();
        var picker=PairBrowser.AccountRoot(main,top,(_,args,_,_)=>{ asked.Add(args); return Task.FromResult(new ApiResult(ApiResult.Ok,"/"+created)); });
        FolderChild[] own=[new(deep,true)];
        picker.Children=folder=>folder==path && held!=null ? held.Task : Task.FromResult<FolderChild[]>(folder==top ? [new(inner,true,Appeared:appeared)] : folder==path ? own : []);
        picker.Model=(folder,child,_)=>{ marks[folder]=child.Appeared; return new(null,false,false,()=>{}); };
        // The marks are of the last painting only.
        void Marked(string folder,bool expected,string step) => runner.RunOnMainSync(()=>{ marks.Clear(); picker.Paint(); Check.Require(Names().First()==PathNames.Name(folder) && marks[folder]==expected,"The mark of the folder on screen is wrong "+step); });
        void Press(string name) => runner.RunOnMainSync(()=>Check.Require(Row(name)!.PerformClick(),name));
        void Enter(string name) { Press(name); UiWait.Rest(runner); }
        void Up() { runner.RunOnMainSync(()=>Check.Require(Crumbs()[^1].PerformClick(),"Cannot go to the parent folder")); UiWait.Rest(runner); }
        void Make(string folder) { created=folder; tap(Resource.Id.folder_new); runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=PathNames.Name(folder)); tap(global::Android.Resource.Id.Button1); }
        try {
            runner.RunOnMainSync(()=>picker.Show(top,"",_=>{},()=>false)); UiWait.Rest(runner);
            held=new(); Press(inner); await Loading(runner,main); Marked(path,true,"while its rows are read for the first time");
            runner.RunOnMainSync(()=>Check.Require(Find<View>(Resource.Id.folder_refresh).PerformClick(),"Cannot refresh during that read")); await Loading(runner,main); Marked(path,true,"after Refresh during that read");
            runner.RunOnMainSync(()=>Check.Require(Says(ClientText.Get("LoadingRows")),"The read had already ended"));
            runner.RunOnMainSync(()=>held!.SetResult(own)); UiWait.Rest(runner); held=null; Marked(path,true,"after its row was opened");
            Enter(deep); Up(); Marked(path,true,"after a folder in it");
            appeared=false; tap(Resource.Id.folder_refresh); Marked(path,true,"after Refresh, which does not read the folder above");
            Make(path+"/"+made); Marked(path+"/"+made,false,"in a new folder"); Up(); Marked(path,true,"after a new folder in it");
            Up(); Enter(inner); Marked(path,false,"after its newer row was opened");
            Up(); appeared=true; tap(Resource.Id.folder_refresh); Enter(inner); Marked(path,true,"after the folder above was read again"); Up();
            Make(path); Marked(path,false,"after the page had left it and a new folder has its path");
            Check.Require(asked.All(args=>args is CreateFolder),nameof(CreateFolder));
        } finally { runner.RunOnMainSync(picker.Detach); }
    }

    /// <summary>The pair's list is thrown away before the one read that follows a create, and a refusal reads nothing.</summary>
    private static void WalkerCreates(Instrumentation runner,Main main,Action<int> tap)
    {
        const string parent="walked",name="created";
        var steps=new List<string>(); var asked=new List<object>(); Func<Task<ApiResult>> reply=null!;
        var picker=PairBrowser.AccountRoot(main,parent,(_,args,_,_)=>{
            asked.Add(args); steps.Add(nameof(CreateFolder)); return reply();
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
                reply=answer; runner.RunOnMainSync(()=>picker.Show(parent,"",_=>{},()=>false));
                steps.Clear(); var logged=UpdateCheckTests.Results(nameof(CreateFolder)); bool thrown=answer().IsFaulted;
                tap(Resource.Id.folder_new); runner.RunOnMainSync(()=>Find<EditText>(Resource.Id.picker_child_name).Text=name); tap(global::Android.Resource.Id.Button1);
                Check.Require(steps.SequenceEqual(after.Prepend(nameof(CreateFolder))),"Wrong steps after a create: "+string.Join(", ",steps));
                Check.Require(logged().Length==(thrown ? 1 : 0),"A create that failed is not in the log once: "+string.Join(", ",logged()));
                if(after.Length==0) { Conflict(runner,main,name); tap(global::Android.Resource.Id.Button2); }
                runner.RunOnMainSync(()=>Check.Require(Says(empty) && Line()==(line==empty ? "" : line) && Find<View>(Resource.Id.folder_new).Enabled,"Wrong line after a create: "+line));
            }
            Check.Require(asked.All(args=>args is CreateFolder),nameof(CreateFolder));
        } finally { runner.RunOnMainSync(picker.Detach); }
    }

    private static void Submit(EditText box,string text) { box.Text=text; box.OnEditorAction(ImeAction.Search); }

    private static T? Shown<T>(int id) where T:View => WindowInspector.GlobalWindowViews.Select(v=>{ InlineTreeTests.Laid(v); return v.FindViewById<T>(id); }).LastOrDefault(v=>v?.IsShown==true);
    private static T Find<T>(int id) where T:View => Shown<T>(id) ?? throw new InvalidDataException("Not on screen: "+id);
    /// <summary>The message above the rows; a page without one hides it.</summary>
    private static string Line() => Shown<TextView>(Resource.Id.folder_message)?.Text ?? "";
    private static IEnumerable<View> Below() => Shown<LinearLayout>(Resource.Id.folder_below) is {} below ? UiWait.Tree(below) : [];
    /// <summary>Whether this stands below the rows.</summary>
    private static bool Says(string text) => Below().OfType<TextView>().Any(v=>v.IsShown && v.Text==text);
    /// <summary>Waits for the loading line while a test holds the read. Its fin is drawn without end, so the main thread does not rest until the read has ended.</summary>
    private static Task Loading(Instrumentation runner,Main main) => UiWait.Rendered(runner,main,()=>Says(ClientText.Get("LoadingRows")),"the folder page says that it is loading");
    private static Button? Retry() => Below().OfType<Button>().SingleOrDefault(b=>b.IsShown && b.Text==ClientText.Get(ClientKey.Retry));
    /// <summary>The folder on screen, then its rows.</summary>
    private static string[] Names() => Shown<ListView>(Resource.Id.folder_children) is {} list ? [..Enumerable.Range(0,list.ChildCount).Select(i=>list.GetChildAt(i)!)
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
            Check.Require(main.Title==ClientText.Get(ClientKey.DropboxFolderBrowserTitle) && string.IsNullOrEmpty(main.SupportActionBar!.Subtitle) && Names().First()==PathNames.Name(start),"The page does not say where it is");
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
        await BackWhileHeld(runner,main,fixture,saved);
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

    /// <summary>Does this while the Dropbox tree of the account is locked, so that no list of it is answered.</summary>
    private static async Task WhileHeld(FakeDropbox cloud,Func<Task> work)
    {
        using var release=new ManualResetEventSlim(); var locked=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder=StageLimit.Run("the held Dropbox tree is let go",token=>Task.Run(()=>{
            if(!Monitor.TryEnter(cloud.Tree.Lock,Check.HangLimit)) throw new TimeoutException("the lock of the Dropbox tree");
            try { locked.SetResult(); release.Wait(token); } finally { Monitor.Exit(cloud.Tree.Lock); }
        }));
        try { await StageLimit.Run("the Dropbox tree is held",token=>locked.Task.WaitAsync(token)); await work(); }
        finally { release.Set(); await holder; }
    }

    /// <summary>On the phone page two folders are ticked instead of the pair's folder, and one is unticked again while Dropbox does not answer yet. Back does nothing until the answer is there: then the tap counts, or after a failed list both ticks are as before. After that Back asks and closes the page.
    /// Would notice a Back that offers to discard the ticks while the tap is still being worked out.</summary>
    private static async Task BackWhileHeld(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string first="held-first",second="held-second"; string top=Path.GetFileName(saved.LocalRoot); string[] folders=[first,second];
        var cloud=fixture.Accounts[saved.ConnectionId]; var made=new List<Action>(); PairActivity activity=null!; int? injected=null; // The list takes each made item away again; injected is the next listing's number for a failure that no tap used.
        void Tap(string name,bool ticked) => runner.RunOnMainSync(()=>Check.Require(Tick(name)!=ticked && ((CompoundButton)ListRow.Trailing(Row(name)!).GetChildAt(0)!).PerformClick() && Tick(name)==ticked,"Cannot tap "+name));
        bool Asks() => WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById<TextView>(global::Android.Resource.Id.Message)?.Text==activity.GetString(Resource.String.picker_discard));
        bool Busy() => activity.Window!.Attributes!.Flags.HasFlag(WindowManagerFlags.NotTouchable);
        try {
            foreach(var name in folders) {
                string local=Path.Combine(saved.LocalRoot,name),address=PathNames.RootedDropboxPath(saved.RemoteRoot,name);
                Directory.CreateDirectory(local); made.Add(()=>Directory.Delete(local)); cloud.User.CreateFolder(address); made.Add(()=>cloud.User.Delete(address));
            }
            await StageLimit.Run("store takes the pair's rules away",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules with {FirstSynced=true,Exclusions=[],Removals=[]},token));
            foreach(bool fails in new[]{false,true}) {
                activity=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id));
                await UiWait.Rendered(runner,activity,()=>activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true && activity.Pairs.Any(p=>p.Definition.Id==saved.Id && p.Definition.Rules is {Exclusions.Count:0,Removals.Count:0}),"the pair without rules");
                if(fails) { injected=cloud.Faults.Begin(nameof(IRemoteReader.ChildrenAsync))+1; cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,1,FaultKind.ListingFailed)); }
                await WhileHeld(cloud,async()=>{
                    runner.RunOnMainSync(()=>FolderSettingsTests.Expand(activity,SyncShark.Cli.Shared.OptionKeys.LocalValue));
                    await UiWait.Rendered(runner,activity,()=>Row(first)!=null && Row(second)!=null,"the phone's rows");
                    Tap(top,false); Tap(first,true); Tap(second,true); Tap(second,false);
                    bool touchMode=activity.FindViewById(Resource.Id.screen_shell)!.IsInTouchMode;
                    try {
                        runner.RunOnMainSync(()=>{
                            Check.Require(Busy(),"The tap does not wait for the list of Dropbox");
                            activity.Message(nameof(BackWhileHeld));
                            Check.Require(activity.FindViewById(Resource.Id.screen_message)!.IsImportantForAccessibility
                                && !activity.FindViewById(Resource.Id.screen_bar)!.IsImportantForAccessibility && !activity.FindViewById(Resource.Id.peer_frame)!.IsImportantForAccessibility
                                && !activity.FindViewById(Resource.Id.page_actions)!.IsImportantForAccessibility && !activity.FindViewById(Resource.Id.peer_navigation)!.IsImportantForAccessibility
                                && !activity.FindViewById(Resource.Id.folder_cancel)!.IsImportantForAccessibility && !activity.FindViewById(Resource.Id.folder_save)!.IsImportantForAccessibility,
                                "The message line is hidden from accessibility while the tap waits, or the bars, page or buttons are offered");
                            Check.Require(!activity.FindViewById(Resource.Id.folder_cancel)!.RequestFocusFromTouch() && !activity.FindViewById(Resource.Id.folder_save)!.RequestFocusFromTouch(),"Cancel or Save takes the focus while the tap is worked out");
                            activity.OnBackPressedDispatcher.OnBackPressed();
                            Check.Require(!Asks() && Row(second)!=null,"Back leaves the page while a tap is still being worked out");
                        });
                    } finally { runner.SetInTouchMode(touchMode); }
                });
                await UiWait.Rendered(runner,activity,()=>!Busy(),"the tap ends");
                runner.RunOnMainSync(()=>{
                    Check.Require(Tick(first)==true && Tick(second)==fails,"The page has other ticks after "+(fails ? "a failed list" : "the tap"));
                    activity.OnBackPressedDispatcher.OnBackPressed(); Check.Require(Asks(),"Back does not ask about the ticks"); ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
                });
                await UiWait.Rendered(runner,activity,()=>Row(second)==null && activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true,"the page closes");
                runner.RunOnMainSync(activity.Finish); await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"back from the editor"); activity=null!;
            }
        } finally {
            try {
                if(activity!=null) runner.RunOnMainSync(activity.Finish);
                await StageLimit.Run("store restores the saved rules",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules,token));
            } finally {
                if(injected is {} occurrence) cloud.Faults.Take(nameof(IRemoteReader.ChildrenAsync),0,occurrence);
                foreach(var takeAway in made) takeAway();
            }
        }
    }

    private static async Task CheckSavedListing(Instrumentation runner,PairActivity activity,Main main,PairDef saved,FakeDropbox cloud,string both,string only) {
        cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync),0,2,FaultKind.ListingFailed));
        runner.RunOnMainSync(()=>FolderSettingsTests.FirstSync(activity,false));
        // The Dropbox side cannot answer while its tree is locked: the phone's own rows are shown all the same, and the mark follows.
        await WhileHeld(cloud,async()=>{
            runner.RunOnMainSync(()=>FolderSettingsTests.Expand(activity,SyncShark.Cli.Shared.OptionKeys.LocalValue));
            await UiWait.Rendered(runner,activity,()=>Row(only)!=null,"the phone's rows do not wait for Dropbox");
        });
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
        var next=await StageLimit.Run("the next Dropbox listing",token=>main.Host.Request(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(saved.Id,SetExclusion.Remote,"",SingleSide:true)).WaitAsync(token));
        Check.Require(next.Status==ApiResult.Partial,"Saved Phone listing skipped or repeated the opposite parent");
    }

    /// <summary>Search, walking and a new activity keep the draft and the pair's cached Dropbox listing.</summary>
    private static async Task SavedDropbox(Instrumentation runner,Main main,TestHost fixture,PairDef saved)
    {
        const string on="listed-on",off="listed-off",leaf="listed-child",padded=" "+leaf+" "; var general=global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed);
        // The pair's folders come through the pair, a search goes to its account, and that one is not connected.
        var missing=global::SyncShark.Core.Contracts.Text.Get(TextKey.AccountMissing);
        var cloud=fixture.Accounts[saved.ConnectionId];
        string Remote(string path) => PathNames.RootedDropboxPath(saved.RemoteRoot,path);
        PairActivity activity=null!;
        EditText? Query() => activity.FindViewById<EditText>(Resource.Id.folder_query);
        bool SearchFailed(string text) => Query()?.Text==text && Says(missing);
        void Expand() => FolderSettingsTests.Expand(activity,SetExclusion.Remote);
        cloud.User.CreateFolder(Remote(on+"/"+leaf)); cloud.User.CreateFolder(Remote(off));
        try {
            await StageLimit.Run("store seeds the saved Dropbox rule",token=>fixture.Store.Pairs.SetRulesAsync(saved.Id,_=>saved.Rules with {FirstSynced=true,Exclusions=[new(off,Kept.Remote)]},token));
            activity=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,saved.Id));
            await UiWait.Rendered(runner,activity,()=>activity.FindViewById(Resource.Id.editor_fields)?.IsShown==true && activity.Pairs.Any(p=>p.Definition.Rules.Exclusions.Any(e=>e.Path==off)));
            await InlineSearch(runner,activity,on,missing); runner.RunOnMainSync(Expand);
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
            var next=await StageLimit.Run("the next Dropbox listing",token=>main.Host.Request(ScreenHost.Method(nameof(FolderChildren)),new FolderChildren(saved.Id,SetExclusion.Remote,"",SingleSide:true)).WaitAsync(token));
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
    private static async Task InlineSearch(Instrumentation runner,PairActivity activity,string text,string refusal)
    {
        bool Says(View tree,string line) => InlineTreeTests.Laid(tree).OfType<TextView>().Any(v=>v.IsShown && v.Text==line);
        View found=null!;
        runner.RunOnMainSync(()=>{
        var tree=FolderSettingsTests.Card(activity,SetExclusion.Remote);
        int Rows() => InlineTreeTests.Laid(tree).Count(v=>v.Id==Resource.Id.row_title);
        var box=UiWait.Tree(tree).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query); int listed=Rows();
        UiWait.Tree(tree).Single(v=>v.Id==Resource.Id.folder_search).PerformClick();
        for(int i=1;i<=text.Length;i++) box.Text=text[..i];
        Check.Require(listed!=0 && Rows()==listed,"Typing started a search in the Dropbox tree");
        var ended=UpdateCheckTests.Results(nameof(ItemSearch)); box.OnEditorAction(ImeAction.Search);
        // The account can have refused already. Then the log has the search and the tree says why; until then the tree says that it is loading.
        Check.Require(Rows()==0 && Says(tree,ended().Length==0 ? ClientText.Get("LoadingRows") : refusal),"Submitting did not start the search in the Dropbox tree, or shows a blank tree");
        found=tree;
        });
        await UiWait.Rendered(runner,activity,()=>Says(found,refusal),"the failed search says so in its tree");
        runner.RunOnMainSync(()=>{
            var box=UiWait.Tree(found).OfType<EditText>().Single(v=>v.Id==Resource.Id.folder_query);
            box.Text=""; Check.Require(InlineTreeTests.Laid(found).Any(v=>v.Id==Resource.Id.row_title) && !Says(found,refusal),"Emptying the search did not bring the Dropbox tree back");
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
        var name=ClientText.Get(ClientKey.NewFolder); const string create=nameof(IRemoteWriter.CreateFoldersAsync);
        ViewGroup Tree() => FolderSettingsTests.Card(activity,SetExclusion.Remote);
        int before=faults.Begin(create); // Counts itself too.
        faults.Add(new(create,0,1,FaultKind.LostAfterWrite));
        runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(Tree()).Single(v=>v.ContentDescription==ClientText.Get(ClientKey.NewFolderAction)).PerformClick(),"Cannot create in the Dropbox tree"));
        await UiWait.Rendered(runner,activity,()=>InlineTreeTests.Row(Tree(),name)!=null,"the tree shows the folder whose creation was not confirmed");
        Check.Require(faults.PendingCount==0,"The create did not lose its answer");
        runner.RunOnMainSync(()=>{
            Check.Require(InlineTreeTests.Laid(Tree()).OfType<TextView>().Count(v=>v.Id==Resource.Id.row_title && v.Text!.StartsWith(name,StringComparison.Ordinal))==1,"The unconfirmed create was sent again");
            var line=activity.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(line.IsShown && line.Text==global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed) && Tree().FindViewById(Resource.Id.editor_input)==null,"The unconfirmed create does not say that it may have taken effect, or offers a rename: "+line.Text);
        });
        Check.Require(faults.Begin(create)==before+2,"The unconfirmed create was sent again");
    }

    private static bool? Tick(string title) => Row(title) is {} row ? ((CompoundButton)ListRow.Trailing(row).GetChildAt(0)!).Checked : null;

    private static View? Row(string title) {
        var list=Shown<ListView>(Resource.Id.folder_children);
        return list==null?null:Enumerable.Range(0,list.ChildCount).Select(i=>list.GetChildAt(i)!).SingleOrDefault(v=>v.FindViewById<TextView>(Resource.Id.row_title)?.Text==title);
    }

    /// <summary>The row of this folder on the folder page, scrolled to; null while it is not listed.</summary>
    internal static View? Reach(string title) {
        if(Shown<ListView>(Resource.Id.folder_children) is not {} list) return null;
        int line=InlineTreeTests.Line(list,title); if(line<0) return null;
        list.SetSelection(line); return Row(title);
    }

    /// <summary>The way to Android's own picker, which stands below all folders.</summary>
    private static View SystemRow() { var list=Find<ListView>(Resource.Id.folder_children); list.SetSelection(list.Count-1); return Find<View>(Resource.Id.folder_system); }

    private static async Task<SystemPickerStandIn> OpenSystemPicker(Instrumentation runner) {
        using var redirect=new SystemPickerStandIn.Redirect();
        runner.AddMonitor(redirect);
        try {
            return await UiWait.Opened<SystemPickerStandIn>(runner,()=>Check.Require(
                SystemRow().PerformClick(),nameof(Intent.ActionOpenDocumentTree)));
        } finally { runner.RemoveMonitor(redirect); }
    }

    private static void ReturnFolder(Instrumentation runner,SystemPickerStandIn picker,string path) {
        var uri=global::Android.Provider.DocumentsContract.BuildTreeDocumentUri(FolderAccess.TreeAuthority,FolderAccess.PrimaryVolume+path);
        using var data=new Intent();data.SetData(uri);
        runner.RunOnMainSync(()=>{ picker.SetResult(Result.Ok,data);picker.Finish(); });
    }
}
