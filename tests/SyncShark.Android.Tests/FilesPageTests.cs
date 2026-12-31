using Android.App;
using Android.Database;
using Android.Views;
using Android.Views.InputMethods;
using Android.Views.Inspectors;
using Android.Widget;
using Google.Android.Material.AppBar;
using System.Text.Json;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Target = SyncShark.Android.Screens.FilesRows.Target;

namespace SyncShark.Android.Tests;

/// <summary>The Files page over a stand-in for the host: places, rows, order, texts, Back and the work of one read.</summary>
internal static class FilesPageTests
{
    private const string Home = "account-one", Label = "First account";
    private static readonly AccountInfo[] Accounts =
        [new(Home,Label,UsedBytes:0,TotalBytes:2000),new("account-two","Second account",TotalBytes:3000),new("account-three","Third account")];

    internal static async Task Run(ConvergenceTests runner)
    {
        using var intent=new Intent(runner.TargetContext!,typeof(Main)).AddFlags(ActivityFlags.NewTask)!; Main main=null!;
        // Checked here, because a case that turns the phone does not end through Screen.Case.
        async Task Turn(Func<Instrumentation,Main,Task<Main>> turned)
        {
            main=await turned(runner,main);
            runner.RunOnMainSync(()=>{ try { Screen.Expected(); } finally { Screen.Asked.Clear(); } });
        }
        // The next case starts on the Main that lives, with nothing in front of its Files page. A failed case can have left the status stopped, or a new Main that nobody has yet.
        async Task Clean()
        {
            runner.RunOnMainSync(()=>{ Runtime.SyncService.Status.Refresh(); Screen.Asked.Clear(); main=Main.Shown ?? main; });
            if(main==null) return;
            await ScreensTests.CloseLeft(runner,main);
            main=await ShellNavigationTests.LivingMain(runner,main,current=>current.HasWindowFocus && current.Snapshot.Items!=null,"the living Main with its status after a failed case");
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_files); UiWait.Rest(runner);
        }
        static string Name(string check)=>nameof(FilesPageTests)+" "+check;
        try {
            await runner.Run("Main for the Files page",()=>{ main=UiWait.Start<Main>(runner,intent); return Task.CompletedTask; },Clean,[
                (Name(nameof(Shell)),()=>Shell(runner,main)),
                (Name(nameof(Reopened)),async()=>{ var original=main; main=await UiWait.Opened<Main>(runner,original.Recreate); await Reopened(runner,main); }),
                (Name(nameof(FilesActionsTests.Turned)),async()=>{
                    await UiWait.Rendered(runner,main,()=>main.Snapshot.Items!=null,"the first status before the phone is turned"); // As in the cases themselves.
                    await Turn(FilesActionsTests.Turned);
                }),
                (Name(nameof(FilesActionsTests.TurnedWhilePicking)),()=>Turn(FilesActionsTests.TurnedWhilePicking)),
                ..new Func<Screen,Task>[]{AllAccounts,LatePairs,Nameless,LateAccounts,Pages,Order,OrderWhileReading,Search,Partial,Refused,NewFolder,Disconnected,Follows,Late,Links,Browser,Restored,Places,Pictures,Layout,PathBar,Sizes,Route}.Concat(FilesActionsTests.Cases).Concat(FilePreviewTests.Cases).Concat(FilesThumbnailsTests.Cases)
                    .Select<Func<Screen,Task>,(string,Func<Task>)>(check=>(Name(check.Method.Name),()=>new Screen(runner,main).Case(check)))]);
        } finally { runner.RunOnMainSync(()=>{ Runtime.SyncService.Status.Refresh(); Screen.Asked.Clear(); main?.Finish(); }); } // A visit that failed can have left the status stopped.
    }

    /// <summary>Answers the page's requests and records them; frames arrive on a worker thread, as they do from the host.</summary>
    internal sealed class Screen
    {
        internal readonly Main Main;
        internal readonly List<object> Sent=[];
        /// <summary>Each request of the case at hand with its method and whether it can be cancelled, also those of a page that a turned phone made.</summary>
        internal static readonly List<(string Method,object Input,bool Cancels)> Asked=[];
        /// <summary>The token of the last request.</summary>
        internal CancellationToken Token;
        internal readonly Instrumentation Runner;
        internal Func<object,Func<FolderChild[],Task>,Task<ApiResult>> Answer;
        /// <summary>Answers an action or a lookup; its outcomes arrive on a worker thread too.</summary>
        internal Func<object,Func<ItemOutcome,Task>,CancellationToken,Task<ApiResult>> Act=(_,_,_)=>throw new InvalidOperationException("Unexpected action");
        /// <summary>Answers a request for pictures or a preview; its frames arrive on a worker thread too.</summary>
        internal Func<object,Func<object,Task>,Task<ApiResult>>? Frames;
        internal FilesPage Page;
        /// <summary>Lets go of whatever the case still holds.</summary>
        internal Action Closing=()=>{};
        internal Screen(Instrumentation runner,Main main)
        {
            Runner=runner; Main=main; Answer=(input,_)=>Task.FromResult(Reply(input));
            Page=new(main,null,Request);
            // The accounts of saved pairs are rows too: a case has no pairs until it asks for the status again.
            Unpair();
        }
        /// <summary>Takes the saved pairs out of the app's screen until the status is asked for again.</summary>
        internal void Unpair() => Do(()=>{ Runtime.SyncService.Status.Stop(); ShellNavigationTests.Take(Main); });
        internal static ApiResult Reply(object? input) => new(ApiResult.Ok,input is AccountList ? Accounts : new FolderCursor(null));
        internal static ApiResult Failure(string status) => new(status,Refusal:TextKey.RequestFailed);
        internal static string Reason => ScreenHost.DisplayRefusal(Failure(ApiResult.Failed))!;
        internal Task<ApiResult> Request(string method,object input,CancellationToken token,Func<JsonElement,Task>? page)
        {
            Asked.Add((method,input,token.CanBeCanceled)); Sent.Add(input); Token=token;
            if(input is IFileSelection or ItemStat) return Act(input,outcome=>Task.Run(()=>page!(JsonSerializer.SerializeToElement(outcome,JsonSerializerOptions.Web))),token);
            if(input is ItemThumbnails or ItemPreview && Frames is {} frames) return frames(input,frame=>Task.Run(()=>page!(JsonSerializer.SerializeToElement(frame,JsonSerializerOptions.Web))));
            return Answer(input,rows=>Task.Run(()=>page!(JsonSerializer.SerializeToElement(rows,JsonSerializerOptions.Web))));
        }
        /// <summary>Checks the requests at the end of a case: a check that fails while the page asks, on the main thread, would end the process.</summary>
        internal static void Expected()
        {
            foreach(var (method,input,cancels) in Asked) Check.Require(method==ScreenHost.Method(input.GetType().Name) && cancels,"Unexpected request "+method);
        }
        internal void Do(Action work) => Runner.RunOnMainSync(work);
        /// <summary>Runs a case and ends it; a failure of the case, one of Back and one of its end are all named.</summary>
        internal async Task Case(Func<Screen,Task> check)
        {
            var failures=new List<Exception>();
            try { await check(this); }
            catch(Exception e) {
                failures.Add(e);
                try { if(!Main.HasWindowFocus) Runner.SendKeyDownUpSync(Keycode.Back); } catch(Exception back) { failures.Add(back); } // Android refuses the key while another app is in front.
            }
            try { Close(); } catch(Exception e) { failures.Add(e); }
            if(failures.Count!=0) throw new AggregateException(failures);
        }
        private void Close()
        {
            Do(Page.Stop); Closing(); // In this order: a cancelled answer to a page that still lives would end the process.
            Do(()=>{ try { Expected(); } finally { Asked.Clear(); FilesJobs.All.Clear(); FilesJobs.Waiting=null; Main.StartPage(nameof(Close)); Runtime.SyncService.Status.Refresh(); } });
        }
        internal Task Until(Func<bool> ready,string step) => UiWait.Rendered(Runner,Main,ready,step);
        internal T Find<T>(int id) where T:View => Main.Page.FindViewById<T>(id)!;
        internal ListView List => Find<ListView>(Resource.Id.files_list);
        internal AppBarLayout Head => Find<AppBarLayout>(Resource.Id.files_head);
        internal FilesRows Table => (FilesRows)((HeaderViewListAdapter)List.Adapter!).WrappedAdapter!;
        internal string Banner => Main.FindViewById<TextView>(Resource.Id.screen_message) is { Visibility:ViewStates.Visible } strip ? strip.Text! : "";
        internal static T Sheet<T>(int id) where T:View => WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById<T>(id)).LastOrDefault(v=>v?.IsShown==true)!;
        internal Target Row(string name) => Enumerable.Range(0,Table.Count).Select(i=>Table[i]).First(r=>r.Item.Name==name);
        internal string Names => string.Join("|",Enumerable.Range(0,Table.Count).Select(i=>Table[i].Item.Name));
        /// <summary>The rows without those of accounts that are not connected.</summary>
        internal int Connected => Enumerable.Range(0,Table.Count).Count(i=>Table[i].Item.Deleted!=true);
        internal string Line => Find<TextView>(Resource.Id.folder_message).Text!;
        internal string Action => Find<Button>(Resource.Id.files_action) is { Visibility:ViewStates.Visible } button ? button.Text! : "";
        internal string Crumbs => string.Join("|",Parts.Select(Said));
        /// <summary>The parts of the path without the arrows between them.</summary>
        internal Button[] Parts => [..UiWait.Tree(Path).OfType<Button>()];
        internal static string? Said(Button part) => part.Text is {Length:>0} text ? text : part.ContentDescription;
        internal LinearLayout Path => Find<LinearLayout>(Resource.Id.folder_crumbs);
        internal bool Reading => Find<View>(Resource.Id.folder_progress).Visibility==ViewStates.Visible;
        internal Task Shows(string names,string line) => Until(()=>!Reading && Names==names && Line==line && !List.IsLayoutRequested && (Table.Count==0 || List.ChildCount!=0),names+" / "+line);
        internal string Results => Find<TextView>(Resource.Id.files_results) is { Visibility:ViewStates.Visible } text ? text.Text! : "";
        internal static bool Visible(View view) { using var seen=new global::Android.Graphics.Rect(); return view.Height>0 && view.GetGlobalVisibleRect(seen) && seen.Height()==view.Height; }
        internal void Tap(string name) => Do(()=>{
            int at=Enumerable.Range(0,Table.Count).First(i=>Table[i].Item.Name==name);
            var row=((ViewGroup)List.GetChildAt(at-List.FirstVisiblePosition)!).GetChildAt(0)!;
            Check.Require(row.PerformClick(),name);
        });
        internal void Press(int id) => Do(()=>Check.Require(Find<View>(id).PerformClick(),nameof(Press)));
        /// <summary>One finger on this view, at these parts of its visible height.</summary>
        internal void Drag(View over,params float[] parts) => Do(()=>{
            using var seen=new global::Android.Graphics.Rect(); over.GetGlobalVisibleRect(seen); var down=global::Android.OS.SystemClock.UptimeMillis();
            for(int i=0;i<=parts.Length;i++) {
                var action=i==0 ? MotionEventActions.Down : i==parts.Length ? MotionEventActions.Up : MotionEventActions.Move;
                using var motion=MotionEvent.Obtain(down,global::Android.OS.SystemClock.UptimeMillis(),action,seen.CenterX(),seen.Top+seen.Height()*parts[Math.Min(i,parts.Length-1)],0)!;
                over.RootView!.DispatchTouchEvent(motion);
            }
        });
        internal void Back(bool stays) => Do(()=>Check.Require(Page.Back()==stays,nameof(Back)));
        internal async Task Open(string? account=null)
        {
            Do(Page.Open);
            await Until(()=>!Reading && Table.Count!=0 && List.ChildCount!=0,nameof(Open));
            if(account!=null) Tap(account);
        }
        /// <summary>Types a search and presses the keyboard's search key.</summary>
        internal void Submit(string text) => Do(()=>{ var box=Find<EditText>(Resource.Id.folder_query); box.Text=text; box.OnEditorAction(ImeAction.Search); });
        /// <summary>Picks from the menu beside the order, and then from the list that the entry opens.</summary>
        internal Task Choose(params ClientKey[] path) => Choose([..path.Select(key=>ClientText.Get(key))]);
        internal async Task Choose(string[] path)
        {
            Press(Resource.Id.files_menu);
            foreach(var label in path) {
                ListView menu=null!; int at=-1;
                await Until(()=>{
                    foreach(var shown in WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().Where(v=>v.IsShown && v!=List)) {
                        at=Enumerable.Range(0,shown.Count).FirstOrDefault(i=>shown.GetItemAtPosition(i)?.ToString()==label,-1);
                        if(at>=0 && shown.GetChildAt(at-shown.FirstVisiblePosition)!=null) { menu=shown; return true; }
                    }
                    return false;
                },"menu with "+label);
                Do(()=>Check.Require(menu.PerformItemClick(menu.GetChildAt(at-menu.FirstVisiblePosition),at,menu.GetItemIdAtPosition(at)),label));
            }
            await Until(()=>Main.HasWindowFocus || WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById(Resource.Id.sheet_actions)?.IsShown==true),"menu closed");
        }
    }

    /// <summary>The presses in the app's log since this call, each with its outcome, its word and its detail.</summary>
    internal static Func<string[]> Presses()=>UpdateCheckTests.Results(SyncShark.Cli.Shared.LogFiles.Navigate,action:true);
    internal static string Press(string word,string detail="",string outcome=LogLine.Requested)=>outcome+"|"+word+"|"+detail;

    /// <summary>What the menu beside the order offers now; it is closed again.</summary>
    internal static async Task<string[]> Offered(Screen s)
    {
        s.Press(Resource.Id.files_menu); string[] entries=[];
        await s.Until(()=>{
            entries=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().Where(v=>v.IsShown && v!=s.List)
                .Select(v=>Enumerable.Range(0,v.Count).Select(i=>v.GetItemAtPosition(i)?.ToString() ?? "").ToArray()).FirstOrDefault(all=>all.Contains(ClientText.Get(ClientKey.Refresh))) ?? [];
            return entries.Length!=0;
        },"menu of the page");
        s.Runner.SendKeyDownUpSync(Keycode.Back); await s.Until(()=>s.Main.HasWindowFocus,"menu closed"); return entries;
    }

    /// <summary>Five buttons; a hidden Files page reads nothing; the page survives a new activity and Back leaves it.</summary>
    private static async Task Shell(Instrumentation runner,Main main)
    {
        runner.RunOnMainSync(()=>{
            var menu=main.Navigation.Menu;
            Check.Require(Enumerable.Range(0,menu.Size()).Select(i=>menu.GetItem(i)!.ItemId).SequenceEqual(
                [Resource.Id.tab_home,Resource.Id.tab_pairs,Resource.Id.tab_files,Resource.Id.tab_activity,Resource.Id.tab_settings]) &&
                menu.FindItem(Resource.Id.tab_files)!.TitleFormatted!.ToString()==ClientText.Get(ClientKey.FilesTab),"Wrong buttons");
            Check.Require(main.FindViewById(Resource.Id.files_list)==null,"Files was built before it was opened");
            main.Navigation.SelectedItemId=Resource.Id.tab_files;
            Check.Require(!main.FindViewById(Resource.Id.add_pair_fab)!.IsShown,"Files offers to add a pair");
        });
        await UiWait.Rendered(runner,main,()=>AtAccounts(main),"Files opens with all accounts");
    }
    private static bool AtAccounts(Main main) => main.Navigation.SelectedItemId==Resource.Id.tab_files && main.Title==ClientText.Get(ClientKey.FilesTab) &&
            main.Page?.FindViewById<LinearLayout>(Resource.Id.folder_crumbs)?.GetChildAt(0) is Button all && all.Text==ClientText.Get(ClientKey.AllAccounts) &&
            main.Page.FindViewById(Resource.Id.folder_progress)!.Visibility==ViewStates.Gone;
    private static async Task Reopened(Instrumentation runner,Main main)
    {
        await UiWait.Rendered(runner,main,()=>AtAccounts(main),"Files after a new activity");
        runner.RunOnMainSync(()=>{
            Check.Require(main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.LogoDescription==PairStateMapper.StateText(main.Snapshot.State),"The fin does not show the sync state");
            main.LeaveTask(); Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_home,"Back stayed on Files");
            main.Navigation.SelectedItemId=Resource.Id.tab_files;
        });
    }

    private static async Task AllAccounts(Screen s)
    {
        AccountInfo[] listed=[];
        s.Answer=(input,_)=>Task.FromResult(input is AccountList ? new ApiResult(ApiResult.Ok,listed) : Screen.Reply(input));
        s.Do(s.Page.Open);
        await s.Shows("",s.Main.GetString(Resource.String.no_accounts)!);
        s.Do(()=>Check.Require(s.Action==ClientText.Get(ClientKey.FilesConnect),"No way to connect an account"));
        foreach(var count in new[]{1,3}) {
            listed=Accounts[..count]; s.Do(s.Page.Open);
            await s.Shows(string.Join("|",listed.Select(a=>a.DisplayName)),"");
        }
        string[] space=[ClientText.Format(ClientKey.FilesSpaceFormat,ClientText.FormatSize(0),ClientText.FormatSize(2000)),
            ClientText.Format(ClientKey.FilesSpaceFormat,ClientText.Get(ClientKey.Unavailable),ClientText.FormatSize(3000)),ClientText.Get(ClientKey.Unavailable)];
        for(int i=0;i<space.Length;i++) {
            s.Do(()=>s.List.SetSelection(i));
            await s.Until(()=>!s.List.IsLayoutRequested && s.List.GetChildAt(i-s.List.FirstVisiblePosition)?.FindViewById<TextView>(Resource.Id.row_detail)?.Text==space[i],"space "+space[i]);
        }
        s.Do(()=>Check.Require(s.Action=="" && s.Crumbs==ClientText.Get(ClientKey.AllAccounts) &&
            !s.Find<View>(Resource.Id.folder_new).IsShown && !s.Find<View>(Resource.Id.folder_search).IsShown,"Wrong account list"));
        listed=Accounts[..1]; s.Do(s.Page.Open); await s.Shows(Label,"");
        s.Tap(Label); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty));
        s.Do(()=>Check.Require(s.Crumbs==ClientText.Get(ClientKey.AllAccounts)+"|"+Label && s.Find<View>(Resource.Id.folder_new).Enabled,"Wrong path at the top folder"));
        s.Back(true); await s.Shows(Label,""); s.Back(false);
        // An unread list is a failure with its reason, never "no accounts"; the rows of the last visit stay.
        s.Answer=(_,_)=>Task.FromResult(Screen.Failure(ApiResult.Failed)); s.Do(s.Page.Open);
        await s.Shows(Label,Screen.Reason); s.Do(()=>Check.Require(s.Action==ClientText.Get(ClientKey.Retry),"No Retry for the accounts"));
        // One read for each visit.
        s.Do(()=>{ s.Sent.Clear(); s.Page.Stop(); s.Page.Resume(); s.Page.Resume(); }); await s.Until(()=>!s.Reading,nameof(FilesPage.Resume));
        Check.Require(s.Sent.Count==1,"A visit read the accounts more than once");
    }

    /// <summary>The saved pairs become known after the accounts were read. Notices pairs that do not reach the page, an account that only they name and that stays away or that a lost status takes away, an offer to connect that stands above it, a second read for it, a list that loses its place or is drawn again for the same pairs, an open account that they change, and a failed read whose reason and Retry they take away.</summary>
    private static Task LatePairs(Screen s)=>FilesActionsTests.Hosted(s,async()=>{
        static PairInfo Of(string account)=>new(new("pair-"+account,"Pair","/local","/Pair","fixture",account,new([],[]),null,null),false,null,null,null);
        void Known(params PairInfo[]? pairs) => s.Do(()=>ShellNavigationTests.Serve(s.Main,pairs));
        AccountInfo[] listed=[]; var gone=ClientText.Get(ClientKey.Unavailable);
        s.Answer=(input,_)=>Task.FromResult(input is AccountList ? new ApiResult(ApiResult.Ok,listed) : Screen.Reply(input));
        Known(null); s.Do(s.Page.Open); await s.Shows("",s.Main.GetString(Resource.String.no_accounts)!);
        s.Do(()=>Check.Require(s.Action==ClientText.Get(ClientKey.FilesConnect),"No way to connect while no account is known"));
        Known(Of("gone")); await s.Shows(gone,""); Known(null);
        s.Do(()=>Check.Require(s.Names==gone && s.Action=="" && s.Sent is [AccountList],"A lost status took the account of a pair away, Connect still stands above it, or the accounts were read again: "+s.Names+" / "+s.Sent.Count));
        // More accounts than any screen shows, all named to come after the one that the pairs add.
        listed=[..Enumerable.Range(0,100).Select(i=>new AccountInfo("late-"+i.ToString("D2"),gone+" "+i.ToString("D2")))]; string all=string.Join("|",listed.Select(a=>a.DisplayName));
        Known(); s.Do(s.Page.Open); await s.Shows(all,""); int top=0; s.Do(()=>s.List.SetSelectionFromTop(50,-5));
        await s.Until(()=>s.List.FirstVisiblePosition==50 && !s.List.IsLayoutRequested,"the list further down"); s.Do(()=>top=s.List.GetChildAt(0)!.Top); s.Sent.Clear();
        Known(Of("gone")); await s.Shows(gone+"|"+all,"");
        s.Do(()=>Check.Require(s.List.FirstVisiblePosition==51 && s.List.GetChildAt(0)!.Top==top,"The first visible account moved: "+s.List.FirstVisiblePosition+" at "+s.List.GetChildAt(0)!.Top+", not "+top));
        using(var draws=new Draws(s.Table)) {
            s.Do(()=>s.Table.RegisterDataSetObserver(draws));
            try { Known(Of("gone")); Check.Require(draws.Count==0,"The same accounts were drawn again"); } finally { s.Do(()=>s.Table.UnregisterDataSetObserver(draws)); }
        }
        // After a failed read nobody knows which accounts are connected: its rows, its reason and Retry stay.
        listed=Accounts[..1]; Known(Of("gone")); s.Do(s.Page.Open); await s.Shows(Label+"|"+gone,"");
        var answer=s.Answer; s.Answer=(_,_)=>Task.FromResult(Screen.Failure(ApiResult.Failed)); s.Do(s.Page.Open); await s.Shows(Label+"|"+gone,Screen.Reason); s.Sent.Clear();
        Known(Of("gone"),Of("gone too")); s.Do(()=>Check.Require(s.Names==Label+"|"+gone && s.Line==Screen.Reason && s.Action==ClientText.Get(ClientKey.Retry) && s.Sent.Count==0,"The pairs changed the list of a failed read: "+s.Names+" / "+s.Line));
        s.Answer=answer; s.Press(Resource.Id.files_action); await s.Shows(Label+"|"+gone+"|"+gone,"");
        s.Tap(Label); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty)); s.Sent.Clear();
        Known(Of("gone")); s.Do(()=>Check.Require(s.Names=="" && s.Line==ClientText.Get(ClientKey.FilesEmpty) && s.Crumbs==ClientText.Get(ClientKey.AllAccounts)+"|"+Label && s.Sent.Count==0,"The pairs changed the open account"));
    });

    /// <summary>Accounts without a readable name are told apart by their ID. Notices two rows with one text, and a place or a way forward that no longer says which account it is.</summary>
    private static async Task Nameless(Screen s)
    {
        AccountInfo[] listed=[new("anonymous-one",null),new("anonymous-two","someone@example.com")]; s.Answer=(input,_)=>Task.FromResult(input is AccountList ? new ApiResult(ApiResult.Ok,listed) : Screen.Reply(input));
        string one=listed[0].Id,two=listed[1].Id;
        await s.Open(); await s.Shows(one+"|"+two,""); s.Tap(two); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty));
        s.Do(()=>Check.Require(s.Crumbs.EndsWith("|"+two),"The path does not say which account it is in: "+s.Crumbs)); s.Back(true); await s.Shows(one+"|"+two,"");
        Check.Require((await Offered(s)).Contains(ClientText.Format(ClientKey.FilesForwardTo,two)),"The way forward does not say to which account");
    }

    /// <summary>An account list that is still open when the user enters an account never reaches the account's page.</summary>
    private static async Task LateAccounts(Screen s)
    {
        var all=string.Join("|",Accounts.Select(a=>a.DisplayName));
        foreach(var late in new[]{Screen.Reply(new AccountList()),Screen.Failure(ApiResult.Failed)}) {
            s.Answer=(input,_)=>Task.FromResult(Screen.Reply(input)); s.Do(s.Page.Open); await s.Shows(all,"");
            var list=new TaskCompletionSource<ApiResult>(); s.Closing=()=>list.TrySetCanceled(); CancellationToken open=default;
            s.Answer=async(input,page)=>{ if(input is AccountList) return await list.Task; await page([new("own",true)]); return Screen.Reply(input); };
            await s.Choose(ClientKey.Refresh); s.Do(()=>open=s.Token); s.Tap(Label); await s.Shows("own","");
            s.Do(()=>{ Check.Require(open.IsCancellationRequested,"The account list was still being read"); list.SetResult(late); }); UiWait.Rest(s.Runner);
            s.Do(()=>Check.Require(s.Names=="own" && s.Line=="" && s.Action=="" && !s.Reading && s.Crumbs==ClientText.Get(ClientKey.AllAccounts)+"|"+Label,"A late account list changed the account's page"));
            s.Do(()=>{ s.Answer=(input,_)=>Task.FromResult(Screen.Reply(input)); s.Page.Back(); }); await s.Shows(all,"");
        }
    }

    private static async Task Pages(Screen s)
    {
        await s.Open();
        var second=new TaskCompletionSource(); var end=new TaskCompletionSource(); s.Closing=()=>{ second.TrySetResult(); end.TrySetResult(); };
        s.Answer=async(input,page)=>{
            await page([new("b.txt",false,1),new("Zoo",true)]); await second.Task;
            await page([new("B.TXT",false,9),new("a.txt",false,2),new("Ape",true)]); await end.Task; return Screen.Reply(input);
        };
        s.Tap(Label);
        await s.Until(()=>s.Names=="Zoo|b.txt" && s.Line==ClientText.Format(ClientKey.FilesSoFar,2),"first page at once");
        s.Do(()=>Check.Require(s.Reading && !s.Find<View>(Resource.Id.folder_new).Enabled,"The first page looks like the whole folder"));
        second.SetResult();
        await s.Until(()=>s.Line==ClientText.Format(ClientKey.FilesSoFar,4),"count of the second page");
        s.Do(()=>{ Check.Require(s.Names=="Zoo|b.txt","A later page was drawn before the end"); end.SetResult(); });
        await s.Shows("Ape|Zoo|a.txt|b.txt","");
        s.Do(()=>Check.Require(s.Row("b.txt").Item.Size==1 && s.Find<View>(Resource.Id.folder_new).Enabled,"The repeated item replaced the first one"));
        // An empty answer clears the rows that the refresh left in place.
        s.Answer=(input,_)=>Task.FromResult(Screen.Reply(input)); await s.Choose(ClientKey.Refresh);
        await s.Shows("",ClientText.Get(ClientKey.FilesEmpty));
    }

    /// <summary>The order of the rows, which Clear takes back. The funnel is one sign, and another order only adds its dot; would notice a second shape for it.</summary>
    private static async Task Order(Screen s)
    {
        bool Funnel(bool dot) { using var sign=ActivityIcon.Sign(s.Main,GlyphPaths.Filter,chosen:dot); return s.Find<ImageButton>(Resource.Id.files_menu).Drawable is global::Android.Graphics.Drawables.BitmapDrawable { Bitmap:{} shown } && shown.SameAs(sign.Bitmap); }
        s.Answer=async(input,page)=>{
            if(input is FolderChildren) await page([new("Large",false,12,300),new("Folder",true),new("Unknown",false),new("small",false,1),new("Beta",true),new("Later",false,1,400)]);
            return Screen.Reply(input);
        };
        await s.Open(Label);
        await s.Shows("Beta|Folder|Large|Later|small|Unknown",""); s.Do(()=>Check.Require(Funnel(false),"The funnel has a dot or another shape before a choice"));
        foreach(var (key,descending,names) in new[]{
            (ClientKey.FilesSize,false,"Beta|Folder|Later|small|Large|Unknown"),(ClientKey.FilesSize,true,"Folder|Beta|Large|small|Later|Unknown"),
            (ClientKey.FilesModified,true,"Folder|Beta|Later|Large|Unknown|small"),(ClientKey.Name,true,"Folder|Beta|Unknown|small|Later|Large")}) {
            await s.Choose(ClientKey.FilesSortBy,key); await s.Choose(ClientKey.FilesDirection,descending ? ClientKey.FilesDescending : ClientKey.FilesAscending);
            s.Do(()=>Check.Require(s.Names==names && s.Find<TextView>(Resource.Id.files_order).Text==ClientText.Format(descending ? ClientKey.FilesSortDown : ClientKey.FilesSortUp,ClientText.Get(key)),"Wrong order: "+s.Names)); s.Do(()=>Check.Require(Funnel(true),"The funnel of another order is not the same sign with a dot"));
        }
        int reads=s.Sent.Count; await s.Choose(ClientKey.Clear);
        s.Do(()=>Check.Require(s.Names=="Beta|Folder|Large|Later|small|Unknown" && s.Sent.Count==reads && Funnel(false),"Clear did not restore the order or the funnel, or read again"));
        // Equal names go by account, then by path, and the direction turns them too.
        List<Target> same=[new(new("n",false),"b","b/n"),new(new("n",false),"a","a/n"),new(new("n",true),"","",Accounts[1]),new(new("n",true),"","",Accounts[0])];
        FilesPage.Sort(same,ClientKey.Name,false,StringComparer.CurrentCultureIgnoreCase);
        Check.Require(same.Select(r=>r.Account?.Id ?? r.Path).SequenceEqual([Home,Accounts[1].Id,"a/n","b/n"]),"Equal names have no fixed order");
    }

    /// <summary>Only what is on screen is sorted anew; pages that wait for the end of the read stay unseen, and a cancelled read leaves them out.</summary>
    private static async Task OrderWhileReading(Screen s)
    {
        await s.Open(); var end=new TaskCompletionSource(); s.Closing=()=>end.TrySetResult();
        s.Answer=async(input,page)=>{ await page([new("a",false,1),new("b",false,2)]); await page([new("c",false,3)]); await end.Task; return Screen.Reply(input); };
        s.Tap(Label); await s.Until(()=>s.Line==ClientText.Format(ClientKey.FilesSoFar,3),"second page counted");
        await s.Choose(ClientKey.FilesDirection,ClientKey.FilesDescending);
        s.Do(()=>Check.Require(s.Names=="b|a","A new order showed rows of an unfinished read"));
        using var draws=new Draws(s.Table); s.Do(()=>{ s.Table.RegisterDataSetObserver(draws); s.Page.Stop(); });
        // The next visit starts with the same rows, and a page that only repeats them is not drawn again at the end.
        var first=new TaskCompletionSource(); s.Closing=()=>{ end.TrySetResult(); first.TrySetResult(); };
        s.Answer=async(input,page)=>{ await first.Task; await page([new("a",false,1),new("b",false,2)]); await page([new("B",false,9)]); return Screen.Reply(input); };
        try {
            s.Do(()=>{ s.Page.Open(); Check.Require(s.Names=="b|a" && draws.Count==0,"Coming back drew the list again"); }); first.SetResult();
            await s.Shows("b|a",""); Check.Require(draws.Count==1,"Repeated rows were drawn "+draws.Count+" times");
        } finally { s.Do(()=>s.Table.UnregisterDataSetObserver(draws)); }
    }

    private static async Task Search(Screen s)
    {
        const string text="a";
        s.Answer=async(input,page)=>{
            if(input is ItemSearch) await page([new("a.txt",false,1,Folder:"In/Y"),new("a.txt",false,2,Folder:"In/X")]);
            else if(input is FolderChildren list) await page(list.Path=="" ? [new("In",true)] : [new("own.txt",false,3)]);
            return Screen.Reply(input);
        };
        await s.Open(Label); await s.Shows("In",""); s.Tap("In"); await s.Shows("own.txt","");
        // Typing reads nothing, the search key reads once, and the same term again reads nothing.
        int reads=s.Sent.Count; s.Press(Resource.Id.folder_search);
        s.Do(()=>{ var box=s.Find<EditText>(Resource.Id.folder_query); box.Text="b"; box.Text="ba"; box.Text=""; Check.Require(s.Sent.Count==reads,"Typing started a search"); });
        s.Submit(" "+text+" "); await s.Shows("a.txt|a.txt","");
        s.Submit(text); s.Do(()=>{ s.Find<EditText>(Resource.Id.folder_query).Text="other"; Check.Require(s.Sent.Count==reads+1,"One search was sent more than once"); });
        s.Do(()=>Check.Require(s.Results==ClientText.Format(ClientKey.FilesResults,text) && s.Find<View>(Resource.Id.files_results).Bottom<=((View)s.Path.Parent!.Parent!).Top,"The page does not say which search it shows"));
        await s.Until(()=>s.List.ChildCount>=2 && UiWait.Tree(s.List).OfType<TextView>().Where(v=>v.Id==Resource.Id.row_pair && v.IsShown).Select(v=>v.Text).SequenceEqual(["/In/X","/In/Y"]),"places of the results");
        s.Do(()=>Check.Require(!s.Find<View>(Resource.Id.folder_new).Enabled,"New Folder is on in a search"));
        var opened=await Opened(s,()=>s.Table[1]);
        Check.Require(opened==DropboxFolderLink.File("In/Y","a.txt"),"A result opened another folder's file: "+opened);
        // Emptying the box ends the search; walking away drops a text that was never sent. Each reads once.
        s.Do(()=>s.Find<EditText>(Resource.Id.folder_query).Text=""); await s.Shows("own.txt","");
        // Clear also empties a text that was never sent, and reads nothing for it.
        s.Do(()=>{ Check.Require(s.Results=="","The page still names a search"); s.Find<EditText>(Resource.Id.folder_query).Text="draft"; }); await s.Choose(ClientKey.Clear);
        s.Do(()=>Check.Require(s.Find<EditText>(Resource.Id.folder_query).Text=="" && s.Sent.Count==reads+2,"Clear left the text, or read the folder"));
        s.Do(()=>{ s.Find<EditText>(Resource.Id.folder_query).Text="draft"; Check.Require(s.Parts[1].PerformClick(),"account in the path"); });
        await s.Shows("In",""); s.Do(()=>Check.Require(s.Sent.Count==reads+3 && s.Find<EditText>(Resource.Id.folder_query).Text=="","Leaving a search read more than once"));
        s.Tap("In"); await s.Shows("own.txt",""); s.Submit(text); await s.Shows("a.txt|a.txt","");
        // Back: out of the search, then through the places visited, the folder that was open before the path was used included, to all accounts, out of the page.
        s.Back(true); await s.Shows("own.txt",""); s.Back(true); await s.Shows("In",""); s.Back(true); await s.Shows("own.txt",""); s.Back(true); await s.Shows("In",""); s.Back(true); await s.Shows(string.Join("|",Accounts.Select(a=>a.DisplayName)),""); s.Back(false);
        s.Do(()=>Check.Require(s.Sent.OfType<ItemSearch>().All(search=>search is { Query:text,Path:"In",Account:Home }),"Search left the open folder"));
    }

    private static async Task Partial(Screen s)
    {
        await s.Open(); var status=ApiResult.Partial; bool sends=true;
        s.Answer=async(input,page)=>{ if(sends) await page([new("one",true)]); return status==ApiResult.Ok ? Screen.Reply(input) : Screen.Failure(status); };
        s.Tap(Label); await s.Shows("one",ClientText.Format(ClientKey.FilesPartial,Screen.Reason));
        s.Do(()=>Check.Require(s.Action==ClientText.Get(ClientKey.Retry) && !s.Find<View>(Resource.Id.folder_new).Enabled,"A partial folder looks complete"));
        int reads=s.Sent.Count; status=ApiResult.Ok; s.Press(Resource.Id.files_action); await s.Shows("one","");
        s.Do(()=>Check.Require(s.Sent.Count==reads+1 && s.Action=="","Retry did not read once"));
        // Without any row, a partial or failed read still never says "empty".
        sends=false; status=ApiResult.Partial; s.Tap("one"); await s.Shows("",ClientText.Format(ClientKey.FilesPartial,Screen.Reason));
        status=ApiResult.Failed; s.Press(Resource.Id.files_action); await s.Shows("",ClientText.Format(ClientKey.FilesFailure,Screen.Reason));
        status=ApiResult.Partial; s.Press(Resource.Id.folder_search); s.Submit("x");
        await s.Shows("",ClientText.Format(ClientKey.FilesPartialSearch,Screen.Reason));
        status=ApiResult.Ok; s.Press(Resource.Id.files_action); await s.Shows("",ClientText.Format(ClientKey.FilesNoResults,"x"));
    }

    private static async Task Refused(Screen s)
    {
        // The list of accounts: a read that fails says the general words, a failed reply the host's own sentence; the exact reason is in the log once.
        const string raw="raw host text"; await s.Open();
        foreach(var (fault,said) in new (Func<Task<ApiResult>>,string)[]{(()=>Task.FromException<ApiResult>(new IOException(raw)),global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)),(()=>Task.FromResult(new ApiResult(ApiResult.Failed,Reason:raw)),raw)}) {
            var listed=UpdateCheckTests.Results(nameof(AccountList)); s.Answer=(_,_)=>fault(); await s.Choose(ClientKey.Refresh);
            await s.Shows(string.Join("|",Accounts.Select(AccountName.Readable)),said);
            Check.Require(listed() is [var entry] && entry.Contains(raw,StringComparison.Ordinal),"The exact reason is not in the log once: "+string.Join(", ",listed()));
        }
        s.Answer=async(input,page)=>{ if(input is FolderChildren) await page([new("Inner",true),new("file",false)]); return Screen.Reply(input); };
        await s.Open(Label); await s.Shows("Inner|file","");
        var offline=ClientText.Format(ClientKey.FilesFailure,Screen.Reason);
        s.Answer=(_,_)=>Task.FromResult(Screen.Failure(ApiResult.Failed)); await s.Choose(ClientKey.Refresh);
        await s.Shows("Inner|file",offline);
        s.Tap("Inner"); await s.Shows("",offline);
        var reads=UpdateCheckTests.Results(nameof(FolderChildren)); s.Answer=(_,_)=>Task.FromException<ApiResult>(new IOException()); s.Press(Resource.Id.files_action);
        await s.Shows("",ClientText.Format(ClientKey.FilesFailure,global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)));
        Check.Require(reads().Length==1,"A failed read is not in the log");
        // A stopped service says so; Retry works once it runs again.
        var stopped=s.Main.GetString(Resource.String.host_unavailable)!;
        s.Answer=(_,_)=>throw new System.ComponentModel.WarningException(stopped); s.Press(Resource.Id.files_action);
        await s.Shows("",ClientText.Format(ClientKey.FilesFailure,stopped));
        s.Answer=(input,_)=>Task.FromResult(Screen.Reply(input)); s.Press(Resource.Id.files_action); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty));
    }

    /// <summary>The name sheet stays with its page while the app is away; its answer is never read as a success.</summary>
    private static async Task NewFolder(Screen s)
    {
        const string name="made"; Func<Task<ApiResult>> create=null!;
        s.Answer=async(input,page)=>{
            if(input is CreateFolder) return await create();
            if(input is FolderChildren { Path:"" }) await page([new("old",true)]);
            if(input is FolderChanges) await Task.Delay(Timeout.Infinite,s.Token); // Open until the page ends it.
            return input is FolderChildren ? new(ApiResult.Ok,new FolderCursor("listed")) : Screen.Reply(input);
        };
        int Feeds() => s.Sent.OfType<FolderChanges>().Count();
        await s.Open(Label); await s.Shows("old","");
        async Task Name() {
            s.Press(Resource.Id.folder_new); await s.Until(()=>Screen.Sheet<EditText>(Resource.Id.picker_child_name)!=null,"name sheet");
            s.Do(()=>Screen.Sheet<EditText>(Resource.Id.picker_child_name).Text=name);
        }
        void Create() => s.Do(()=>Check.Require(Screen.Sheet<Button>(global::Android.Resource.Id.Button1).PerformClick(),name));
        bool Named() => Screen.Sheet<EditText>(Resource.Id.picker_child_name)!=null;
        // Away and back before Create: the folder is made once and opened.
        create=()=>Task.FromResult(new ApiResult(ApiResult.Ok,"/"+name)); await Name(); s.Do(()=>{ s.Page.Stop(); s.Page.Resume(); });
        await s.Until(()=>!s.Reading,"back"); Create(); await s.Until(()=>!Named() && !s.Reading && s.Crumbs.EndsWith("|"+name),"inside the new folder");
        Check.Require(s.Sent.OfType<CreateFolder>().Count()==1,"The folder was not made once");
        s.Back(true); await s.Shows("old","");
        // The answer comes while the user is away: the page shows the right folder when it is back, and only then follows it. Notices a page out of view that reads, a request for changes that it leaves open, and a folder that is not followed after the return.
        foreach(var status in new[]{ApiResult.Conflict,ApiResult.Unknown,ApiResult.Ok}) {
            var answer=new TaskCompletionSource<ApiResult>(); s.Closing=()=>answer.TrySetCanceled(); create=()=>answer.Task;
            await Name(); Create(); int asked=0,sent=0; s.Do(()=>{ s.Page.Stop(); asked=Feeds(); sent=s.Sent.Count; }); s.Do(()=>answer.SetResult(new(status,status==ApiResult.Ok ? "/"+name : null)));
            await s.Until(()=>status==ApiResult.Conflict ? Screen.Sheet<Button>(global::Android.Resource.Id.Button1)?.Enabled==true : !Named() && !s.Reading,"answer "+status);
            s.Do(()=>Check.Require(s.Sent.Count==sent,"A page out of view asked for its folder or for changes after "+status)); s.Do(s.Page.Resume);
            if(status==ApiResult.Conflict) {
                await s.Until(()=>!s.Reading,"back with the conflict");
                s.Do(()=>{ Check.Require(UiWait.Tree(Screen.Sheet<EditText>(Resource.Id.picker_child_name).RootView!).OfType<TextView>().Any(v=>v.Text==s.Main.GetString(Resource.String.picker_conflict)),"The conflict was lost"); Screen.Sheet<Button>(global::Android.Resource.Id.Button2).PerformClick(); });
                await s.Until(()=>!Named(),"sheet closed");
            } else if(status==ApiResult.Unknown) await s.Until(()=>!s.Reading && s.Names=="old" && !s.Crumbs.EndsWith("|"+name),"the same folder, read again");
            else await s.Until(()=>!s.Reading && s.Crumbs.EndsWith("|"+name),"inside the new folder after the return");
            await s.Until(()=>Feeds()==asked+1,"request for changes after the return with "+status);
        }
    }

    private static async Task Disconnected(Screen s)
    {
        await s.Open(); s.Sent.Clear();
        s.Answer=(input,_)=>Task.FromResult(input is AccountList ? new ApiResult(ApiResult.Ok,Accounts[1..]) : new ApiResult(ApiResult.Absent));
        var logged=Presses(); s.Tap(Label); await s.Shows("Second account|Third account","");
        s.Do(()=>Check.Require(s.Sent.Select(i=>i.GetType()).SequenceEqual([typeof(FolderChildren),typeof(AccountList)]) && s.Crumbs==ClientText.Get(ClientKey.AllAccounts),"A lost account was read again"));
        Check.Require(logged().SequenceEqual([Press(nameof(ClientKey.Account))]),"The way out of a lost account is in the log as a press: "+string.Join(", ",logged()));
        s.Back(false); // Not into the lost account again, which would lead back here each time.
        // The menu was opened before the account went. Notices a way forward that is still taken from it.
        var end=new TaskCompletionSource<ApiResult>(); s.Closing=()=>end.TrySetCanceled(); bool held=false; var all=string.Join("|",Accounts.Select(a=>a.DisplayName)); var forward=ClientText.Format(ClientKey.FilesForwardTo,"A"); ListView menu=null!;
        s.Answer=async(input,page)=>{ if(input is FolderChildren && held) return await end.Task; if(input is FolderChildren { Path:"" }) await page([new("A",true)]); return Screen.Reply(input); };
        s.Tap("Second account"); await s.Shows("A",""); s.Tap("A"); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty)); s.Back(true); await s.Shows("A","");
        held=true; await s.Choose(ClientKey.Refresh); s.Press(Resource.Id.files_menu);
        await s.Until(()=>(menu=WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().LastOrDefault(v=>v.IsShown && v!=s.List && v.Count!=0 && v.GetItemAtPosition(0)?.ToString()==forward)!)?.GetChildAt(0)!=null,"menu with the way forward");
        s.Do(()=>end.SetResult(new(ApiResult.Absent))); await s.Shows(all,""); logged=Presses();
        s.Do(()=>Check.Require(menu.PerformItemClick(menu.GetChildAt(0),0,menu.GetItemIdAtPosition(0)),forward)); await s.Until(()=>s.Main.HasWindowFocus,"menu closed"); await s.Shows(all,"");
        Check.Require(logged().Length==0,"A way forward that is gone was taken: "+string.Join(", ",logged())); s.Back(false);
    }

    /// <summary>The folder on screen follows what changes in Dropbox until it is left. Notices a change that is not shown or reads the folder again, a tick that a change of its item takes away, a wrong message of an emptied or filled folder, a reset feed or a failed one that ends unseen, a failed one, as a reply or as an exception, that takes New Folder away, and a request that outlives the visit.</summary>
    private static async Task Follows(Screen s)
    {
        FolderChild a=new("a",false,1,Id:"id:a"),b=new("b",false,1,Id:"id:b"),c=new("c",false,1,Id:"id:c"); FolderChild[] listed=[a,b];
        var polls=new List<(FolderChanges Input,CancellationToken Token,Func<FolderChild[],Task> Page,TaskCompletionSource<ApiResult> End)>(); s.Closing=()=>{ foreach(var poll in polls) poll.End.TrySetCanceled(); };
        s.Answer=async(input,page)=>{
            if(input is FolderChanges from) { var end=new TaskCompletionSource<ApiResult>(); polls.Add((from,s.Token,page,end)); return await end.Task; }
            if(input is FolderChildren) { await page(listed); return new(ApiResult.Ok,new FolderCursor("listed")); }
            return Screen.Reply(input);
        };
        static FolderChild Gone(FolderChild item)=>new(item.Name,false,Deleted:true); int Lists()=>s.Sent.OfType<FolderChildren>().Count(); var empty=ClientText.Get(ClientKey.FilesEmpty);
        // Answers the open request, and waits for the page to show it and for the request after it.
        async Task Change(string names,string line,params FolderChild[] items)
        {
            var poll=polls[^1]; int count=polls.Count; if(items.Length!=0) await poll.Page(items); s.Do(()=>poll.End.SetResult(new(ApiResult.Ok,new FolderCursor("after "+count))));
            await s.Shows(names,line); await s.Until(()=>polls.Count==count+1,"the next request for changes"); Check.Require(polls[^1].Input==new FolderChanges(Home,"after "+count),"The feed does not go on where it was: "+polls[^1].Input);
        }
        await s.Open(Label); await s.Shows("a|b",""); await s.Until(()=>polls.Count==1,"request for changes"); Check.Require(polls[0].Input==new FolderChanges(Home,"listed"),"The feed does not start at the listing");
        s.Do(()=>Check.Require(((ViewGroup)s.List.GetChildAt(0)!).GetChildAt(0)!.PerformLongClick(),"tick a"));
        await Change("a|c","",Gone(b),a with { Size=2 },c); s.Do(()=>Check.Require(s.Row("a").Item.Size==2 && s.Main.Title==ClientText.Format(ClientKey.FilesSelected,1),"The changed item is the old one, or lost its tick"));
        await Change("a|c",""); await Change("",empty,Gone(a),Gone(c)); s.Do(()=>Check.Require(s.Main.Title==ClientText.Get(ClientKey.FilesTab),"An item that left is still ticked")); await Change("b","",b);
        Check.Require(Lists()==1,"A change read the folder again");
        listed=[c]; s.Do(()=>polls[^1].End.SetResult(new(ApiResult.Stale))); await s.Shows("c",""); await s.Until(()=>polls.Count==6,"request after the new listing"); Check.Require(Lists()==2 && polls[^1].Input==new FolderChanges(Home,"listed"),"A reset feed did not list the folder once");
        foreach(var (fail,said) in new (Action<TaskCompletionSource<ApiResult>>,string)[]{(end=>end.SetResult(Screen.Failure(ApiResult.Failed)),Screen.Reason),(end=>end.SetException(new IOException()),global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed))}) {
            int count=polls.Count; s.Do(()=>fail(polls[^1].End)); await s.Shows("c",ClientText.Format(ClientKey.FilesFailure,said));
            s.Do(()=>Check.Require(s.Action==ClientText.Get(ClientKey.Retry) && polls.Count==count && s.Find<View>(Resource.Id.folder_new).Enabled,"The ended feed has no Retry, went on by itself, or took New Folder away"));
            s.Press(Resource.Id.files_action); await s.Shows("c",""); await s.Until(()=>polls.Count==count+1,"request after Retry");
        }
        var last=polls[^1];
        s.Do(()=>{ s.Page.Stop(); Check.Require(last.Token.IsCancellationRequested,"The request outlived the visit"); last.End.SetResult(new(ApiResult.Ok,new FolderCursor("late"))); }); UiWait.Rest(s.Runner); Check.Require(polls.Count==8,"A page that is away went on asking");
    }

    private static async Task Late(Screen s)
    {
        var release=new TaskCompletionSource(); var refused=new TaskCompletionSource<bool>(); s.Closing=()=>release.TrySetResult();
        s.Answer=async(input,page)=>{
            if(input is not FolderChildren list) return Screen.Reply(input);
            if(list.Path=="A") {
                await release.Task;
                try { await page([new("late",true)]); refused.SetResult(false); } catch(OperationCanceledException) { refused.SetResult(true); throw; }
            } else await page(list.Path=="" ? [new("A",true),new("B",true)] : [new("own",true)]);
            return Screen.Reply(input);
        };
        await s.Open(Label); await s.Shows("A|B",""); s.Tap("A");
        await s.Until(()=>s.Reading && s.Table.Count==0 && s.Line==ClientText.Format(ClientKey.FilesReading,"A"),"an unread folder shows no old rows and says so");
        s.Back(true); await s.Shows("A|B",""); s.Tap("B"); await s.Shows("own","");
        release.SetResult();
        Check.Require(await StageLimit.Run("late page refused",token=>refused.Task.WaitAsync(token)),"A page of a cancelled read was taken");
        UiWait.Rest(s.Runner); s.Do(()=>Check.Require(s.Names=="own" && s.Line=="" && !s.Reading,"A late reply changed the open folder"));
        // A late end without any page is no "empty" for the folder that is open now, nor for a page out of view.
        foreach(var back in new[]{true,false}) {
            var end=new TaskCompletionSource<ApiResult>(); s.Closing=()=>end.TrySetCanceled(); var answer=s.Answer; Task<ApiResult> held=null!;
            s.Answer=(_,_)=>held=end.Task; await s.Choose(ClientKey.Refresh);
            s.Do(()=>{ s.Answer=answer; if(back) s.Page.Back(); else s.Page.Stop(); }); if(back) await s.Shows("A|B","");
            var line=""; s.Do(()=>line=s.Line);
            s.Do(()=>end.SetResult(new(ApiResult.Ok,new FolderCursor(null)))); await held; UiWait.Rest(s.Runner);
            s.Do(()=>Check.Require(s.Names=="A|B" && s.Line==line,"A late end changed the page"));
        }
    }

    private static async Task Links(Screen s)
    {
        const string folder="A #&",file="A #&.txt";
        s.Answer=async(input,page)=>{ if(input is FolderChildren list) await page(list.Path=="" ? [new(folder,true),new("top.txt",false)] : [new(file,false)]); return Screen.Reply(input); };
        await s.Open(Label); await s.Shows(folder+"|top.txt","");
        var opened=await Opened(s,()=>s.Row(folder)); Check.Require(opened=="https://www.dropbox.com/home/A%20%23%26",opened);
        s.Tap(folder); await s.Shows(file,"");
        opened=await Opened(s,()=>s.Row(file)); Check.Require(opened=="https://www.dropbox.com/home/A%20%23%26?preview=A%20%23%26.txt",opened);
    }

    /// <summary>A web page that opens and one that the phone refuses are both in the app's own log; the refusal is said in our own words.</summary>
    private static async Task Browser(Screen s)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren) await page([new("top.txt",false)]); return Screen.Reply(input); };
        await s.Open(Label); await s.Shows("top.txt",""); var results=UpdateCheckTests.Results("Open");
        Check.Require(await Opened(s,()=>s.Row("top.txt"))!="","The page did not open");
        Check.Require(await Opened(s,()=>s.Row("top.txt"),refuse:true)=="","A refused page opened");
        s.Do(()=>Check.Require(results() is [var opened,var refused] && opened.StartsWith(SyncShark.Cli.Shared.LogFiles.Requested+"|") && refused.StartsWith(ApiResult.Refused+"|") &&
            s.Banner==s.Main.GetString(Resource.String.request_not_completed),"The pages are not in the log, or the refusal is not said: "+string.Join(" / ",results())));
    }

    /// <summary>Opens a row's sheet by its dots, reads it, and catches the link instead of starting a browser; a refusing phone throws as Android does without a browser.</summary>
    private static async Task<string> Opened(Screen s,Func<Target> row,bool refuse=false)
    {
        var links=new LinkMonitor{ Refuse=refuse }; s.Runner.AddMonitor(links);
        try {
            s.Do(()=>{
                int at=Enumerable.Range(0,s.Table.Count).First(i=>s.Table[i]==row());
                Check.Require(s.List.GetChildAt(at-s.List.FirstVisiblePosition)!.FindViewById(Resource.Id.activity_menu)!.PerformClick(),nameof(Resource.Id.activity_menu));
            });
            await s.Until(()=>WindowInspector.GlobalWindowViews.Any(v=>v.FindViewById(Resource.Id.sheet_actions)?.IsShown==true),"sheet of one item");
            s.Do(()=>{
                var sheet=WindowInspector.GlobalWindowViews.Last(v=>v.FindViewById(Resource.Id.sheet_actions)?.IsShown==true);
                var body=UiWait.Tree(sheet.FindViewById(Resource.Id.sheet_body)!).OfType<TextView>().Select(v=>v.Text).ToArray();
                Check.Require(body.Contains(row().Item.Name) && body.Contains(Label+"/"+row().Folder),"The scrolling part does not name the item and its place");
                // Without an ID, as here, an item can only be opened and downloaded, and a file also shows its versions.
                ClientKey[] able=row().Item.IsFolder ? [ClientKey.FilesOnline,ClientKey.FilesDownload] : [ClientKey.FilesOnline,ClientKey.FilesDownload,ClientKey.FilesVersions];
                var offers=UiWait.Tree(sheet.FindViewById(Resource.Id.sheet_body)!).OfType<Button>().Skip(1).ToArray(); // after the place of the item
                Check.Require(offers.Select(b=>b.Text).SequenceEqual(able.Select(key=>ClientText.Get(key))) && offers[0].PerformClick(),"Wrong offers without an ID: "+string.Join("|",offers.Select(b=>b.Text)));
            });
            await s.Until(()=>s.Main.HasWindowFocus,"sheet closed");
            return links.Link;
        } finally { s.Runner.RemoveMonitor(links); }
    }
    private sealed class LinkMonitor : Instrumentation.ActivityMonitor
    {
        internal string Link="";
        internal bool Refuse;
        public override Instrumentation.ActivityResult OnStartActivity(Intent? intent)
        {
            if(intent?.Action!=Intent.ActionView) return null!;
            if(Refuse) throw new ActivityNotFoundException();
            Link=intent.DataString!; return new(global::Android.App.Result.Ok,null);
        }
    }

    private static async Task Restored(Screen s)
    {
        s.Answer=async(input,page)=>{
            await (input switch { ItemSearch=>page([new("x-small",false,1,Folder:"In"),new("x-large",false,2,Folder:"In")]),FolderChildren=>page([new("In",true)]),_=>Task.CompletedTask });
            return Screen.Reply(input);
        };
        await s.Open(Label); await s.Shows("In",""); s.Tap("In"); await s.Shows("In","");
        s.Press(Resource.Id.folder_search); s.Submit("x "); await s.Shows("x-large|x-small","");
        await s.Choose(ClientKey.FilesSortBy,ClientKey.FilesSize);
        using var state=new global::Android.OS.Bundle(); using var views=new global::Android.Util.SparseArray();
        s.Do(()=>{ s.Find<EditText>(Resource.Id.folder_query).Text="draft"; s.Page.Stop(); state.PutAll(s.Page.Store()); s.Main.Page.SaveHierarchyState(views); });
        // As in a new activity: the page reads first, then Android gives every view its saved state back.
        s.Sent.Clear(); s.Do(()=>{ s.Page=new(s.Main,state,s.Request); s.Page.Open(); s.Main.Page.RestoreHierarchyState(views); s.Page.Resume(); });
        await s.Shows("x-small|x-large","");
        s.Do(()=>Check.Require(s.Sent.Single() is ItemSearch { Path:"In",Query:"x" } && s.Find<EditText>(Resource.Id.folder_query).Text=="x" && s.Crumbs.EndsWith(Label+"|In") &&
            s.Find<TextView>(Resource.Id.files_order).Text==ClientText.Format(ClientKey.FilesSortUp,ClientText.Get(ClientKey.FilesSize)),"The place, search or order was lost"));
    }

    /// <summary>Back and Forward go through the places visited, as on Windows, also from and to all accounts and after the phone was turned. Notices a search that counts as a place, a way forward that outlives another choice, one that is offered without a place ahead, a press that is not in the log once with its own word or that names a place there, a line for what the page does by itself, places that grow the state Android has to keep, and places of an earlier page or process.</summary>
    private static async Task Places(Screen s)
    {
        s.Answer=async(input,page)=>{
            if(input is ItemSearch) await page([new("hit",false,1,Folder:"")]);
            if(input is FolderChildren list) await page(list.Path switch { ""=>[new("A",true)],"A"=>[new("B",true)],_=>[] });
            return Screen.Reply(input);
        };
        var logged=Presses(); var pressed=new List<string>(); void Said(string word)=>pressed.Add(Press(word)); var empty=ClientText.Get(ClientKey.FilesEmpty); var all=string.Join("|",Accounts.Select(a=>a.DisplayName));
        async Task Back(string names) { s.Back(true); Said(nameof(ClientKey.FilesBack)); await s.Shows(names,names=="" ? empty : ""); }
        async Task Forward(string to,string names) { await s.Choose([ClientText.Format(ClientKey.FilesForwardTo,to)]); Said(nameof(ClientKey.FilesForward)); await s.Shows(names,names=="" ? empty : ""); }
        async Task Last() { var ahead=ClientText.Format(ClientKey.FilesForwardTo,""); Check.Require(!(await Offered(s)).Any(entry=>entry.StartsWith(ahead)),"A way forward is offered without a place ahead"); }
        await s.Open(Label); Said(nameof(ClientKey.Account)); await s.Shows("A",""); s.Tap("A"); Said("FilesRow"); await s.Shows("B",""); s.Tap("B"); Said("FilesRow"); await s.Shows("",empty); await Last();
        // By the path to the top folder: a new place. Two searches there are none.
        s.Do(()=>Check.Require(s.Parts[1].PerformClick(),"account in the path")); Said("Go"); await s.Shows("A","");
        s.Submit("x"); await s.Shows("hit",""); s.Submit("y"); await s.Until(()=>!s.Reading && s.Results==ClientText.Format(ClientKey.FilesResults,"y"),"second search");
        s.Back(true); await s.Shows("A",""); await Back(""); s.Do(()=>Check.Require(s.Crumbs.EndsWith(Label+"|A|B"),"Back did not lead to the place before: "+s.Crumbs));
        await Forward(Label,"A"); await Last(); await Back(""); await Back("B");
        using var state=new global::Android.OS.Bundle(); s.Do(()=>{ s.Page.Stop(); state.PutAll(s.Page.Store()); s.Page=new(s.Main,state,s.Request); s.Page.Open(); }); await s.Shows("B","");
        await Forward("B",""); await Back("B"); await Back("A"); await Back(all); await Forward(Label,"A"); await Back(all);
        s.Tap("Second account"); Said(nameof(ClientKey.Account)); await s.Shows("A",""); await Last();
        s.Do(()=>Check.Require(s.Parts[0].PerformClick(),"all accounts in the path")); Said(nameof(ClientKey.Account)); await s.Shows(all,""); await Back("A"); await Back(all); s.Back(false);
        Check.Require(logged().SequenceEqual(pressed),"The log has "+string.Join(", ",logged())+", not "+string.Join(", ",pressed));
        // The places are not in what Android keeps. A page that starts anew has none; the state of an ended process still brings back the folder, and Back leads out of it.
        s.Do(()=>{ s.Page.Stop(); s.Page=new(s.Main,null,s.Request); }); await s.Open(Label); await s.Shows("A",""); s.Tap("A"); await s.Shows("B","");
        using var few=new global::Android.OS.Bundle(); s.Do(()=>few.PutAll(s.Page.Store()));
        for(int i=0;i<3;i++) { s.Do(()=>Check.Require(s.Parts[1].PerformClick(),"account in the path")); await s.Shows("A",""); s.Tap("A"); await s.Shows("B",""); }
        using var kept=new global::Android.OS.Bundle(); s.Do(()=>{ s.Page.Stop(); kept.PutAll(s.Page.Store()); s.Page=new(s.Main,null,s.Request); s.Page.Open(); }); await s.Shows(all,""); s.Back(false);
        Check.Require(kept.KeySet()!.All(key=>kept.GetStringArray(key)==null),"The places are in the state that Android keeps: "+string.Join(", ",kept.KeySet()!));
        static int Size(global::Android.OS.Bundle state) { var parcel=global::Android.OS.Parcel.Obtain()!; try { parcel.WriteBundle(state); return parcel.DataSize(); } finally { parcel.Recycle(); } }
        Check.Require(kept.KeySet()!.Order().SequenceEqual(few.KeySet()!.Order()) && Size(kept)==Size(few),"More places in the same folder grow the state that Android keeps: "+Size(few)+" to "+Size(kept));
        s.Do(()=>{ s.Page.Stop(); s.Page=new(s.Main,kept,s.Request); s.Page.Open(); }); await s.Shows("B",""); s.Do(()=>Check.Require(s.Crumbs.EndsWith(Label+"|A"),"Another folder came back: "+s.Crumbs));
        s.Back(true); await s.Shows(all,""); s.Back(false);
    }

    /// <summary>A folder that was read in part and pictures that failed are said side by side, each with its own Retry. Notices one message that takes the other away, a Retry of the pictures that reads the folder, a failure that passes on to the next folder or outlives the visit, and pictures that are not asked for again on return.</summary>
    private static async Task Pictures(Screen s)
    {
        static FolderChild Photo(string name)=>new(name,false,1,Id:"id:"+name,Rev:"1",Thumbnail:true);
        var status=ApiResult.Partial; bool fails=true;
        s.Answer=async(input,page)=>{
            if(input is not FolderChildren list) return Screen.Reply(input);
            await page(list.Path=="" ? [new("In",true),Photo("a.jpg")] : [Photo("b.jpg")]); return status==ApiResult.Ok ? Screen.Reply(input) : Screen.Failure(status);
        };
        s.Frames=async(input,frame)=>{ if(fails) return Screen.Failure(ApiResult.Failed); foreach(var path in ((ItemThumbnails)input).Paths) await frame(new Thumbnail(path,null)); return new(ApiResult.Ok); };
        string Missing() => s.Find<TextView>(Resource.Id.files_pictures) is { Visibility:ViewStates.Visible } said && s.Find<View>(Resource.Id.files_pictures_retry).Visibility==ViewStates.Visible ? said.Text! : "";
        string[] Asked() => [..s.Sent.OfType<ItemThumbnails>().SelectMany(i=>i.Paths)];
        await s.Open(Label); var part=ClientText.Format(ClientKey.FilesPartial,Screen.Reason); await s.Shows("In|a.jpg",part); await s.Until(()=>Missing()==Screen.Reason,"failed pictures");
        s.Do(()=>Check.Require(s.Line==part && s.Action==ClientText.Get(ClientKey.Retry),"The pictures hid the message of the folder")); s.Sent.Clear(); fails=false;
        s.Press(Resource.Id.files_pictures_retry); await s.Until(()=>Missing()=="" && s.Sent.Count!=0,"pictures after their Retry"); UiWait.Rest(s.Runner);
        s.Do(()=>Check.Require(s.Sent is [ItemThumbnails { Account:Home,Paths:["a.jpg"],Size:ThumbnailSize.List }] && s.Line==part && s.Action==ClientText.Get(ClientKey.Retry),"The Retry of the pictures read the folder, or took its message away"));
        // The folder's own Retry leaves the failure of the pictures alone; another folder does not inherit it.
        status=ApiResult.Ok; fails=true; s.Tap("In"); await s.Shows("b.jpg",""); await s.Until(()=>Missing()==Screen.Reason,"failed pictures of the folder"); s.Sent.Clear();
        await s.Choose(ClientKey.Refresh); await s.Until(()=>s.Sent.Count!=0 && !s.Reading,"folder read again"); s.Do(()=>Check.Require(Missing()==Screen.Reason && Asked().Length==0,"Reading the folder changed the failure of the pictures"));
        s.Do(()=>Check.Require(s.Page.Back() && Missing()=="","The next folder has the failure of the last one")); await s.Until(()=>Missing()==Screen.Reason,"its own failure");
        s.Do(()=>{ s.Page.Stop(); Check.Require(Missing()=="","The failure outlived the visit"); s.Sent.Clear(); }); fails=false; s.Do(s.Page.Open);
        await s.Until(()=>!s.Reading && Asked().Length!=0,"pictures asked for again on return"); UiWait.Rest(s.Runner); s.Do(()=>Check.Require(Asked().Distinct().SequenceEqual(["a.jpg"]) && Missing()=="","Wrong pictures on return"));
    }

    /// <summary>A deep path shows its end; with large text each message stands above its button, whole. On a page that is lower than its head, an unpinned head scrolls to its end; a pinned one stands still with the pin in view, so that it can be unpinned. Notices a message or button without height, a text that is cut off, one that no scrolling reaches without the pin, a pinned head that scrolls, and a pin that is out of view.</summary>
    private static async Task Layout(Screen s)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren) await page([new("A folder with a rather long name",true)]); return Screen.Reply(input); };
        await s.Open(Label);
        for(int depth=0;depth<4;depth++) { await s.Shows("A folder with a rather long name",""); s.Tap("A folder with a rather long name"); }
        await s.Until(()=>s.Parts.Length==6 && !s.Path.IsLayoutRequested && s.Path.Parent is HorizontalScrollView { ScrollX:>0 } bar && s.Path.Width-bar.ScrollX<=bar.Width,"end of the path in view");
        ImageButton Pin()=>s.Find<ImageButton>(Resource.Id.files_pin); var wrong=new List<string>(); bool before=false;
        await s.Until(()=>Pin().Enabled,"the saved choice of the pin"); s.Do(()=>before=Pin().Activated);
        // The second press brings the saved choice back.
        foreach(var pinned in new[]{!before,before}) { s.Press(Resource.Id.files_pin); await s.Until(()=>Pin().Enabled && Pin().Activated==pinned && !s.Head.IsLayoutRequested,"pinned "+pinned); s.Do(()=>{
            if(s.Head.TotalScrollRange!=(pinned ? 0 : s.Head.Height)) wrong.Add("The head on the screen scrolls "+s.Head.TotalScrollRange+", pinned "+pinned);
            var config=new global::Android.Content.Res.Configuration(s.Main.Resources!.Configuration){FontScale=2f};
            using var context=new ContextThemeWrapper(s.Main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
            var root=LayoutInflater.From(context)!.Inflate(Resource.Layout.files_page,null)!; float unit=context.Resources!.DisplayMetrics!.Density;
            var line=root.FindViewById<TextView>(Resource.Id.folder_message)!; var action=root.FindViewById<Button>(Resource.Id.files_action)!;
            line.Text=string.Join(" ",Enumerable.Repeat(Screen.Reason,3)); action.Text=ClientText.Get(ClientKey.FilesConnect); action.Visibility=ViewStates.Visible;
            var pictures=root.FindViewById<TextView>(Resource.Id.files_pictures)!; var again=root.FindViewById<Button>(Resource.Id.files_pictures_retry)!;
            pictures.Text=line.Text; again.Text=ClientText.Get(ClientKey.Retry); pictures.Visibility=again.Visibility=ViewStates.Visible;
            var head=root.FindViewById<AppBarLayout>(Resource.Id.files_head)!; var content=head.GetChildAt(0)!;
            // The page gives its head this in code, by the pin, and not in the layout.
            var scroll=(AppBarLayout.LayoutParams)content.LayoutParameters!; scroll.ScrollFlags=((AppBarLayout.LayoutParams)s.Head.GetChildAt(0)!.LayoutParameters!).ScrollFlags; content.LayoutParameters=scroll;
            // A small phone on its side.
            int width=(int)(640*unit),height=(int)(300*unit);
            root.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(height,MeasureSpecMode.Exactly)); root.Layout(0,0,width,height);
            if(!(line.Width>=action.Width && action.Top>=line.Bottom && pictures.Top>=action.Bottom && again.Top>=pictures.Bottom)) wrong.Add("Large text leaves no room, pinned "+pinned+": "+line.Width+"/"+action.Width);
            TextView[] parts=[line,action,pictures,again];
            var pin=root.FindViewById(Resource.Id.files_pin)!; using var seen=new global::Android.Graphics.Rect(); pin.GetDrawingRect(seen); ((ViewGroup)root).OffsetDescendantRectToMyCoords(pin,seen);
            bool reached=pinned ? head.TotalScrollRange==0 && pin.Height>0 && pin.Width>0 && seen.Top>=0 && seen.Bottom<=height && seen.Left>=0 && seen.Right<=width : head.TotalScrollRange>=head.Height-height;
            if(!(parts.All(part=>part.Height>0 && part.Layout!.Height<=part.Height && part.Bottom<=content.Height) && content.Height<=head.Height && reached))
                wrong.Add("A message or button is cut off or out of reach, pinned "+pinned+": "+string.Join(", ",parts.Select(part=>part.Top+"-"+part.Bottom))+" of "+content.Height+", head "+head.Height+", scrolls "+head.TotalScrollRange+" in "+height+", pin "+seen.Top+"-"+seen.Bottom);
        }); }
        ChooserLayout(s); Check.Require(wrong.Count==0,string.Join(" / ",wrong));
    }

    /// <summary>The pin with the host whose own settings file is blocked here. A phone that is turned while a save is held shows the choice that holds in the end, also when the save is refused. A turned phone, another account and a page made again show the saved choice and save nothing.</summary>
    internal static async Task Pin(Instrumentation runner,Main parent,TestHost fixture)
    {
        var main=UiWait.Start<Main>(runner,()=>parent.StartActivity(new Intent(parent,typeof(Main)))); var saves=UpdateCheckTests.Results("HostSetSettings");
        ImageButton? Button() => main.Page?.FindViewById<ImageButton>(Resource.Id.files_pin);
        Task Says(bool on,string step) => UiWait.Rendered(runner,main,()=>Button() is { Enabled:true } pin && pin.Activated==on,step);
        async Task Turn() { var turned=main; main=await UiWait.Opened<Main>(runner,turned.Recreate); }
        // No write ends before the new page has asked. The page is watched from then on: when its button can be pressed first, the save must have ended.
        async Task TurnWhileSaving(int ended)
        {
            int? seen=null; var answered=Task.CompletedTask;
            await fixture.HoldWrites(async()=>{
                runner.RunOnMainSync(()=>Check.Require(Button()!.PerformClick(),"press the pin")); await Turn();
                runner.RunOnMainSync(()=>Check.Require(Button() is { Enabled:false },"The new page did not wait for the save"));
                answered=UiWait.Rendered(runner,main,()=>{ if(Button() is { Enabled:true }) seen??=saves().Length; return seen!=null; },"the pin after the held save");
            });
            await answered; Check.Require(seen==ended,"The pin could be pressed after "+seen+" ended saves, not "+ended);
        }
        try {
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_files); await Says(true,"pinned without a choice"); Check.Require(fixture.Store.AppSettings.PinFilesHeader==null,"The page saved a choice that nobody made");
            var blocked=Directory.CreateDirectory(Path.Combine(fixture.Disk.State,ResourceNames.SettingsFile+".new"));
            try { await TurnWhileSaving(1); await Says(true,"the refused choice does not hold"); } finally { blocked.Delete(); }
            Check.Require(saves().Length==1 && fixture.Store.AppSettings.PinFilesHeader==null,"The refused choice was saved or tried again: "+string.Join(", ",saves()));
            await TurnWhileSaving(2); await Says(false,"the choice saved while the phone was turned");
            Check.Require(saves().Length==2 && fixture.Store.AppSettings.PinFilesHeader==false,"The choice was not saved once: "+string.Join(", ",saves()));
            await Turn(); await Says(false,"the saved choice after the phone was turned");
            await new Screen(runner,main).Case(async s=>{
                await s.Open(Label); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty)); await Says(false,"the saved choice in an account");
                using var state=new global::Android.OS.Bundle(); s.Do(()=>{ s.Page.Stop(); state.PutAll(s.Page.Store()); s.Page=new(main,state,s.Request); s.Page.Open(); }); await Says(false,"the saved choice on a page made again");
                s.Back(true); await s.Until(()=>!s.Reading && s.Table.Count==Accounts.Length,"all accounts again"); await Says(false,"the saved choice in all accounts");
                Check.Require(saves().Length==2,"A page saved the choice again: "+string.Join(", ",saves()));
                await Pinned(s,fixture);
            });
        } finally { runner.RunOnMainSync(main.Finish); }
    }

    /// <summary>The head stands still until it is unpinned; then it leaves on the way down and comes back on the way up. A saved choice is still there for a page that starts anew, one that cannot be saved is tried once and changes nothing, and an empty folder always shows its path and message.</summary>
    private static async Task Pinned(Screen s,TestHost fixture)
    {
        s.Answer=async(input,page)=>{ if(input is FolderChildren { Path:"" }) await page(Enumerable.Range(0,200).Select(i=>new FolderChild(i.ToString("D3"),true)).ToArray()); return Screen.Reply(input); };
        Task Filled() => s.Until(()=>!s.Reading && s.Table.Count==200 && s.List.ChildCount!=0 && Screen.Visible(s.Path),"long list under its head");
        void Down() => s.Drag(s.List,.9f,.7f,.5f,.3f,.1f);
        Task Says(int name,bool on) => s.Until(()=>{ var pin=s.Find<ImageButton>(Resource.Id.files_pin); return pin.Enabled && pin.ContentDescription==s.Main.GetString(name) && pin.TooltipText==pin.ContentDescription && pin.Activated==on; },"pin that says "+s.Main.GetString(name));
        async Task Saved(bool? on) { var saved=(await Appearance.Saved())!.PinFilesHeader; Check.Require(saved==on,"The host has "+saved+" for the pin"); }
        async Task Anew(int name,bool on) { s.Do(()=>{ s.Page.Stop(); s.Page=new(s.Main,null,s.Request); }); await s.Open(Label); await Filled(); await Says(name,on); }
        await Anew(Resource.String.files_pin,false); await Saved(false);
        s.Press(Resource.Id.files_pin); await Says(Resource.String.files_unpin,true); await Saved(true);
        Down(); await s.Until(()=>s.List.FirstVisiblePosition>0,"list scrolled"); s.Do(()=>Check.Require(Screen.Visible(s.Path),"The pinned head left"));
        s.Press(Resource.Id.files_pin); await Says(Resource.String.files_pin,false); await Saved(false);
        var blocked=Directory.CreateDirectory(Path.Combine(fixture.Disk.State,ResourceNames.SettingsFile+".new")); var saves=UpdateCheckTests.Results("HostSetSettings");
        try { s.Press(Resource.Id.files_pin); await s.Until(()=>s.Banner==global::SyncShark.Core.Contracts.Text.Get(TextKey.SettingsSaveFailed),"refused save named"); }
        finally { blocked.Delete(); }
        Check.Require(saves().Length==1,"A refused save was tried again: "+string.Join(", ",saves()));
        await Says(Resource.String.files_pin,false); await Saved(false);
        Down(); await s.Until(()=>!Screen.Visible(s.Path),"unpinned head away"); s.Drag(s.List,.1f,.3f,.5f,.7f,.9f); await s.Until(()=>Screen.Visible(s.Path),"head back on the way up");
        await Anew(Resource.String.files_pin,false); // as after a restart: nothing but the saved choice
        Down(); await s.Until(()=>!Screen.Visible(s.Path) && s.List.ChildCount>1,"head away on the new page");
        s.Do(()=>Check.Require(((ViewGroup)s.List.GetChildAt(1)!).GetChildAt(0)!.PerformClick(),"open a folder")); await s.Shows("",ClientText.Get(ClientKey.FilesEmpty));
        await s.Until(()=>Screen.Visible(s.Path) && Screen.Visible(s.Find<View>(Resource.Id.folder_message)),"path and message of the empty folder");
        s.Press(Resource.Id.files_pin); await Says(Resource.String.files_unpin,true); s.Back(true); await Filled();
        Down(); await s.Until(()=>s.List.FirstVisiblePosition>0,"list scrolled again"); s.Do(()=>Check.Require(Screen.Visible(s.Path),"The head left after it was pinned again"));
        await Anew(Resource.String.files_unpin,true);
    }

    /// <summary>The page inside Main: other tabs send nothing, each visit reads once, a pair's page leads back to it, and without any account row it leads to Settings. Notices a saved pair whose account leaves the list when it is not connected, or can be opened there, and an offer to connect above such a row.</summary>
    private static async Task Route(Screen s)
    {
        var main=s.Main; FilesPage original=null!; PairActivity editor=null!;
        void Tab(int id) { s.Do(()=>main.Navigation.SelectedItemId=id); UiWait.Rest(s.Runner); }
        Tab(Resource.Id.tab_home); s.Do(()=>{ original=main.files; main.files=s.Page; });
        try {
            Tab(Resource.Id.tab_pairs); Tab(Resource.Id.tab_activity); Check.Require(s.Sent.Count==0,"A hidden page read "+s.Sent.Count+" times");
            Tab(Resource.Id.tab_files); await s.Until(()=>!s.Reading && s.Table.Count==Accounts.Length,"first visit");
            Tab(Resource.Id.tab_pairs); Check.Require(s.Sent.Count==1,"One visit read "+s.Sent.Count+" times");
            // A saved pair without edits leaves without a question.
            s.Do(Runtime.SyncService.Status.Refresh); await s.Until(()=>main.Pairs.Count!=0,"a saved pair");
            editor=await UiWait.Opened<PairActivity>(s.Runner,()=>PairActivity.Open(main,main.Pairs[0].Definition.Id));
            await UiWait.Rendered(s.Runner,editor,()=>editor.FindViewById(Resource.Id.editor_fields)?.IsShown==true);
            s.Do(()=>Check.Require(editor.Navigation.FindViewById(Resource.Id.tab_files)!.PerformClick(),"Files from a pair"));
            await s.Until(()=>main.HasWindowFocus && main.Navigation.SelectedItemId==Resource.Id.tab_files && !s.Reading && s.Connected==Accounts.Length,"Files after the pair");
            Check.Require(s.Sent.Count==2,"The return from a pair read "+(s.Sent.Count-1)+" times");
            Tab(Resource.Id.tab_home); s.Answer=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,Array.Empty<AccountInfo>())); Tab(Resource.Id.tab_files);
            // The accounts of the saved pairs stay, once each; a tap on one opens nothing.
            var gone=ClientText.Get(ClientKey.Unavailable); var kept=""; s.Do(()=>kept=string.Join("|",main.Pairs.Select(p=>p.Definition.ConnectionId).Distinct().Select(_=>gone)));
            await s.Shows(kept,""); int sent=s.Sent.Count; var logged=Presses(); s.Tap(gone); UiWait.Rest(s.Runner);
            s.Do(()=>Check.Require(s.Sent.Count==sent && logged().Length==0 && s.Names==kept && s.Crumbs==ClientText.Get(ClientKey.AllAccounts),"An account that is not connected was opened"));
            s.Do(()=>Check.Require(s.Action=="","Connect is offered above the accounts of saved pairs"));
            Tab(Resource.Id.tab_home); s.Unpair(); Tab(Resource.Id.tab_files); await s.Shows("",main.GetString(Resource.String.no_accounts)!);
            s.Do(()=>Check.Require(s.Action==ClientText.Get(ClientKey.FilesConnect),"No way to connect without any account row"));
            s.Press(Resource.Id.files_action); UiWait.Rest(s.Runner);
            s.Do(()=>Check.Require(main.IsSettings,"Connect does not lead to the accounts in Settings")); Tab(Resource.Id.tab_files);
        } finally {
            s.Do(()=>{ if(editor is { IsFinishing:false,IsDestroyed:false }) editor.Finish(); main.files=original; });
        }
    }

    /// <summary>The path is one framed bar, 36 to 40 dp high to the eye, that ends before the signs, left to right and right to left, also with a long name and text at twice its size. Its parts have no outline, are as high as a finger needs, stand on one line with an arrow between them, say their name and lead to their place; the last one in Files is where the user is. A long path shows its end, and a path of one part that is wider than the bar its first word, whichever way its words and the row run.
    /// Would notice a part that looks like a button of its own, a frame that is missing or too high, a name cut off without fading, a step up that is gone, and a path that stands at its wrong end.</summary>
    private static Task PathBar(Screen s)
    {
        s.Do(()=>{
            foreach(var rtl in new[]{false,true}) foreach(var (scale,here) in new[]{(1f,true),(1f,false),(2f,true),(2f,false)}) {
                const string name="A folder with a rather long name"; string at=$"text at {scale}, ends here {here}, right to left {rtl}";
                var config=new global::Android.Content.Res.Configuration(s.Main.Resources!.Configuration){FontScale=scale};
                using var context=new ContextThemeWrapper(s.Main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
                var root=LayoutInflater.From(context)!.Inflate(Resource.Layout.folder_task,null)!; float unit=context.Resources!.DisplayMetrics!.Density; var went=new List<string>();
                root.LayoutDirection=rtl ? LayoutDirection.Rtl : LayoutDirection.Ltr;
                FolderNavigation.Crumbs(root,Label,"",name+"/In",PathNames.Child,went.Add,()=>went.Add("above"),here);
                int width=(int)(360*unit),height=(int)(640*unit); // An upright phone.
                void Lay() { root.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(height,MeasureSpecMode.Exactly)); root.Layout(0,0,width,height); }
                Lay();
                var bar=root.FindViewById<LinearLayout>(Resource.Id.folder_crumbs)!; var frame=(HorizontalScrollView)bar.Parent!; var parts=UiWait.Tree(bar).OfType<Google.Android.Material.Button.MaterialButton>().ToArray();
                Check.Require(frame.Background!=null && parts.All(part=>part.StrokeWidth==0),"The path is not one frame around plain words, "+at);
                using var drawn=global::Android.Graphics.Bitmap.CreateBitmap(frame.Width,frame.Height,global::Android.Graphics.Bitmap.Config.Argb8888!)!; using var canvas=new global::Android.Graphics.Canvas(drawn);
                frame.Background!.SetBounds(0,0,frame.Width,frame.Height); frame.Background.Draw(canvas);
                float looks=Enumerable.Range(0,frame.Height).Count(y=>global::Android.Graphics.Color.GetAlphaComponent(drawn.GetPixel(frame.Width/2,y))!=0)/unit;
                Check.Require(looks>=36 && (scale>1 || looks<=41),$"The bar looks {looks} dp high, {at}"); // One dp for rounding to whole pixels.
                int finger=context.Resources.GetDimensionPixelSize(Resource.Dimension.touch_target);
                Check.Require(parts.All(part=>part.Height>=finger && part.Height<=frame.Height && part.LineCount<=1 && (part.Layout?.Height ?? 0)<=part.Height),"A part is too low for a finger or cut off, "+at);
                var search=root.FindViewById(Resource.Id.folder_search)!;
                Check.Require(frame.CanScrollHorizontally(rtl ? -1 : 1) && frame.HorizontalFadingEdgeEnabled && (rtl ? search.Right<=frame.Left : frame.Right<=search.Left),"The long path does not scroll and fade inside its frame, "+at);
                string[] names=[ClientText.Get(ClientKey.AllAccounts),Label,name,..(here ? new[]{"In"} : [])];
                Check.Require(parts.Select(Screen.Said).SequenceEqual(names) && bar.ChildCount==2*parts.Length-(here ? 1 : 0) && Enumerable.Range(0,bar.ChildCount).All(i=>(bar.GetChildAt(i) is ImageView)==(i%2==1)),"Wrong names or arrows, "+at);
                Check.Require(parts.Select(part=>part.Enabled).SequenceEqual(names.Select(part=>part!="In")) && (!here || parts[^1].Typeface!.IsBold && parts[^1].CurrentTextColor!=parts[1].CurrentTextColor),"The place where the user is does not stand out, "+at);
                foreach(var part in parts.Where(part=>part.Enabled)) Check.Require(part.PerformClick(),"A step up cannot be pressed, "+at);
                Check.Require(went.SequenceEqual(["above","",name]),"The steps led to "+string.Join("|",went)+", "+at);
                // The path takes its place just before it is drawn; nothing draws this one.
                int back=rtl ? 1 : -1; // Towards the first word.
                bar.ViewTreeObserver!.DispatchOnPreDraw();
                Check.Require(frame.CanScrollHorizontally(back) && !frame.CanScrollHorizontally(-back),"The end of the long path is not in view, "+at);
                // Words that run from left to right, and Hebrew letters, which run from right to left.
                foreach(string alone in new[]{name+" "+name,string.Join(' ',Enumerable.Repeat("\u05D0\u05D1\u05D2\u05D3",16))}) {
                    FolderNavigation.Crumbs(root,alone,"",here ? "" : "In",PathNames.Child,_=>{},here:here); Lay(); bar.ViewTreeObserver!.DispatchOnPreDraw();
                    var part=(TextView)bar.GetChildAt(0)!; float left=bar.Left+part.Left+part.TotalPaddingLeft-frame.ScrollX;
                    float[] word=[left+part.Layout!.GetPrimaryHorizontal(0),left+part.Layout.GetPrimaryHorizontal(alone.IndexOf(' '))];
                    Check.Require(bar.Width>frame.Width && word.Min()>=0 && word.Max()<=frame.Width,$"The first word of a path of one part is not in view: {string.Join(" to ",word)} of {frame.Width}, {alone}, {at}");
                }
            }
        });
        return Task.CompletedTask;
    }

    /// <summary>A folder page has the search and the message above one list; the list starts with the path beside its signs and the hint, and its last lines are what is said about the rows and the phone's own picker.
    /// Would notice a part of the page in another place, and a last line that is missing or stands above the folders.</summary>
    private static void ChooserLayout(Screen s) => s.Do(()=>{
        var root=(ViewGroup)s.Main.LayoutInflater.Inflate(Resource.Layout.folder_task,null)!;
        new FolderItems(root,_=>{},parent=>{ var row=ListRow.Create(parent); row.Id=Resource.Id.folder_system; return row; }).Update("","",[],false,null,()=>{});
        var list=root.FindViewById<ListView>(Resource.Id.folder_children)!; var lines=(FolderLines)((HeaderViewListAdapter)list.Adapter!).WrappedAdapter!; var head=list.FindViewById<LinearLayout>(Resource.Id.folder_head)!;
        Check.Require(new[]{Resource.Id.folder_crumbs,Resource.Id.folder_refresh,Resource.Id.folder_search,Resource.Id.folder_new}.All(id=>head.GetChildAt(0)!.FindViewById(id)!=null) &&
            head.GetChildAt(1)!.Id==Resource.Id.folder_hint && list.HeaderViewsCount==1 && root.GetChildAt(0)!.Id==Resource.Id.folder_search_box && root.GetChildAt(1)!.Id==Resource.Id.folder_message &&
            root.GetChildAt(2)==list && lines.Count==3 && lines[0].Own==null && lines[1].Own?.Id==Resource.Id.folder_below && lines[2].Own?.Id==Resource.Id.folder_system,"The chooser's page changed");
        var row=lines.GetView(0,null,list); int gutter=s.Main.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter);
        Check.Require(row.PaddingStart==gutter && row.PaddingEnd==gutter,"The folder on screen does not stand in line with the page");
    });

    /// <summary>Counts what one read of one and of two full Dropbox pages does to the list on screen.</summary>
    private static async Task Sizes(Screen s)
    {
        const int full=Dropbox.DropboxProtocol.ListPageMaximum;
        // Every name differs, and the order of arrival is far from the order on screen.
        static FolderChild[] Items(int pages) => Enumerable.Range(0,pages*full).Select(i=>new FolderChild((i*7919L%(pages*full)).ToString("D6"),false,i)).ToArray();
        int frames=0;
        s.Answer=async(input,page)=>{
            if(input is FolderChildren { Path:"" }) await page([new("1",true),new("2",true)]);
            else if(input is FolderChildren list) foreach(var part in Items(int.Parse(list.Path)).Chunk(full)) { await page(part); frames++; }
            return Screen.Reply(input);
        };
        await s.Open(Label);
        foreach(var pages in new[]{1,2}) {
            await s.Shows("1|2",""); int count=pages*full; frames=0;
            using var draws=new Draws(s.Table); s.Do(()=>s.Table.RegisterDataSetObserver(draws));
            var clock=System.Diagnostics.Stopwatch.StartNew(); long before=GC.GetTotalAllocatedBytes(); s.Sent.Clear();
            try {
                s.Tap(pages.ToString());
                await s.Until(()=>!s.Reading && s.Table.Count==count && !s.List.IsLayoutRequested && Title(s.List.GetChildAt(0))==0.ToString("D6"),"all "+count+" rows drawn");
            } finally { s.Do(()=>s.Table.UnregisterDataSetObserver(draws)); }
            var elapsed=clock.ElapsedMilliseconds; var bytes=GC.GetTotalAllocatedBytes()-before;
            s.Do(()=>Check.Require(Enumerable.Range(0,count).All(i=>s.Table[i].Item.Name==i.ToString("D6")),"The full list is not in order"));
            // The first page and the end of the read publish the list; one page is both.
            Check.Require(s.Sent.Count==1 && frames==pages && draws.Count==pages,$"{count} items: {s.Sent.Count} requests, {frames} pages, {draws.Count} draws");
            var views=new HashSet<int>(); int shown=0;
            for(int jump=0;jump<5;jump++) {
                int at=jump*count/5; s.Do(()=>s.List.SetSelection(at));
                await s.Until(()=>s.List.FirstVisiblePosition==at && !s.List.IsLayoutRequested,"row "+at);
                s.Do(()=>{ for(int i=0;i<s.List.ChildCount;i++) { shown++; views.Add(Java.Lang.JavaSystem.IdentityHashCode(s.List.GetChildAt(i))); } });
            }
            Check.Require(views.Count<shown,$"{count} items: {shown} rows were shown by {views.Count} views, none was used again");
            // A model, not the page itself: the same sorts of the same rows, with a comparer that counts.
            var names=new Counted(); List<Target> rows=[]; var sent=Items(pages).Select(item=>new Target(item,"",item.Name)).ToArray();
            foreach(var length in new[]{full,count}.Distinct()) { rows=[..sent[..length]]; FilesPage.Sort(rows,ClientKey.Name,false,names); }
            global::Android.Util.Log.Info("SyncTests",$"Files {count} items: pages={frames} draws={draws.Count} rows={shown} views={views.Count} ms={elapsed} bytes={bytes} model comparisons={names.Count}");
            s.Back(true);
        }
        static string Title(View? row) => row?.FindViewById<TextView>(Resource.Id.row_title)?.Text!;
    }
    private sealed class Draws(FilesRows table) : DataSetObserver
    {
        internal int Count;
        public override void OnChanged() { if(table.Count!=0) Count++; }
    }
    private sealed class Counted : IComparer<string>
    {
        internal int Count;
        public int Compare(string? a,string? b) { Count++; return StringComparer.CurrentCultureIgnoreCase.Compare(a,b); }
    }
}
