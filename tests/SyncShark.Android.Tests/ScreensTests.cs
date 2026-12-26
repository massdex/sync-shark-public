using Android.App;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Android.Runtime;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Android.Tests;

internal static class ScreensTests
{
    internal static void Picker(Instrumentation runner, Activity activity) => FolderPickerTests.Run(runner,activity);

    internal static void ClickDialog(int id)
    {
        var button = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<Button>(id)).Last(b => b?.IsShown == true);
        Check.Require(button!.PerformClick(), nameof(Button.PerformClick));
    }

    internal static async Task Backend(Context context)
    {
        const string id = "pair", leaf = "blocked";
        await using var host = new TestHost(context);
        await host.Open(); await host.Add(id);
        await Archive(context,host);
        await host.Store.Pairs.SetPausedAsync([id], true, default);
        await host.Start();
        var status = ScreenHost.Value<HostInfo>(await host.Call(ScreenHost.Method(CommandKeys.Status), new Empty()));
        var pairs = ScreenHost.Value<Page<PairInfo>>(await host.Call(ScreenHost.Method(CommandKeys.PairsList), new PageFrom()));
        Check.Require(status.State == HostInfo.Ready && pairs.Items.Single().Notices == 0, nameof(HostInfo.Ready));
        await host.Call("pair.update", new PairUpdate(id, Name: leaf));
        Check.Require(ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Definition.Name == leaf, nameof(PairUpdate));
        Check.Require(ScreenHost.Value<AccountInfo[]>(await host.Call(ScreenHost.Method(nameof(AccountList)), new AccountList())).Length == 0, nameof(AccountList));
        var runs = ScreenHost.Value<Page<RunInfo>>(await host.Call(ScreenHost.Method(nameof(RunList)), new RunList(id)));
        Check.Require(runs.Items.Count == 0, nameof(RunList));
        await HistoryFeedTests.Windows(host, id, SeedActivity(host, id));
        await RecordNotice(host, id, leaf);
        var info = ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id)));
        var method = ScreenHost.Method(nameof(ItemList));
        var visible = ScreenHost.Value<Page<ItemInfo>>(await host.Call(method, new NoticeFilter().Page(id, false, null, null)));
        Check.Require(info.Notices == 1 && visible.Items.Single().Path == leaf, nameof(ItemList.Notices));
        await host.Call(ScreenHost.Method(CommandKeys.Ignore), new SetIgnored(id, leaf, true));
        var hidden = ScreenHost.Value<Page<ItemInfo>>(await host.Call(method, new NoticeFilter().Page(id, true, null, null)));
        Check.Require(hidden.Items.Single().Path == leaf && ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(id))).Notices == 0, nameof(ItemList.Ignored));
    }
    private static async Task Archive(Context context,TestHost host)
    {
        var root=host.Disk.Root; var cache=host.Disk.State;
        var log=Directory.CreateDirectory(ResourceNames.LogDirectory(root));
        var database=ResourceNames.DatabasePath(root); Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        StoreBackup.CopyTo(Path.Combine(cache,"fixture.db"),database);
        const string logName="fixture.log";
        File.WriteAllText(Path.Combine(log.FullName,logName),logName);
        File.WriteAllText(Path.Combine(log.FullName,"credentials.json"),nameof(Archive));
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(database)!,ResourceNames.SettingsFile),nameof(Archive));
        var path=await DiagnosticArchive.Build(root,cache,DiagnosticsProvider.ExportDirectory(context,cache),nameof(Archive),nameof(HealthChecks),default);
        using var zip=System.IO.Compression.ZipFile.OpenRead(path);
        var expected=new HashSet<string>{"version.txt","health-check.txt",ResourceNames.LogsFolder+"/"+logName,ResourceNames.EngineFolder+"/"+ResourceNames.DatabaseFile};
        Check.Require(zip.Entries.Count==expected.Count && expected.SetEquals(zip.Entries.Select(e=>e.FullName)),nameof(DiagnosticArchive));

    }
    // One more hit than fits: the final move must release only one key, not a viewport's worth.
    internal static string[] SeedActivity(TestHost host, string pair, string? newest = null, string? logId = null)
    {
        var settings = SettingsParser.Load();
        var files = new LogFiles();
        var path = files.Resolve(host.Disk.State, pair, logId ?? ResourceNames.NewId())!;
        using var log = new RunLog(files, path, settings.LogBufferCharacters);
        var names = Enumerable.Range(0, settings.StoragePageSize + 1).Select(i => $"sample-{i}.txt").ToArray();
        if (newest != null) names[0] = newest;
        foreach (var name in names.Reverse())
            log.Line(LogLine.Of(nameof(RunEventKind.Effect), nameof(Op.Upload), name, "", nameof(Side.Remote)));
        return names;
    }

    internal static async Task SeedNotice(TestHost host)
    {
        const string id = "pair";
        await host.Add(id);
        await host.Store.Pairs.SetPausedAsync([id], true, default);
        await RecordNotice(host, id, "blocked");
        ShellNavigationTests.SeedRun(host,id);
    }

    private static Task RecordNotice(TestHost host, string id, string leaf, TextKey reason = TextKey.FailLocalInUse) =>
        RecordNotices(host,id,[leaf],reason);

    private static async Task RecordNotices(TestHost host,string id,string[] paths,TextKey reason)
    {
        var facts = new LocalFacts(false, 1, 1, 1);
        await host.Store.Observed.ApplyLocalAsync(id,paths.Select(path=>new LocalSeen(path,facts)).ToArray(),null,default);
        await host.Store.Base.RecordAsync(id,paths.Select(path=>new Recorded(host.Store.Pairs.Find(id,PathNames.Key(path))!,
            RecordKind.Failed,facts,null,null,reason.ToString(),long.MaxValue)).ToArray(),default);
    }

    private static async Task OnScreen(Instrumentation runner,Func<Task> action,string step)
    {
        Task pending = null!;
        runner.RunOnMainSync(()=>pending=action());
        await StageLimit.Run(step,token=>pending.WaitAsync(token));
    }

    private static ListView Items(Notices sheet) => sheet.overlay.FindViewById<ListView>(Resource.Id.notice_items)!;
    private static string Feedback(Notices sheet) => sheet.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!;
    private static View Bulk(Notices sheet) => sheet.overlay.FindViewById(Resource.Id.notice_bulk)!;
    private static string CountLabel(Main main,int count) => string.Format(main.GetString(Resource.String.bulk_actions),count);
    private static IEnumerable<View> Visible() => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).Where(v=>v.IsShown);
    private static bool Shows(View list,string text) => UiWait.Tree(list).OfType<TextView>().Any(v=>v.IsShown && v.Text==text);
    private static IMenuItem Bell(Main main) => main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.Menu.FindItem(Resource.Id.notices_action)!;

    private static async Task RefreshPairs(Instrumentation runner,Main main)
    {
        IReadOnlyList<PairInfo> before=null!;
        runner.RunOnMainSync(()=>{
            before=main.Snapshot.Items;
            main.Snapshot.Refresh();
        });
        await UiWait.Rendered(runner,main,()=>main.Snapshot.Items!=null && !ReferenceEquals(before,main.Snapshot.Items));
    }

    private static async Task LiveBell(Instrumentation runner,Main main,TestHost host)
    {
        const string id="pair", leaf="blocked";
        TextView Badge()=>Bell(main).ActionView!.FindViewById<TextView>(Resource.Id.notice_count)!;
        Task Change(bool hide)=>host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,leaf,hide));
        async Task Warning(string? error) {
            await host.Store.Pairs.SetPairErrorAsync(id,error,default);
            await RefreshPairs(runner,main);
        }
        foreach(bool options in new[]{false,true}) {
            runner.RunOnMainSync(()=>Check.Require(options?main.OnOptionsItemSelected(Bell(main)):Bell(main).ActionView!.PerformClick(),nameof(LiveBell)));
            ListView? list=null;
            await UiWait.Rendered(runner,main,()=>Badge().Text=="1" && (list=Visible().OfType<ListView>().LastOrDefault(v=>v.Id==Resource.Id.notice_items))!=null &&
                Shows(list,leaf) && list.RootView!.FindViewById(Resource.Id.notice_filter)!.Enabled,"A1 seeded notice");
            View root=null!;
            runner.RunOnMainSync(()=>root=list!.RootView!);
            try {
                if (!options) {
                    await Change(true);
                    await UiWait.Rendered(runner,main,()=>Badge().Visibility==ViewStates.Gone && list.IsShown && list.Count==0 &&
                        Shows(root,Notices.T(ClientKey.EmptyNotices)) && !root.FindViewById(Resource.Id.notice_bulk)!.IsShown,"A1 zero badge and empty open sheet");
                    await Change(false);
                    await UiWait.Rendered(runner,main,()=>Badge().Text=="1" && Shows(list,leaf),"A4 second live badge and row");
                }
                await Warning(nameof(TextKey.FailRootChanged));
                await UiWait.Rendered(runner,main,()=>Badge().Text=="2" && list.Count==2 && Shows(list,Notices.T(ClientKey.Notices)),"A1 pair warning");
                await Warning(null);
                await UiWait.Rendered(runner,main,()=>Badge().Text=="1" && list.Count==1 && Shows(list,leaf) && !Shows(list,Notices.T(ClientKey.Notices)),"A1 only the unrelated row survives");
            } finally {
                runner.RunOnMainSync(()=>root.FindViewById(Resource.Id.notice_close)!.PerformClick());
                await UiWait.Rendered(runner,main,()=>!list.IsShown);
            }
            await Change(true);
            await UiWait.Rendered(runner,main,()=>Badge().Visibility==ViewStates.Gone && !Visible().Any(v=>v.Id==Resource.Id.notice_items),"A4 no dismissed sheet");
            await Change(false);
            await UiWait.Rendered(runner,main,()=>Badge().Text=="1");
        }
    }

    private static async Task NoticeChoices(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string leaf="match.", other="match ";
        await RecordNotices(host,id,[leaf,other,"outside."],TextKey.FailNameForbidden);
        await RefreshPairs(runner,main);
        sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        sheet.search="match";
        sheet.filter.ChooseReason(nameof(TextKey.FailNameForbidden));
        sheet.filter.ChoosePart(PathNames.EndsWithDot);
        await OnScreen(runner,sheet.Show,"A2 selected filter");
        var list=Items(sheet);
        await UiWait.Rendered(runner,main,()=>Shows(list,leaf) && list.Count==1 && sheet.filter.Characters.Count==2);
        var before=sheet.filter.Reasons;
        await host.Store.Pairs.SetNameAsync(id,"renamed",default);
        await host.Store.Pairs.IgnoreAsync("pair","blocked",default);
        await RefreshPairs(runner,main);
        runner.RunOnMainSync(()=>Check.Require(sheet.live==null && ReferenceEquals(before,sheet.filter.Reasons) &&
            sheet.overlay.FindViewById<TextView>(Resource.Id.notice_scope)!.Text!.StartsWith(id,StringComparison.Ordinal),"A2 out of scope and name-only change"));
        await host.Store.Pairs.IgnoreAsync(id,leaf,default);
        await RefreshPairs(runner,main);
        await UiWait.Rendered(runner,main,()=>list.Count==0 && !Bulk(sheet).IsShown && sheet.filter.Scope is [{Count:0}] &&
            sheet.filter.Part==PathNames.EndsWithDot && sheet.filter.Reason==nameof(TextKey.FailNameForbidden) && sheet.search=="match" && sheet.Id==id,
            "A2 selected zero-count character survives");
        runner.RunOnMainSync(()=>sheet.overlay.FindViewById(Resource.Id.notice_filter)!.PerformClick());
        await UiWait.Rendered(runner,main,()=>Visible().OfType<CompoundButton>().Any(b=>b.Checked && b.Text==NoticeFilter.PartLabel(sheet.filter.Scope.Single())) &&
            Visible().OfType<CompoundButton>().Any(b=>b.Text==ClientText.Format(ClientKey.NoticeChoice,main.GetString(Resource.String.all_choices),1)),"A2 filter totals");
        runner.RunOnMainSync(()=>Visible().OfType<Button>().Last(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick());
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && list.Count==0);
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,leaf,false,nameof(TextKey.FailNameForbidden)));
        await UiWait.Rendered(runner,main,()=>Shows(list,leaf) && list.Count==1 && Bulk(sheet).ContentDescription==CountLabel(main,1) && Bulk(sheet).IsShown);
    }

    private static void Prompt(Instrumentation runner,Main main,Notices sheet,ClientKey action,int count)
    {
        ShellNavigationTests.Pick(runner,()=>Bulk(sheet),Notices.T(action));
        runner.RunOnMainSync(()=>Check.Require(Visible().OfType<TextView>().Any(v=>v.Id==global::Android.Resource.Id.Message && v.Text==CountLabel(main,count)),"A3 prompt count"));
    }

    private static void ChooseOpenAction(Instrumentation runner,ClientKey label)
    {
        runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var text=Visible().OfType<TextView>().Last(v=>v.Text==Notices.T(label));
            var list=Visible().OfType<ListView>().Last(l=>UiWait.Tree(l).Contains(text));
            int position=list.GetPositionForView(text);
            Check.Require(list.PerformItemClick(list.GetChildAt(position-list.FirstVisiblePosition),position,list.GetItemIdAtPosition(position)),label.ToString());
        });
    }

    private static async Task MuteItem(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string leaf="example.txt", message="Connection lost";
        await RecordNotice(host,id,leaf);
        var row=host.Store.Pairs.Find(id,PathNames.Key(leaf))!;
        await host.Store.Base.RecordAsync(id,[new(row,RecordKind.Failed,row.Local,null,null,nameof(TextKey.DownloadIncomplete)+"\t"+message,long.MaxValue)],default);
        await RefreshPairs(runner,main); sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        await OnScreen(runner,sheet.Show,"Mute action"); var list=Items(sheet);
        await UiWait.Rendered(runner,main,()=>Shows(list,leaf) && sheet.RowsReady);
        runner.RunOnMainSync(()=>{
            var actions=new Screens.NoticeActions(main,sheet);
            Check.Require(!actions.Offered(null!).Any(c=>c.Word==NoticeOffer.Mute) && GlyphPaths.Stop!=GlyphPaths.Pause &&
                actions.Offered(new(sheet.pair,new(leaf,Actions:[NoticeOffer.Mute],IsFolder:true))).Single().Label==ClientKey.NoticeMuteFolder,
                "Mute belongs only to the file or folder row");
            Check.Require(!UiWait.Tree(list).OfType<TextView>().Any(v=>v.Text?.Contains(message)==true),"Detail on notice row");
            ((ViewGroup)list.GetChildAt(0)!).GetChildAt(0)!.PerformClick();
        });
        await UiWait.Rendered(runner,main,()=>Visible().OfType<TextView>().Any(v=>v.Text?.EndsWith(message,StringComparison.Ordinal)==true));
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        ShellNavigationTests.Pick(runner,()=>list.GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),Notices.T(ClientKey.NoticeMuteFile));
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && list.Count==0);
        await OnScreen(runner,async ()=>{sheet.hidden=true;await sheet.Load();},"Ignored after mute");
        await UiWait.Rendered(runner,main,()=>Shows(list,"Always ignored") && Shows(list,leaf));
        ShellNavigationTests.Pick(runner,()=>list.GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),Notices.T(ClientKey.NoticeUnhide));
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && list.Count==0);
    }

    private static async Task ChangedMenu(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string b="extra";
        await RecordNotice(host,id,b,TextKey.FailLocalNoSpace);
        await host.Store.Pairs.IgnoreAsync(id,b,default);
        await RefreshPairs(runner,main);
        await OnScreen(runner,sheet.Show,"A3 one-group menu");
        await UiWait.Rendered(runner,main,()=>Bulk(sheet).IsShown && Bulk(sheet).IsLaidOut);
        runner.RunOnMainSync(()=>Bulk(sheet).PerformClick());
        await UiWait.Rendered(runner,main,()=>Visible().OfType<TextView>().Any(t=>t.Text==Notices.T(ClientKey.NoticeExclude)));
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,b,false));
        await UiWait.Rendered(runner,main,()=>Items(sheet).Count==2 && Bulk(sheet).ContentDescription==CountLabel(main,2),"A3 changed menu before tap");
        ChooseOpenAction(runner,ClientKey.NoticeExclude);
        await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Feedback(sheet)==main.GetString(Resource.String.request_not_completed),"A3 stale single-group action refused");
        Check.Require(host.Definition(id).Rules.Exclusions.Count==0 && host.Definition("pair").Rules.Exclusions.Count==0,"A3 unexpected exclusion");
    }

    private static async Task Consent(Instrumentation runner,Main main,TestHost host,Notices sheet,string id,ClientKey action,bool vanish=false,bool cancel=false)
    {
        const string a="batch-a", b="batch-b";
        bool restore=action==ClientKey.NoticeUnhide, retry=action==ClientKey.NoticeRetry;
        await RecordNotice(host,id,a);
        await RecordNotice(host,id,b,TextKey.FailLocalNoSpace);
        await host.Store.Pairs.IgnoreAsync(id,restore?a:b,default);
        await RefreshPairs(runner,main);
        sheet.search="batch";
        sheet.hidden=restore;
        await OnScreen(runner,sheet.Show,"A3 initial scope");
        var list=Items(sheet);
        await UiWait.Rendered(runner,main,()=>list.Count==1 && Shows(list,a));
        Prompt(runner,main,sheet,action,1);
        Task Change(string path,bool hide)=>host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,path,hide));
        bool answered=false;
        try {
            await Change(b,restore);
            await UiWait.Rendered(runner,main,()=>list.Count==2 && Shows(list,b) && Bulk(sheet).ContentDescription==CountLabel(main,2),"A3 underlying two-count repaint");
            if (vanish) {
                await Change(a,true);
                await UiWait.Rendered(runner,main,()=>list.Count==1 && Shows(list,b) && !Shows(list,a));
            }
            runner.RunOnMainSync(()=>ClickDialog(cancel?global::Android.Resource.Id.Button2:global::Android.Resource.Id.Button1));
            answered=true;
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady);
            var page=ScreenHost.Value<Page<ItemInfo>>(await host.Call(ScreenHost.Method(nameof(ItemList)),new NoticeFilter().Page(id,restore,null,null)));
            Check.Require(page.Items.Any(i=>i.Path==b && i.NextRetryMs==long.MaxValue && i.Attempts==1),"A3 unconfirmed group B was touched");
            Check.Require(page.Items.Any(i=>i.Path==a && i.NextRetryMs<long.MaxValue && i.Attempts==0)==(retry && !cancel) &&
                page.Items.Any(i=>i.Path==a)==(cancel || retry),"A3 wrong group A outcome");
            var result=ClientText.Format(retry?ClientKey.NoticeRetryQueued:restore?ClientKey.NoticeRestored:ClientKey.NoticeIgnored,vanish?0:1);
            runner.RunOnMainSync(()=>Check.Require(cancel?string.IsNullOrEmpty(Feedback(sheet)):Feedback(sheet)==result,"A3 acknowledged total"));
        } finally { if(!answered)runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button2)); }
    }

    private static async Task NoticePages(Instrumentation runner,Main main,TestHost host,Notices sheet,string id,bool bulk)
    {
        const string tail="tail", last="page-last", first="page-first";
        var paths=Enumerable.Range(0,ScreenHost.PageSize+1).Select(i=>$"page-{i}").ToArray();
        await RecordNotices(host,id,paths,TextKey.FailLocalInUse);
        await host.Add(tail,"/Tail");
        await host.Store.Pairs.SetPausedAsync([tail],true,default);
        await RecordNotices(host,tail,[first,last],TextKey.FailLocalInUse);
        await RefreshPairs(runner,main);
        sheet.search="page-";
        await OnScreen(runner,sheet.Show,"A2 first page");
        if (bulk) {
            await NoticeTotals(runner,main,host,sheet,tail,last,paths.Length+2);
            return;
        }
        var list=Items(sheet);
        var next=sheet.overlay.FindViewById(Resource.Id.notice_next)!;
        await UiWait.Rendered(runner,main,()=>next.IsShown && list.Count==paths.Length);
        runner.RunOnMainSync(()=>next.PerformClick());
        await UiWait.Rendered(runner,main,()=>list.Count==2 && Shows(list,first) && Shows(list,last) && !next.IsShown);
        int top=0;
        runner.RunOnMainSync(()=>top=list.GetChildAt(0)!.Top);
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(tail,last,true));
        await UiWait.Rendered(runner,main,()=>list.Count==1 && Shows(list,first) && !Shows(list,last) && !next.IsShown &&
            list.GetChildAt(0)?.Top==top,"A2 retained later page and anchor");
        await host.Store.Pairs.RemoveAsync(tail,default);
        host.Accounts.Remove(tail);
        await RefreshPairs(runner,main);
        await UiWait.Rendered(runner,main,()=>list.Count==0 && !next.IsShown && Feedback(sheet)==Notices.T(ClientKey.EmptyNotices),"A2 cursor owner removed");
    }

    private static async Task NoticeTotals(Instrumentation runner,Main main,TestHost host,Notices sheet,string tail,string last,int total)
    {
        await UiWait.Rendered(runner,main,()=>Bulk(sheet).IsShown && Bulk(sheet).IsLaidOut && Bulk(sheet).ContentDescription==CountLabel(main,total));
        Prompt(runner,main,sheet,ClientKey.NoticeIgnore,total);
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        string result=ClientText.Format(ClientKey.NoticeIgnored,total);
        await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Feedback(sheet).Contains(result) &&
            Feedback(sheet).Contains(Notices.T(ClientKey.EmptyNotices)) && Items(sheet).Count==0,"A3 continuation across two owners");
        Check.Require(host.Store.Pairs.VisibleNotice("pair","blocked")!=null,"A3 search widened");
        // Accept the post-action counts before the external restore, even when the action's own read won the race.
        await UiWait.Rendered(runner,main,()=>main.Pairs.Where(p=>p.Definition.Id!="pair").All(p=>p.Notices==0) && main.Pairs.Count==3);
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(tail,last,false));
        await UiWait.Rendered(runner,main,()=>Shows(Items(sheet),last) && Feedback(sheet)==result && Bulk(sheet).ContentDescription==CountLabel(main,1),"A2 restored row retains result without empty text");
    }

    private static async Task IgnoredChanges(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string leaf="hidden";
        await RecordNotice(host,id,leaf);
        await RefreshPairs(runner,main);
        sheet.hidden=true;
        await OnScreen(runner,sheet.Show,"A5 ignored view");
        Task Change(bool hide)=>host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,leaf,hide));
        await Change(true);
        await UiWait.Rendered(runner,main,()=>Shows(Items(sheet),leaf),"A5 externally ignored row appears");
        await Change(false);
        await UiWait.Rendered(runner,main,()=>Items(sheet).Count==0 && !Bulk(sheet).IsShown,"A5 externally restored row leaves");
        using var intent=new Intent(runner.TargetContext,typeof(HealthActivity)).AddFlags(ActivityFlags.NewTask)!;
        var cover=(HealthActivity)runner.StartActivitySync(intent)!;
        try {
            await UiWait.Rendered(runner,cover,()=>!main.Lifecycle.CurrentState.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Started) && cover.Pairs.Count==2);
            await Change(true);
            await UiWait.Rendered(runner,cover,()=>cover.Pairs.Any(p=>p.Definition.Id==id && p.Notices==0));
            runner.RunOnMainSync(()=>Check.Require(Items(sheet).Count==0 && main.Pairs.Any(p=>p.Definition.Id==id && p.Notices==1),"A5 stopped activity"));
        } finally { runner.RunOnMainSync(cover.Finish); }
        await UiWait.Rendered(runner,main,()=>Shows(Items(sheet),leaf),"A5 resumed snapshot");
    }

    private static async Task BusyChange(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actions=new Screens.NoticeActions(main,sheet);
        Task busy=null!;
        runner.RunOnMainSync(()=>busy=actions.Busy(()=>release.Task));
        try {
            await RecordNotice(host,id,"waiting");
            await RefreshPairs(runner,main);
            runner.RunOnMainSync(()=>Check.Require(sheet.working && main.Pairs.Any(p=>p.Definition.Id==id && p.Notices==1) &&
                !Shows(Items(sheet),"waiting"),"A5 changed snapshot during Busy"));
        } finally { release.SetResult(); }
        await StageLimit.Run("A5 release Busy",token=>busy.WaitAsync(token));
        runner.RunOnMainSync(()=>Check.Require(!sheet.working && sheet.live==null && Items(sheet).Count==0,"A5 no replay on release"));
    }

    private static async Task Supersession(Instrumentation runner,Main main,TestHost host,Notices sheet,string id,bool fail)
    {
        await RefreshPairs(runner,main);
        sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        await OnScreen(runner,sheet.Show,"A5 selected empty pair");
        await BusyChange(runner,main,host,sheet,id);
        if (fail) {
            // The accepted snapshot still lists the pair. Its actual request must fail and offer manual Retry.
            await host.Store.Pairs.RemoveAsync(id,default);
            host.Accounts.Remove(id);
            runner.RunOnMainSync(main.PairsChanged);
            var retry=sheet.overlay.FindViewById(Resource.Id.notice_retry_read)!;
            await UiWait.Rendered(runner,main,()=>retry.IsShown && !sheet.RowsReady && !Bulk(sheet).IsShown && !string.IsNullOrEmpty(Feedback(sheet)),"A6 current read failure offers Retry");
            await RefreshPairs(runner,main);
            runner.RunOnMainSync(()=>retry.PerformClick());
            await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !retry.IsShown && sheet.Id==id && Items(sheet).Count==0,"A6 removed selection never widens");
            return;
        }
        await OnScreen(runner,()=>{
            main.PairsChanged();
            sheet.search="winner";
            return sheet.Load(result:nameof(Supersession));
        },"A6 manual filter over the accepted delta");
        await RecordNotice(host,id,"winner");
        await RefreshPairs(runner,main);
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && Items(sheet).Count==1 && Shows(Items(sheet),"winner") &&
            Feedback(sheet)==nameof(Supersession) && Bulk(sheet).ContentDescription==CountLabel(main,1) &&
            !sheet.overlay.FindViewById(Resource.Id.notice_next)!.IsShown && !sheet.overlay.FindViewById(Resource.Id.notice_progress)!.IsShown,
            "A6 winning filter, feedback and continuation");
    }

    private static async Task LiveNotices(Instrumentation runner,Main main,TestHost host)
    {
        const string id="sample";
        var failures=new List<Exception>();
        async Task Scenario(string name,Func<Notices,Task> run,bool add=true) {
            var sheet=new Notices(main);
            try {
                if(add) {
                    await host.Add(id,"/Sample");
                    await host.Store.Pairs.SetPausedAsync([id],true,default);
                }
                await run(sheet);
                SharedStorage.Report(runner,name+" passed");
            } catch(Exception error) {
                SharedStorage.Report(runner,name+" failed: "+error.Message);
                failures.Add(new InvalidDataException(name,error));
            } finally {
                runner.RunOnMainSync(()=>sheet.overlay?.Dismiss());
                foreach(var pair in new[]{id,"tail"})
                    if(host.Accounts.Remove(pair))await host.Store.Pairs.RemoveAsync(pair,default);
                await host.Store.Pairs.SetPairErrorAsync("pair",null,default);
                await host.Store.Pairs.IgnoreAsync("pair","blocked",default,false);
                await RefreshPairs(runner,main);
            }
        }
        await Scenario("A1/A4 bell",_=>LiveBell(runner,main,host),false);
        await Scenario("A2 choices",s=>NoticeChoices(runner,main,host,s,id));
        await Scenario("A2 cursor",s=>NoticePages(runner,main,host,s,id,false));
        await Scenario("A2/A3 result",s=>NoticePages(runner,main,host,s,id,true));
        foreach(var action in new[]{ClientKey.NoticeRetry,ClientKey.NoticeIgnore,ClientKey.NoticeUnhide})
            await Scenario("A3 "+action,s=>Consent(runner,main,host,s,id,action));
        await Scenario("Mute item",s=>MuteItem(runner,main,host,s,id));
        await Scenario("A3 popup",s=>ChangedMenu(runner,main,host,s,id));
        await Scenario("A3 vanished",s=>Consent(runner,main,host,s,id,ClientKey.NoticeIgnore,vanish:true));
        await Scenario("A4 cancel",s=>Consent(runner,main,host,s,id,ClientKey.NoticeIgnore,cancel:true));
        await Scenario("A5 ignored",s=>IgnoredChanges(runner,main,host,s,id));
        await Scenario("A5/A6 manual",s=>Supersession(runner,main,host,s,id,false));
        await Scenario("A6 failure",s=>Supersession(runner,main,host,s,id,true));
        if(failures.Count!=0)throw new AggregateException(failures);
    }

    private static async Task NoticeSync(Instrumentation runner,Main main,TestHost fixture,string id)
    {
        const string marker="notice-signal", leaf="notice-transfer";
        var cloud=fixture.Accounts[id];
        string root=fixture.Definition(id).RemoteRoot, remote=root+"/"+leaf;
        byte[] payload=System.Text.Encoding.UTF8.GetBytes(leaf);
        cloud.User.Create(root+"/"+marker,payload);
        await fixture.Settle();
        var row=fixture.Store.Pairs.Find(id,PathNames.Key(marker))!;
        await fixture.Store.Base.RecordAsync(id,[new(row,RecordKind.Failed,row.Local,row.Remote,null,nameof(TextKey.FailLocalInUse),long.MaxValue)],default);
        foreach(bool? hidden in new bool?[]{null,false,true}) {
            await RefreshPairs(runner,main);
            var view=hidden==null?"closed":hidden.Value?"ignored":"current";
            var sheet=hidden==null?null:new Notices(main){hidden=hidden.Value,search=marker};
            if(sheet!=null)await OnScreen(runner,sheet.Show,"K1 "+view);
            try {
                if(sheet!=null)await UiWait.Rendered(runner,main,()=>Items(sheet).Count==(sheet.hidden?0:1),"K1 baseline "+view);
                Check.Require(await fixture.Store.Pairs.IgnoreAsync(id,marker,default),"K1 current marker");
                runner.RunOnMainSync(main.Snapshot.Refresh);
                cloud.User.Create(remote,payload);
                var watch=System.Diagnostics.Stopwatch.StartNew();
                await fixture.Settle();
                watch.Stop();
                var cursor=await fixture.Store.Observed.RemoteCursorAsync(id,default);
                var bytes=File.ReadAllBytes(Path.Combine(fixture.Parent,leaf));
                string line=$"K1 {view} SettleMs={watch.Elapsed.TotalMilliseconds} RepairCount={fixture.RepairCount(LogLine.InProgressOutcome)} cursor={cursor} bytes={Convert.ToHexString(bytes)}";
                fixture.Line(line);
                SharedStorage.Report(runner,line);
                Check.Require(bytes.SequenceEqual(payload) && cursor==cloud.Snapshot(root).Cursor,"K1 settled transfer "+view);
                if(sheet!=null)await UiWait.Rendered(runner,main,()=>sheet.hidden?Shows(Items(sheet),marker):Items(sheet).Count==0,"K1 repaint "+view);
            } finally { runner.RunOnMainSync(()=>sheet?.overlay.Dismiss()); }
            cloud.User.Delete(remote);
            await fixture.Settle();
            Check.Require(await fixture.Store.Pairs.IgnoreAsync(id,marker,default,false),"K1 restore marker");
        }
    }

    private static async Task RestoreIgnored(Instrumentation runner,Main main,Notices notices)
    {
        const string leaf="blocked";
        ShellNavigationTests.Pick(runner,()=>notices.overlay.FindViewById(Resource.Id.notice_bulk),Notices.T(ClientKey.NoticeIgnore));
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && !notices.working &&
            notices.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!.Contains(ClientText.Format(ClientKey.NoticeIgnored,1)) &&
            notices.overlay.FindViewById(Resource.Id.notice_bulk)!.Visibility==ViewStates.Gone,"bulk ignore reported the committed count");
        void Click(string text)=>Check.Require(Visible().OfType<TextView>().Last(v=>v.Text==text).PerformClick(),text);
        runner.RunOnMainSync(()=>notices.overlay.FindViewById(Resource.Id.notice_filter)!.PerformClick()); runner.WaitForIdleSync();
        runner.RunOnMainSync(()=>{
            var picker=Visible().OfType<AutoCompleteTextView>().Single(v=>v.Id==Resource.Id.choice_input);
            Check.Require(picker.Text==Notices.T(ClientKey.ActivityAllPairs) && picker.Adapter!.Count==main.Pairs.Count+1,
                "Default notice scope must include all pairs");
            // A filter chip selects through its checked change, so its PerformClick reports no click listener.
            var ignored=Visible().OfType<CompoundButton>().Last(v=>v.Text==Notices.T(ClientKey.IgnoredRows)); ignored.PerformClick();
            Check.Require(ignored.Checked,nameof(ClientKey.IgnoredRows)); Click(main.GetString(Resource.String.apply_filters));
        });
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && notices.hidden && Visible().OfType<TextView>().Any(v=>v.Text==leaf));
        runner.RunOnMainSync(()=>notices.overlay.FindViewById<ListView>(Resource.Id.notice_items)!.GetChildAt(0)!.FindViewById(Resource.Id.activity_menu)!.PerformClick());
        ChooseOpenAction(runner,ClientKey.NoticeUnhide);
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && notices.overlay.FindViewById<ListView>(Resource.Id.notice_items)!.ChildCount==0);
        var restored=ScreenHost.Value<Page<ItemInfo>>(await main.Host.Call(ScreenHost.Method(nameof(ItemList)),new NoticeFilter().Page("pair",false,null,null)));
        Check.Require(restored.Items.Single().Path==leaf,nameof(RestoreIgnored));
    }

    private static void LargeHomeFact(Main main)
    {
        var config=new global::Android.Content.Res.Configuration(main.Resources!.Configuration){FontScale=2f};
        using var context=new global::Android.Views.ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        var row=LayoutInflater.From(context)!.Inflate(Resource.Layout.home_fact,null)!;
        var label=row.FindViewById<TextView>(Resource.Id.home_fact_label)!; var value=row.FindViewById<TextView>(Resource.Id.home_fact_value)!;
        label.Text=main.GetString(Resource.String.editor_dropbox_folder); value.Text=main.Pairs.First().Definition.RemoteRoot;
        int width=(int)label.Paint!.MeasureText(label.Text!);
        row.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
        row.Layout(0,0,width,row.MeasuredHeight);
        Check.Require(label.Layout!.LineCount>0 && value.Width>=value.Paint!.MeasureText(value.Text!) && value.Right<=width,nameof(LargeHomeFact));
    }

    private static void Peers(Main main)
    {
        var nav = main.FindViewById<Google.Android.Material.BottomNavigation.BottomNavigationView>(Resource.Id.peer_navigation)!;
        Check.Require(nav.Menu.Size() == 4 && nav.SelectedItemId == Resource.Id.tab_home, nameof(Resource.Id.peer_navigation));
        Check.Require(!main.FindViewById(Resource.Id.add_pair_fab)!.IsShown, nameof(Resource.Id.tab_home));
        nav.SelectedItemId = Resource.Id.tab_pairs;
        Check.Require(main.FindViewById(Resource.Id.add_pair_fab)!.IsShown, nameof(Resource.Id.add_pair_fab));
        var bell = Bell(main).ActionView!;
        Check.Require(bell.IsShown && bell.FindViewById<TextView>(Resource.Id.notice_count)!.Text == "1", nameof(Notices));
        foreach (var peer in new[]{Resource.Id.tab_settings,Resource.Id.tab_activity,Resource.Id.tab_pairs}) {
            Check.Require(nav.FindViewById(peer)!.PerformClick() && nav.SelectedItemId == peer, nameof(nav.SelectedItemId));
            Check.Require(main.FindViewById(Resource.Id.add_pair_fab)!.IsShown == (peer == Resource.Id.tab_pairs), nameof(Resource.Id.add_pair_fab));
        }
    }

    private static async Task HomeHistory(Instrumentation runner, Main main, TestHost fixture)
    {
        const string other = "another", renamed = "renamed";
        Task Expect(string count, string newest) => UiWait.Rendered(runner, main, () =>
            main.Page.FindViewById(Resource.Id.home_uploads_row) is {} row &&
            ListRow.Trailing(row).GetChildAt(0) is TextView value && value.Text == count &&
            UiWait.Tree(main.Page).OfType<TextView>().FirstOrDefault(v => v.Id == Resource.Id.activity_pair)?.Text == newest,
            $"Home uploads {count}, newest pair {newest}");
        var original = fixture.Definition("pair").Name;
        await Expect("1", original);
        await fixture.Add(other, "/Another");
        try {
            await fixture.Store.Pairs.SetPausedAsync([other], true, default);
            ShellNavigationTests.SeedRun(fixture, other);
            await RefreshPairs(runner, main);
            await Expect("2", other);
            await fixture.Store.Pairs.SetNameAsync(other, renamed, default);
            await RefreshPairs(runner, main);
            await Expect("2", renamed);
            ShellNavigationTests.Pick(runner, () => main.Page.FindViewById(Resource.Id.home_pair_picker), renamed);
            await Expect("1", renamed);
        } finally {
            await fixture.Store.Pairs.RemoveAsync(other, default);
            fixture.Accounts.Remove(other);
            await RefreshPairs(runner, main);
        }
        await Expect("1", original);
        runner.RunOnMainSync(() => Check.Require(main.Page.FindViewById(Resource.Id.home_pair_picker)!.TooltipText ==
            ClientText.Get(ClientKey.TrayAllPairs), "Removing the selected pair restores all pairs"));
    }
    private static async Task AllPairsActivity(Instrumentation runner,Main main,TestHost fixture)
    {
        const string first="pair", second="second", leaf="activity-second.txt";
        await fixture.Call(ScreenHost.Method(CommandKeys.Pause),new SetPaused(false,first));
        await fixture.Settle();
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count(p=>p.CurrentLog!=null)==2);
        await NoticeSync(runner,main,fixture,second);
        await fixture.Call(ScreenHost.Method(CommandKeys.Pause),new SetPaused(true,first));
        await UiWait.Rendered(runner,main,()=>main.Pairs.Any(p=>p.Definition.Id==first && p.CurrentLog==null));
        var logId = ResourceNames.NewId();
        var names = SeedActivity(fixture, first, logId: logId);
        await fixture.Call(ScreenHost.Method(CommandKeys.Pause),new SetPaused(false,first));
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count(p=>p.CurrentLog!=null)==2);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        ActivityRows? Rows()=>UiWait.Tree(main.Page).OfType<ListView>().Select(list=>list.Adapter)
            .OfType<HeaderViewListAdapter>().Select(adapter=>adapter.WrappedAdapter).OfType<ActivityRows>().FirstOrDefault();
        ActivityRows? initial=null;
        await UiWait.Rendered(runner,main,()=> (initial=Rows()) is { Count: >0 } && initial.Count==names.Length-1 && initial[0].Line.Log == logId &&
            initial[0].Line.Event.Path==names[0] && initial[initial.Count-1].Line.Event.Path==names[^2] && !List().IsLayoutRequested && List().ChildCount>0);
        ListView List() => UiWait.Tree(main.Page).OfType<ListView>().Single(v => v.Adapter is HeaderViewListAdapter { WrappedAdapter: ActivityRows });
        bool Unreadable() => UiWait.Tree(main.Page).OfType<TextView>().Any(v => v.IsShown && v.Text == ClientText.Get(ClientKey.ActivityUnreadable));
        runner.SetInTouchMode(false);
        runner.RunOnMainSync(() => {
            var list = List();
            Check.Require(list.RequestFocus(), nameof(View.RequestFocus));
            list.SetSelectionFromTop(names.Length - 2, 0);
        });
        await UiWait.Rendered(runner, main, () => List().FirstVisiblePosition > 0 && !List().CanScrollVertically(1));
        // Temporarily shorten only the synthetic, closed seed log to fail an overlapping Older read.
        var path = new LogFiles().Resolve(fixture.Disk.State, first, logId)!;
        var seed = File.ReadAllBytes(path);
        try {
            File.WriteAllBytes(path, Array.Empty<byte>());
            runner.RunOnMainSync(() => {
                using var key = new KeyEvent(KeyEventActions.Down, Keycode.DpadDown);
                Check.Require(List().DispatchKeyEvent(key), "Older edge not handled");
            });
            await UiWait.Rendered(runner, main, Unreadable, "failed movement offers retry");
            runner.RunOnMainSync(() => Check.Require(initial![0].Line.Event.Path == names[0], "failed movement shifted the list"));
        } finally { File.WriteAllBytes(path, seed); runner.SetInTouchMode(true); }
        // Append only after the initial snapshot was painted. A reopened view must not satisfy the test.
        fixture.Accounts[second].User.Create(fixture.Definition(second).RemoteRoot+"/"+leaf,[1]);
        await UiWait.Rendered(runner,main,()=>ReferenceEquals(initial,Rows()) &&
            Enumerable.Range(0,initial!.Count).Any(i=>initial[i].Line.Pair==second && initial[i].Line.Event.Path==leaf));
        runner.RunOnMainSync(() => Check.Require(!Unreadable(), "A stale movement retry survived a newer live page"));
        // Renaming a followed pair while Activity is open relabels its rows and the follow banner in the same view.
        const string renamed="renamed pair";
        await fixture.Call("pair.update",new PairUpdate(second,Name:renamed));
        await UiWait.Rendered(runner,main,()=>ReferenceEquals(initial,Rows()) &&
            Enumerable.Range(0,initial!.Count).Where(i=>initial[i].Line.Pair==second).All(i=>initial[i].PairName==renamed) &&
            UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.IsShown && v.Text!=renamed && v.Text?.Contains(renamed)==true),"renamed pair");
    }
    internal static async Task Overlay(Instrumentation runner, TestHost fixture)
    {
        using var intent = new Intent(runner.TargetContext, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main = (Main)runner.StartActivitySync(intent)!;
        try
        {
            var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var root = main.Window!.DecorView;
            void Layout(object? sender, EventArgs args)
            {
                if (main.Pairs.Any(p => p.Notices > 0)) rendered.TrySetResult();
            }
            runner.RunOnMainSync(() => { root.ViewTreeObserver!.GlobalLayout += Layout; Layout(null, EventArgs.Empty); });
            try { await StageLimit.Run("Main shows the seeded notice", token => rendered.Task.WaitAsync(token)); }
            finally { runner.RunOnMainSync(() => root.ViewTreeObserver!.GlobalLayout -= Layout); }
            // A fresh Main may also have its own first-run setup dialog in front of the toolbar.
            runner.RunOnMainSync(() => {
                var setup = WindowInspector.GlobalWindowViews.Select(v => v.FindViewById<Button>(global::Android.Resource.Id.Button2)).LastOrDefault(b => b?.IsShown == true);
                setup?.PerformClick();
            });
            runner.WaitForIdleSync();
            await HomeHistory(runner, main, fixture);
            runner.RunOnMainSync(() => Peers(main));
            await LiveNotices(runner,main,fixture);
            var notices = new Notices(main);
            await OnScreen(runner,notices.Show,"notice overlay loaded");
            runner.RunOnMainSync(() => {
                Check.Require(notices.overlay.IsShowing && notices.filter.Reasons.Single().Count == 1, nameof(Notices));
                LargeHomeFact(main);
            });
            await RestoreIgnored(runner,main,notices); runner.RunOnMainSync(notices.overlay.Dismiss);
            await FolderPickerTests.Account(runner, main);
            await ExportScreenTests.Cancel(runner,main);
            await FolderSettingsTests.Editor(runner,main,fixture);
            await ShellNavigationTests.Run(runner,main);
            var cards=(Main)runner.StartActivitySync(intent)!;
            try { await PairCardTests.Run(runner,cards,fixture); await HealthScreenTests.Run(runner,fixture); await AllPairsActivity(runner,cards,fixture); } finally { runner.RunOnMainSync(cards.Finish); }
        }
        finally { runner.RunOnMainSync(main.Finish); }
    }
}
