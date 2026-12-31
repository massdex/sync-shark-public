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
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([id], true, token));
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
        var path=await StageLimit.Run("the archive of the logs is built", token => DiagnosticArchive.Build(root,cache,DiagnosticsProvider.ExportDirectory(context,cache),nameof(Archive),nameof(HealthChecks),token));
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
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([id], true, token));
        await RecordNotice(host, id, "blocked");
        ShellNavigationTests.SeedRun(host,id);
    }

    internal static Task RecordNotice(TestHost host, string id, string leaf, TextKey reason = TextKey.FailLocalInUse) =>
        RecordNotices(host,id,[leaf],reason);

    private static async Task RecordNotices(TestHost host,string id,string[] paths,TextKey reason)
    {
        var facts = new LocalFacts(false, 1, 1, 1);
        await StageLimit.Run("the store takes the phone's rows", token => host.Store.Observed.ApplyLocalAsync(id,paths.Select(path=>new LocalSeen(path,facts)).ToArray(),null,token));
        await StageLimit.Run("the store takes the record", token => host.Store.Base.RecordAsync(id,paths.Select(path=>new Recorded(host.Store.Pairs.Find(id,PathNames.Key(path))!,
            RecordKind.Failed,facts,null,null,reason.ToString(),long.MaxValue)).ToArray(),token));
    }

    internal static async Task OnScreen(Instrumentation runner,Func<Task> action,string step)
    {
        Task pending = null!;
        runner.RunOnMainSync(()=>pending=action());
        await StageLimit.Run(step,token=>pending.WaitAsync(token));
    }

    private static ListView Items(Notices sheet) => sheet.overlay.FindViewById<ListView>(Resource.Id.notice_items)!;
    private static string Feedback(Notices sheet) => sheet.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!;
    private static View Bulk(Notices sheet) => sheet.overlay.FindViewById(Resource.Id.notice_bulk)!;
    private static string CountLabel(Main main,int count) => string.Format(main.GetString(Resource.String.bulk_menu),count);
    internal static IEnumerable<View> Visible() => WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).Where(v=>v.IsShown);
    internal static Button[] SheetActionButtons() => Visible().OfType<Button>().Where(b=>((View)b.Parent!).Id==Resource.Id.sheet_actions).ToArray();
    /// <summary>What stands in place of the rows when there is none.</summary>
    private static bool Nothing(Notices sheet,ClientKey text) => Items(sheet).Visibility==ViewStates.Gone && Shows(sheet.overlay.FindViewById(Resource.Id.notice_empty)!,Notices.T(text));
    private static string SetLabel(ClientKey action,int count) => action==ClientKey.NoticeIgnore && count==1 ? Notices.T(ClientKey.IgnoreOneNotice) : ClientText.Format(action switch {
        ClientKey.Retry=>ClientKey.NoticeRetryAll, ClientKey.NoticeIgnore=>ClientKey.NoticeIgnoreAll, _=>ClientKey.NoticeUnhideAll },count);
    private static View Choice(ClientKey name) => Visible().Single(v=>v.Id==Resource.Id.choice_box && v.FindViewById<TextView>(Resource.Id.choice_label)!.Text==Notices.T(name));
    private static string Chosen(ClientKey name) => Choice(name).FindViewById<TextView>(Resource.Id.choice_input)!.Text!;
    private static bool Shows(View list,string text) => UiWait.Tree(list).OfType<TextView>().Any(v=>v.IsShown && v.Text==text);
    private static IMenuItem Bell(Main main) => main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.Menu!.FindItem(Resource.Id.notices_action)!;

    internal static async Task RefreshPairs(Instrumentation runner,Main main)
    {
        IReadOnlyList<PairInfo>? before=null;
        runner.RunOnMainSync(()=>{
            before=main.Snapshot.Items;
            SyncService.Status.Refresh();
        });
        await UiWait.Rendered(runner,main,()=>main.Snapshot.Items!=null && !ReferenceEquals(before,main.Snapshot.Items));
    }

    private static async Task LiveBell(Instrumentation runner,Main main,TestHost host)
    {
        const string id="pair", leaf="blocked";
        TextView Badge()=>Bell(main).ActionView!.FindViewById<TextView>(Resource.Id.notice_count)!;
        Task Change(bool hide)=>host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,leaf,hide));
        async Task Warning(string? error) {
            await StageLimit.Run("the store takes the pair's error", token => host.Store.Pairs.SetPairErrorAsync(id,error,token));
            await RefreshPairs(runner,main);
        }
        foreach(bool options in new[]{false,true}) {
            runner.RunOnMainSync(()=>Check.Require(options?main.OnOptionsItemSelected(Bell(main)):Bell(main).ActionView!.PerformClick(),nameof(LiveBell)));
            ListView list=null!;
            await UiWait.Rendered(runner,main,()=>Badge().Text=="1" && (list=Visible().OfType<ListView>().LastOrDefault(v=>v.Id==Resource.Id.notice_items)!)!=null &&
                Shows(list,leaf) && list.RootView!.FindViewById(Resource.Id.notice_filter)!.Enabled,"A1 seeded notice");
            View root=null!;
            runner.RunOnMainSync(()=>root=list.RootView!);
            try {
                if (!options) {
                    await Change(true);
                    await UiWait.Rendered(runner,main,()=>Badge().Visibility==ViewStates.Gone && !list.IsShown && list.Count==0 &&
                        Shows(root,Notices.T(ClientKey.EmptyNotices)) && !root.FindViewById(Resource.Id.notice_bulk)!.IsShown,"A1 zero badge and empty open sheet");
                    await Change(false);
                    await UiWait.Rendered(runner,main,()=>Badge().Text=="1" && Shows(list,leaf),"A4 second live badge and row");
                }
                await Warning(nameof(TextKey.FailRootChanged));
                await UiWait.Rendered(runner,main,()=>Badge().Text=="2" && list.Count==2 && Shows(list,Notices.T(ClientKey.Notices)) &&
                    main.CurrentNotices!.filter.Reasons.Sum(r=>r.Count)==2 && Bulk(main.CurrentNotices) is {IsShown:true} bulk && bulk.ContentDescription==CountLabel(main,1),
                    "A1 pair warning counts, and the set actions leave it out");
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
        sheet.filter.ChoosePart(WindowsNames.EndsWithDot);
        await OnScreen(runner,sheet.Show,"A2 selected filter");
        var list=Items(sheet);
        await UiWait.Rendered(runner,main,()=>Shows(list,leaf) && list.Count==1 && sheet.filter.Characters.Count==2);
        var before=sheet.filter.Reasons;
        await StageLimit.Run("the store takes the name", token => host.Store.Pairs.SetNameAsync(id,"renamed",token));
        await StageLimit.Run("the store takes the ignored notice", token => host.Store.Pairs.IgnoreAsync("pair","blocked",token));
        await RefreshPairs(runner,main);
        runner.RunOnMainSync(()=>Check.Require(sheet.live==null && ReferenceEquals(before,sheet.filter.Reasons) &&
            sheet.overlay.FindViewById(Resource.Id.notice_filter) is {} funnel && funnel.TooltipText==funnel.ContentDescription &&
            funnel.ContentDescription==string.Join(main.GetString(Resource.String.row_separator),new[]{main.GetString(Resource.String.filters_active),id,Notices.T(ClientKey.NoticeShowCurrent)}),"A2 out of scope and name-only change"));
        await StageLimit.Run("the store takes the ignored notice", token => host.Store.Pairs.IgnoreAsync(id,leaf,token));
        await RefreshPairs(runner,main);
        await UiWait.Rendered(runner,main,()=>list.Count==0 && !Bulk(sheet).IsShown && sheet.filter.Scope is [{Count:0}] &&
            sheet.filter.Part==WindowsNames.EndsWithDot && sheet.filter.Reason==nameof(TextKey.FailNameForbidden) && sheet.search=="match" && sheet.Id==id,
            "A2 selected zero-count character survives");
        runner.RunOnMainSync(()=>sheet.overlay.FindViewById(Resource.Id.notice_filter)!.PerformClick());
        await UiWait.Rendered(runner,main,()=>Visible().Count(v=>v.Id==Resource.Id.choice_box)==4 && Chosen(ClientKey.NoticeCharacter)==NoticeFilter.PartLabel(sheet.filter.Scope.Single()) &&
            UiWait.Tree(Choice(ClientKey.NoticeReason)).OfType<CheckedTextView>().First().Text==ClientText.Format(ClientKey.NoticeChoice,main.GetString(Resource.String.all_choices),1),"A2 filter totals");
        runner.RunOnMainSync(()=>Visible().OfType<Button>().Last(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick());
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && list.Count==0);
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,leaf,false,nameof(TextKey.FailNameForbidden)));
        await UiWait.Rendered(runner,main,()=>Shows(list,leaf) && list.Count==1 && Bulk(sheet).ContentDescription==CountLabel(main,1) && Bulk(sheet).IsShown);
    }

    private static void Prompt(Instrumentation runner,Main main,Notices sheet,ClientKey action,int count)
    {
        ShellNavigationTests.Pick(runner,()=>Bulk(sheet),SetLabel(action,count));
        var asked=action!=ClientKey.NoticeIgnore ? string.Format(main.GetString(Resource.String.bulk_actions),count) : count==1 ? Notices.T(ClientKey.IgnoreOneQuestionHint) : ClientText.Format(ClientKey.IgnoreQuestionHint,count);
        runner.RunOnMainSync(()=>Check.Require(Visible().OfType<TextView>().Any(v=>v.Id==global::Android.Resource.Id.Message && v.Text==asked),"A3 prompt count"));
    }

    private static async Task MuteItem(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string leaf="example.txt", message="Connection lost";
        await RecordNotice(host,id,leaf);
        var row=host.Store.Pairs.Find(id,PathNames.Key(leaf))!;
        await StageLimit.Run("the store takes the record", token => host.Store.Base.RecordAsync(id,[new(row,RecordKind.Failed,row.Local,null,null,nameof(TextKey.DownloadIncomplete)+"\t"+message,long.MaxValue)],token));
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
        runner.RunOnMainSync(()=>{
            string[] buttons=SheetActionButtons().Select(b=>b.Text!).ToArray();
            Check.Require(buttons.SequenceEqual([Notices.T(ClientKey.NoticeIgnore)+"\n"+Notices.T(ClientKey.IgnoreHint),Notices.T(ClientKey.Retry)]),"The opened notice offers "+string.Join(", ",buttons));
            Check.Require(Visible().Last(v=>v.Id==Resource.Id.sheet_close).PerformClick(),nameof(Resource.Id.sheet_close));
        });
        // Hiding a folder is said in its own words, with the same Undo.
        runner.RunOnMainSync(()=>new Screens.NoticeActions(main,sheet).Start([new(sheet.pair,new(leaf,Actions:[NoticeOffer.Mute],IsFolder:true))],false,NoticeAction.MuteFolder));
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && list.Count==0 && Visible().OfType<TextView>().Any(v=>v.Text==ClientText.Format(ClientKey.MutedFolderNow,leaf)));
        runner.RunOnMainSync(()=>Check.Require(Visible().OfType<Button>().Last(b=>b.Text==Notices.T(ClientKey.Undo)).PerformClick(),"Undo of a hidden folder"));
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && Shows(list,leaf),"Undo brings the folder's notice back");
        // Undo takes the choice back; without it the file stays on the list of ignored notices.
        foreach(bool undo in new[]{true,false}) {
            ShellNavigationTests.Pick(runner,()=>list.GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),Notices.T(ClientKey.NoticeMuteFile));
            await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && list.Count==0 && Visible().OfType<TextView>().Any(v=>v.Text==ClientText.Format(ClientKey.MutedNow,leaf)));
            if(!undo) break;
            runner.RunOnMainSync(()=>Check.Require(Visible().OfType<Button>().Last(b=>b.Text==Notices.T(ClientKey.Undo)).PerformClick(),nameof(ClientKey.Undo)));
            await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && Shows(list,leaf),"Undo brings the notice back");
        }
        await OnScreen(runner,async ()=>{sheet.hidden=true;await sheet.Load();},"Ignored after mute");
        await UiWait.Rendered(runner,main,()=>Shows(list,"Always ignored") && Shows(list,leaf));
        ShellNavigationTests.Pick(runner,()=>list.GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),Notices.T(ClientKey.NoticeUnhide));
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && list.Count==0);
    }

    private static async Task ChangedMenu(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string b="extra";
        await RecordNotice(host,id,b,TextKey.FailLocalNoSpace);
        await StageLimit.Run("the store takes the ignored notice", token => host.Store.Pairs.IgnoreAsync(id,b,token));
        await RefreshPairs(runner,main);
        await OnScreen(runner,sheet.Show,"A3 one-group menu");
        await UiWait.Rendered(runner,main,()=>Bulk(sheet).IsShown && Bulk(sheet).IsLaidOut);
        runner.RunOnMainSync(()=>Bulk(sheet).PerformClick());
        await UiWait.Rendered(runner,main,()=>Visible().OfType<TextView>().Any(t=>t.Text==Notices.T(ClientKey.NoticeExclude)));
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,b,false));
        await UiWait.Rendered(runner,main,()=>Items(sheet).Count==2 && Bulk(sheet).ContentDescription==CountLabel(main,2),"A3 changed menu before tap");
        ShellNavigationTests.Press(runner,Notices.T(ClientKey.NoticeExclude));
        await UiWait.Rendered(runner,main,()=>!sheet.working && Question() is {} text && text.Contains(host.Definition("pair").Name) && !text.Contains(host.Definition(id).Name),
            "A3 the question covers only the notices the menu was opened for");
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button2));
        Check.Require(host.Definition(id).Rules.Exclusions.Count==0 && host.Definition("pair").Rules.Exclusions.Count==0,"A3 unexpected exclusion");
    }

    internal static string? Question() => Visible().OfType<TextView>().LastOrDefault(v=>v.Id==global::Android.Resource.Id.Message)?.Text;

    /// <summary>Exclude for two reasons of two pairs: one question names both pairs, one yes saves both, Cancel saves none, and a notice that changed after the question is refused. When all are gone before the question, the sheet says that they changed.</summary>
    private static async Task SeveralPairs(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string tail="tail", first="several-a", second="several-b", third="several-c", fourth="several-d";
        await host.Add(tail,"/Tail");
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([tail],true,token));
        string[] Excluded(string pair)=>host.Definition(pair).Rules.Exclusions.Select(e=>e.Path).ToArray();
        async Task Seed(string one,string other) {
            await RecordNotice(host,id,one,TextKey.FailLocalInUse);
            await RecordNotice(host,tail,other,TextKey.FailLocalNoSpace);
            await RefreshPairs(runner,main);
        }
        async Task Ask() {
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Items(sheet).Count==2 && Bulk(sheet).IsShown && Bulk(sheet).IsLaidOut,"two notices of two pairs");
            ShellNavigationTests.Pick(runner,()=>Bulk(sheet),Notices.T(ClientKey.NoticeExclude));
            var line=ClientText.Format(ClientKey.NoticePreviewLine,1,Notices.T(ClientKey.FolderKeepBoth));
            await UiWait.Rendered(runner,main,()=>!sheet.working && Question() is {} text && text.Split(System.Environment.NewLine) is {Length:4} lines &&
                lines.Contains(host.Definition(id).Name) && lines.Contains(host.Definition(tail).Name) && lines.Count(l=>l==line)==2,"one question lists both pairs");
        }
        async Task Yes(string result) {
            runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Items(sheet).Count==0 && Feedback(sheet).Contains(result),result);
        }
        await Seed(first,second);
        sheet.search="several-";
        await OnScreen(runner,sheet.Show,"notices of two pairs");
        await Ask();
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button2));
        await UiWait.Rendered(runner,main,()=>Question()==null,"question closed");
        Check.Require(Excluded(id).Length==0 && Excluded(tail).Length==0,"Cancel saved an exclusion");
        await Ask();
        await Yes(ClientText.Format(ClientKey.NoticeStateDone,2));
        Check.Require(Excluded(id).SequenceEqual([first]) && Excluded(tail).SequenceEqual([second]),"One yes did not save both pairs");
        // Only a count that was shown as gone makes the sheet read the next notices.
        await UiWait.Rendered(runner,main,()=>main.Pairs.Where(p=>p.Definition.Id!="pair").All(p=>p.Notices==0));
        await Seed(third,fourth);
        await Ask();
        NoticeRows.Target[] gone=[]; runner.RunOnMainSync(()=>gone=sheet.scope);
        await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(tail,fourth,true));
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && Items(sheet).Count==1,"a notice left while the question was open");
        await Yes(ClientText.Format(ClientKey.NoticeGroupFailed,1,2,Notices.T(ClientKey.NoticeChanged)));
        Check.Require(Excluded(id).Order().SequenceEqual([first,third]) && Excluded(tail).SequenceEqual([second]),"A notice that changed after the question was saved, or the other one was not");
        runner.RunOnMainSync(()=>new Screens.NoticeActions(main,sheet).Start(gone,true,NoticeAction.Exclude));
        await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Feedback(sheet)==Notices.T(ClientKey.NoticeChanged),"every notice was gone before the question");
    }

    // The sheet with one notice of the pair and one of a second, paused pair, which is added for it.
    private static async Task ShowTwo(Instrumentation runner,Main main,TestHost host,Notices sheet,(string Pair,string Leaf) one,(string Pair,string Leaf) added,string search)
    {
        await host.Add(added.Pair,"/Tail");
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([added.Pair],true,token));
        await RecordNotice(host,one.Pair,one.Leaf);
        await RecordNotice(host,added.Pair,added.Leaf);
        await RefreshPairs(runner,main);
        sheet.search=search;
        await OnScreen(runner,sheet.Show,"notices of two pairs");
    }

    /// <summary>One of two pairs cannot be read, at once or only after its summary: the notices of the other pair show with the reason and Retry, and no action
    /// for all is offered. Retry, or the next change of a pair, reads both again.</summary>
    private static async Task UnreadPair(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string tail="tail", leaf="unread-a", other="unread-b", later="unread-c"; var reason=global::SyncShark.Core.Contracts.Text.Get(TextKey.PairChangedDuringRequest);
        await ShowTwo(runner,main,host,sheet,(id,leaf),(tail,other),"unread-");
        View Retry()=>sheet.overlay.FindViewById(Resource.Id.notice_retry_read)!;
        Task Whole(int count,string step)=>UiWait.Rendered(runner,main,()=>sheet.RowsReady && Items(sheet).Count==count && Bulk(sheet).IsShown && !Retry().IsShown && Feedback(sheet).Length==0,step);
        await Whole(2,"both pairs are read");
        foreach(var summarized in new[]{false,true}) {
            await OnScreen(runner,()=>sheet.Load(host:new ScreenHost(main.Token,(method,input,token,progress)=>
                input is ItemList {Pair:tail} list && (!summarized || list.GroupBy==null) ? Task.FromResult(new ApiResult(ApiResult.Stale,Refusal:TextKey.PairChangedDuringRequest))
                    : host.ServiceEndpoint.Api.Call(method,input,token,progress))),"a read that one pair refuses");
            await UiWait.Rendered(runner,main,()=>sheet.RowsReady && Items(sheet).Count==1 && Shows(Items(sheet),leaf) && Retry().IsShown && Feedback(sheet)==reason,"the notice of the other pair with the reason");
            runner.RunOnMainSync(()=>Check.Require(sheet.scope.Length==0 && !Bulk(sheet).IsShown,"An action for all is offered while a pair cannot be read"));
            if(!summarized) {
                runner.RunOnMainSync(()=>Retry().PerformClick());
                await Whole(2,"Retry reads both pairs");
            } else {
                await RecordNotice(host,id,later);
                await RefreshPairs(runner,main);
                await Whole(3,"the next change of a pair reads both pairs");
            }
        }
    }

    /// <summary>The folders of one of two pairs change between the question and the yes: that pair stores nothing, the sheet says why and reads its rows again, and a new yes is for the new folders.</summary>
    private static async Task ChangedFolders(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string tail="tail", leaf="folders-a", other="folders-b"; var changed=global::SyncShark.Core.Contracts.Text.Get(TextKey.PairChangedDuringRequest);
        await ShowTwo(runner,main,host,sheet,(id,leaf),(tail,other),"folders-");
        async Task Ask(int count) {
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Items(sheet).Count==count && Bulk(sheet).IsShown && Bulk(sheet).IsLaidOut,"the notices are listed");
            ShellNavigationTests.Pick(runner,()=>Bulk(sheet),Notices.T(ClientKey.NoticeExclude));
            await UiWait.Rendered(runner,main,()=>!sheet.working && Question()!=null,"the question");
        }
        string[] Excluded(string pair)=>host.Definition(pair).Rules.Exclusions.Select(e=>e.Path).ToArray();
        await Ask(2);
        // Both pairs change, so whichever is saved first is refused.
        foreach(var pair in new[]{id,tail}) {
            var saved=host.Definition(pair);
            await StageLimit.Run("the store takes the folders", token => host.Store.Pairs.AcceptRootsAsync(saved,saved.Roots! with { RemoteRootId="id:other-"+pair },null,token));
        }
        await RefreshPairs(runner,main);
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Items(sheet).Count==2 && Feedback(sheet)==changed,"the changed pair is named");
        Check.Require(Excluded(id).Length==0 && Excluded(tail).Length==0,"A yes acted on other folders than the question was asked for");
        await Ask(2);
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Items(sheet).Count==0,"the rows that were read again can be saved");
        Check.Require(Excluded(id).SequenceEqual([leaf]) && Excluded(tail).SequenceEqual([other]),"The new yes was not saved");
    }

    /// <summary>Each Save of a folder state names the folders of the clicked row in its preview and in its confirmation, and a refusal of either says that the pair changed.
    /// None asks for first-sync choices or sends them. Sync Again is for a folder kept on one side that has a copy on the other side again: its question says once what happens to the files and where a replaced version is.</summary>
    private static async Task NamedFolders(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string leaf="named"; var changed=global::SyncShark.Core.Contracts.Text.Get(TextKey.PairChangedDuringRequest);
        await RecordNotice(host,id,leaf);
        await RefreshPairs(runner,main);
        sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        await OnScreen(runner,sheet.Show,"a row to save");
        var real=main.Host; var sent=new List<SetExclusion>(); bool early=false; var clicked=sheet.pair.Definition.Roots! with { RemoteRootId="id:clicked" };
        var pair=sheet.pair with { Definition=sheet.pair.Definition with { Roots=clicked } };
        string[] effects=[ClientText.Get(ClientKey.KeepEverythingEffect),ClientText.Get(ClientKey.FirstSyncNewestEffect),ClientText.Format(ClientKey.BinRecovery,DeviceWords.Device)];
        try {
            runner.RunOnMainSync(()=>Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                if(input is not SetExclusion save) return real.Request(method,input,progress);
                sent.Add(save);
                return Task.FromResult(early || !save.Preview ? new ApiResult(ApiResult.Refused,Refusal:TextKey.PairChangedDuringRequest) : new ApiResult(ApiResult.Ok,new Page<FolderStateOutcome>([save.Rows[0].State==FolderStateChange.Synced
                    ? new(leaf,FolderStateChange.DropboxOnly,FolderStateChange.NotSynced,true,FolderStateChange.Synced,FolderStateOutcome.CopyToPc,null,null,FolderStateOutcome.NotKnown,[],[])
                    : new(leaf,FolderStateChange.Synced,FolderStateChange.Synced,false,save.Rows[0].State!,FolderStateOutcome.None,null,null,FolderStateOutcome.NotKnown,[],[])],null)));
            })));
            foreach(var action in new[]{NoticeAction.Exclude,NoticeAction.KeepNotSynced,NoticeAction.KeepDropboxOnly,NoticeAction.SyncAgain}) foreach(var refused in new[]{true,false}) {
                await OnScreen(runner,()=>sheet.Load(),"the sheet without a result"); sent.Clear(); early=refused;
                runner.RunOnMainSync(()=>new Screens.NoticeActions(main,sheet).Start([new(pair,new(leaf,nameof(TextKey.FailLocalInUse),Actions:[action.Word]))],false,action));
                if(!refused) {
                    await UiWait.Rendered(runner,main,()=>!sheet.working && Question()!=null,"question of "+action.Word);
                    runner.RunOnMainSync(()=>{
                        var asked=Question()!; int says=action==NoticeAction.SyncAgain ? 1 : 0;
                        Check.Require(effects.All(line=>asked.Split(line).Length-1==says),"The question of "+action.Word+" does not say what happens to the files "+says+" times: "+asked);
                        ClickDialog(global::Android.Resource.Id.Button1);
                    });
                }
                await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Feedback(sheet)==changed,"refusal of "+action.Word);
                Check.Require(sent.Select(s=>s.Preview).SequenceEqual(new[]{true,false}.Take(refused ? 1 : 2)) && sent.All(s=>s.ExpectedRoots==clicked && s.Rows.Single().State==action.State),action.Word+" does not name the folders of the click");
                Check.Require(sent.All(s=>s.Rows.Single() is {Differs:null,OneSide:null}),action.Word+" sends first-sync choices");
            }
        } finally { runner.RunOnMainSync(()=>Reach(main,real)); }
    }

    private static async Task Consent(Instrumentation runner,Main main,TestHost host,Notices sheet,string id,ClientKey action,bool vanish=false,bool cancel=false)
    {
        const string a="batch-a", b="batch-b";
        bool restore=action==ClientKey.NoticeUnhide, retry=action==ClientKey.Retry;
        // Retry needs a pair that is not paused. A change in the store alone starts no sync of it; the press does.
        if(retry)await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([id],false,token));
        await RecordNotice(host,id,a);
        await RecordNotice(host,id,b,TextKey.FailLocalNoSpace);
        await StageLimit.Run("the store takes the ignored notice", token => host.Store.Pairs.IgnoreAsync(id,restore?a:b,token));
        await RefreshPairs(runner,main);
        sheet.search="batch";
        sheet.hidden=restore;
        await OnScreen(runner,sheet.Show,"A3 initial scope");
        var list=Items(sheet);
        await UiWait.Rendered(runner,main,()=>list.Count==1 && Shows(list,a));
        Prompt(runner,main,sheet,action,1);
        Task Change(string path,bool hide)=>host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,path,hide));
        bool answered=false; FakeDropbox? account=null;
        // Without its account the started sync waits before it reads a row, so the rows stay as the press left them.
        if(retry)host.Accounts.Remove(id,out account);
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
            var result=!retry && !restore && !vanish ? Notices.T(ClientKey.OneNoticeIgnored) :
                ClientText.Format(retry?ClientKey.NoticeRetryQueued:restore?ClientKey.NoticeRestored:ClientKey.NoticeIgnored,vanish?0:1);
            runner.RunOnMainSync(()=>Check.Require(cancel?string.IsNullOrEmpty(Feedback(sheet)):Feedback(sheet)==result,"A3 acknowledged total"));
        } finally {
            if(retry) {
                await host.Call(ScreenHost.Method(CommandKeys.Pause),new SetPaused(true,id));
                host.Accounts[id]=account!;
            }
            if(!answered)runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button2));
        }
    }

    private static async Task NoticePages(Instrumentation runner,Main main,TestHost host,Notices sheet,string id,bool bulk)
    {
        const string tail="tail", last="page-last", first="page-first";
        var paths=Enumerable.Range(0,ScreenHost.PageSize+1).Select(i=>$"page-{i}").ToArray();
        await RecordNotices(host,id,paths,TextKey.FailLocalInUse);
        await host.Add(tail,"/Tail");
        await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([tail],true,token));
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
        await StageLimit.Run("the store removes the pair", token => host.Store.Pairs.RemoveAsync(tail,token));
        host.Accounts.Remove(tail);
        await RefreshPairs(runner,main);
        await UiWait.Rendered(runner,main,()=>list.Count==0 && !next.IsShown && Nothing(sheet,ClientKey.NoticesNoMatch),"A2 cursor owner removed");
    }

    private static async Task NoticeTotals(Instrumentation runner,Main main,TestHost host,Notices sheet,string tail,string last,int total)
    {
        await UiWait.Rendered(runner,main,()=>Bulk(sheet).IsShown && Bulk(sheet).IsLaidOut && Bulk(sheet).ContentDescription==CountLabel(main,total));
        var logged=UpdateCheckTests.Results(nameof(ClientKey.NoticeIgnored));
        Prompt(runner,main,sheet,ClientKey.NoticeIgnore,total);
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        string result=ClientText.Format(ClientKey.NoticeIgnored,total);
        await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Feedback(sheet).Contains(result) &&
            Nothing(sheet,ClientKey.NoticesNoMatch) && Items(sheet).Count==0,"A3 continuation across two owners");
        // The first pair has one notice more than a page holds, the second one has two: a start, three pages and one summary. Would notice a page without its line, and a line that is written twice.
        long[] pages=[ScreenHost.PageSize,1,2]; var lines=logged();
        Check.Require(lines.Length==pages.Length+2 && lines[..^1].All(line=>line.StartsWith(LogLine.InProgressOutcome+"|",StringComparison.Ordinal)) &&
            pages.Zip(lines[1..^1]).All(page=>page.Second.Contains($"\"{NoticeActionResult.Done}\":{page.First}}}",StringComparison.Ordinal)) && lines[^1].StartsWith(LogLine.EndedOutcome+"|"+LogLine.OperationCounts(total,0,0,0),StringComparison.Ordinal),
            "The log of the app does not hold a start, each page and one summary: "+string.Join(", ",lines));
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
        using var intent=new Intent(runner.TargetContext!,typeof(HealthActivity)).AddFlags(ActivityFlags.NewTask)!;
        var cover=UiWait.Start<HealthActivity>(runner,intent);
        try {
            await UiWait.Rendered(runner,cover,()=>!main.Lifecycle.CurrentState!.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Started!) && cover.Pairs.Count==2);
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
        // An action that fails says the general words, and the exact reason is in the log once.
        const string raw="raw action text"; var logged=UpdateCheckTests.Results(nameof(Screens.NoticeActions));
        await OnScreen(runner,()=>new Screens.NoticeActions(main,sheet).Busy(()=>Task.FromException(new IOException(raw))),"A5 failed action");
        runner.RunOnMainSync(()=>Check.Require(Feedback(sheet).Contains(global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed)) && !Feedback(sheet).Contains(raw),"The failed action does not say our words: "+Feedback(sheet)));
        Check.Require(logged() is [var entry] && entry.Contains(raw,StringComparison.Ordinal),"The exact reason is not in the log once: "+string.Join(", ",logged()));
        await OnScreen(runner,()=>sheet.Load(),"A5 list without the result");
        await BusyChange(runner,main,host,sheet,id);
        if (fail) {
            // The accepted snapshot still lists the pair. Its actual request must fail and offer manual Retry.
            await StageLimit.Run("the store removes the pair", token => host.Store.Pairs.RemoveAsync(id,token));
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

    private static async Task LatestNotice(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string leaf="latest";
        await RefreshPairs(runner,main);
        sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        await OnScreen(runner,sheet.Show,"A2 empty before overlap");
        await ReturnedStatus(runner,main,host,sheet);
        await LostStatus(runner,main,sheet);
        await BusyChange(runner,main,host,sheet,id);
        // The next status must win before the held one-row reply is released.
        bool Winner()=>Items(sheet).Count==2 && Shows(Items(sheet),leaf) && Bulk(sheet).ContentDescription==CountLabel(main,2);
        var (delayed,held,release)=HeldRead(main,host);
        try {
            runner.RunOnMainSync(()=>sheet.PairsChanged(delayed));
            await StageLimit.Run("A2 one-row reply held",token=>held.WaitAsync(token));
            await RecordNotice(host,id,leaf);
            await RefreshPairs(runner,main);
            await UiWait.Rendered(runner,main,Winner,"A2 newer status supersedes held read");
        } finally { runner.RunOnMainSync(()=>release.SetResult()); }
        UiWait.Rest(runner);
        runner.RunOnMainSync(()=>Check.Require(Winner(),"A2 late page cannot replace the winner"));
    }

    /// <summary>A status that comes while an action reads its rows is not read when the action ends. The next one is, although it is the same again as before the action: other notices can stand behind the same number.</summary>
    private static async Task ReturnedStatus(Instrumentation runner,Main main,TestHost host,Notices sheet)
    {
        // One step on the main thread, so that no status of the host comes between.
        runner.RunOnMainSync(()=>{
            PairInfo[] before=[..main.Pairs]; int asked=0;
            var busy=new Screens.NoticeActions(main,sheet).Busy(()=>sheet.Load(host:new ScreenHost(main.Token,(_,_,_,_)=>{
                ShellNavigationTests.Serve(main,[..before.Select(p=>p with {Notices=p.Notices+1})]);
                return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<ItemInfo>([],null)));
            })));
            Check.Require(busy.IsCompletedSuccessfully && !sheet.working && sheet.live==null,"The end of an action read the list");
            ShellNavigationTests.Take(main,before);
            sheet.PairsChanged(new ScreenHost(main.Token,(method,input,token,progress)=>{
                asked++;
                return host.ServiceEndpoint.Api.Call(method,input,token,progress);
            }));
            Check.Require(asked!=0,"A status that is the same again as before the action was not read");
        });
        await UiWait.Rendered(runner,main,()=>sheet.live==null && sheet.RowsReady && Items(sheet).Count==0,"the list after the returned status");
    }

    /// <summary>The number of notices changes while an action works, and then the app loses its status. The filter still opens and offers the pairs of the last read. Red when a status that was not read also takes those pairs away.</summary>
    private static async Task LostStatus(Instrumentation runner,Main main,Notices sheet)
    {
        PairInfo[] before=[];
        // One step on the main thread, so that no status of the host comes between.
        runner.RunOnMainSync(()=>{
            before=[..main.Pairs];
            var busy=new Screens.NoticeActions(main,sheet).Busy(()=>{
                ShellNavigationTests.Serve(main,[..before.Select(p=>p with {Notices=p.Notices+1})]);
                return Task.CompletedTask;
            });
            ShellNavigationTests.Serve(main,null);
            Check.Require(busy.IsCompletedSuccessfully && !sheet.working && sheet.RowsReady,"The filter cannot be tapped after the action");
            sheet.overlay.FindViewById(Resource.Id.notice_filter)!.PerformClick();
        });
        UiWait.Rest(runner);
        runner.RunOnMainSync(()=>{
            Check.Require(Visible().Any(v=>v.Id==Resource.Id.choice_box),"The filter did not open without a status");
            var offered=UiWait.Tree(Choice(ClientKey.Pair).FindViewById(Resource.Id.choice_options)!).OfType<CheckedTextView>().Select(v=>v.Text);
            Check.Require(offered.SequenceEqual([Notices.T(ClientKey.AllPairs),..before.Select(p=>p.Definition.Name)]),"The filter does not offer the pairs of the last read: "+string.Join(", ",offered));
            Check.Require(Visible().Last(v=>v.Id==Resource.Id.sheet_close).PerformClick(),nameof(Resource.Id.sheet_close));
            ShellNavigationTests.Serve(main,before);
        });
        await UiWait.Rendered(runner,main,()=>sheet.live==null && sheet.RowsReady && Items(sheet).Count==0,"the list after the lost status");
    }

    // Holds the actual reply with the rows even if its reader is cancelled.
    private static (ScreenHost Reader,Task Held,TaskCompletionSource Release) HeldRead(Main main,TestHost host)
    {
        var held=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource();
        return (new ScreenHost(main.Token,async (method,input,token,progress)=>{
            var reply=await host.ServiceEndpoint.Api.Call(method,input,token,progress);
            if(input is ItemList { GroupBy:null }) {
                held.SetResult();
                await release.Task;
            }
            return reply;
        }),held.Task,release);
    }

    /// <summary>A superseded read that ends while the newer one still runs leaves the newer one in charge: the same status is not read again.</summary>
    private static async Task RunningNotice(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        const string first="older", second="newer";
        await RefreshPairs(runner,main);
        sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        await OnScreen(runner,sheet.Show,"empty before two held reads");
        // From here on only this test tells the sheet about a change, so that it can hold both reads.
        runner.RunOnMainSync(()=>main.CurrentNotices=null);
        var older=HeldRead(main,host); var newer=HeldRead(main,host);
        async Task<CancellationTokenSource> Change(string leaf,int count,(ScreenHost Reader,Task Held,TaskCompletionSource Release) read) {
            await RecordNotice(host,id,leaf);
            await RefreshPairs(runner,main);
            await UiWait.Rendered(runner,main,()=>main.Pairs.Any(p=>p.Definition.Id==id && p.Notices==count),"status with "+leaf);
            CancellationTokenSource source=null!;
            runner.RunOnMainSync(()=>{ sheet.PairsChanged(read.Reader); source=sheet.live!; });
            await StageLimit.Run("held reply with "+leaf,token=>read.Held.WaitAsync(token));
            return source;
        }
        // A read disposes its source as its last step.
        static bool Ended(CancellationTokenSource source) {
            try { _=source.Token; return false; } catch(ObjectDisposedException) { return true; }
        }
        try {
            var superseded=await Change(first,1,older);
            await Change(second,2,newer);
            runner.RunOnMainSync(()=>older.Release.SetResult());
            await UiWait.Rendered(runner,main,()=>Ended(superseded),"end of the superseded read");
            int again=0;
            runner.RunOnMainSync(()=>sheet.PairsChanged(new ScreenHost(main.Token,(method,input,token,progress)=>{
                again++;
                return host.ServiceEndpoint.Api.Call(method,input,token,progress);
            })));
            Check.Require(again==0,"The end of a superseded read made the sheet forget the read that still runs");
        } finally { runner.RunOnMainSync(()=>{ older.Release.TrySetResult(); newer.Release.TrySetResult(); }); }
        await UiWait.Rendered(runner,main,()=>sheet.live==null && Items(sheet).Count==2 && Shows(Items(sheet),first) && Shows(Items(sheet),second),"rows of the newer read");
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
                    await StageLimit.Run("the store takes the pause", token => host.Store.Pairs.SetPausedAsync([id],true,token));
                }
                await run(sheet);
                SharedStorage.Report(runner,name+" passed");
            } catch(Exception error) {
                SharedStorage.Report(runner,name+" failed: "+error.Message);
                failures.Add(new InvalidDataException(name,error));
            } finally {
                runner.RunOnMainSync(()=>sheet.overlay?.Dismiss());
                foreach(var pair in new[]{id,"tail"})
                    if(host.Accounts.Remove(pair))await StageLimit.Run("the store removes the pair", token => host.Store.Pairs.RemoveAsync(pair,token));
                await StageLimit.Run("the store takes the pair's error", token => host.Store.Pairs.SetPairErrorAsync("pair",null,token));
                await StageLimit.Run("the store takes the ignored notice", token => host.Store.Pairs.IgnoreAsync("pair","blocked",token,false));
                await RefreshPairs(runner,main);
            }
        }
        await Scenario("A1/A4 bell",_=>LiveBell(runner,main,host),false);
        await Scenario("A2 choices",s=>NoticeChoices(runner,main,host,s,id));
        await Scenario("A2 overlap",s=>LatestNotice(runner,main,host,s,id));
        await Scenario("A2 running read",s=>RunningNotice(runner,main,host,s,id));
        await Scenario("A2 cursor",s=>NoticePages(runner,main,host,s,id,false));
        await Scenario("A2/A3 result",s=>NoticePages(runner,main,host,s,id,true));
        foreach(var action in new[]{ClientKey.Retry,ClientKey.NoticeIgnore,ClientKey.NoticeUnhide})
            await Scenario("A3 "+action,s=>Consent(runner,main,host,s,id,action));
        await Scenario("Mute item",s=>MuteItem(runner,main,host,s,id));
        await Scenario("A3 popup",s=>ChangedMenu(runner,main,host,s,id));
        await Scenario("A3 several pairs",s=>SeveralPairs(runner,main,host,s,id));
        await Scenario("One unread pair",s=>UnreadPair(runner,main,host,s,id));
        await Scenario("Changed folders",s=>ChangedFolders(runner,main,host,s,id));
        await Scenario("Requests name the folders",s=>NamedFolders(runner,main,host,s,id));
        await Scenario("A3 vanished",s=>Consent(runner,main,host,s,id,ClientKey.NoticeIgnore,vanish:true));
        await Scenario("A4 cancel",s=>Consent(runner,main,host,s,id,ClientKey.NoticeIgnore,cancel:true));
        await Scenario("Late reset",s=>LateReset(runner,main,host,s,id));
        await Scenario("A5 ignored",s=>IgnoredChanges(runner,main,host,s,id));
        await Scenario("A5/A6 manual",s=>Supersession(runner,main,host,s,id,false));
        await Scenario("A6 failure",s=>Supersession(runner,main,host,s,id,true));
        if(failures.Count!=0)throw new AggregateException(failures);
    }

    /// <summary>A yes to Reset does nothing once the pair has recovered, from its notice and from its editor; while the pair is stopped it is sent. For a pair that had recovered before the press only its notice sends nothing. A yes that is dropped is one line in the log, and an unknown status drops none.</summary>
    private static async Task LateReset(Instrumentation runner,Main main,TestHost host,Notices sheet,string id)
    {
        // The host logs each request that reaches it by its key, the app a yes that it drops by the method.
        var sent=UpdateCheckTests.Results("PairAcceptRoots"); var dropped=UpdateCheckTests.Results(ScreenHost.Method(CommandKeys.PairsRoot)); var root=host.Definition(id).LocalRoot;
        async Task Error(ScreenActivity ui,string? code) {
            await StageLimit.Run("the store takes the pair's error", token => host.Store.Pairs.SetPairErrorAsync(id,code,token));
            runner.RunOnMainSync(SyncService.Status.Refresh);
            await UiWait.Rendered(runner,ui,()=>ui.Pairs.Any(p=>p.Definition.Id==id && p.Definition.LastError==code),"pair error "+code);
        }
        Task Asked(ScreenActivity ui)=>UiWait.Rendered(runner,ui,()=>Visible().OfType<TextView>().Any(v=>v.Id==global::Android.Resource.Id.Message && v.Text?.Contains(PairQuestions.PhonePlace(ui,root))==true),"Reset question");
        async Task End(ScreenActivity ui,Func<Task> ask,Func<bool> idle,string pair,bool drop,Func<Task>? meanwhile=null) {
            int before=sent().Length,told=dropped().Length;
            await ask(); await Asked(ui);
            if(meanwhile!=null) await meanwhile();
            runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,ui,idle,"end of Reset");
            Check.Require(sent().Length==before+(drop ? 0 : 1),ui.GetType().Name+": "+pair+(drop ? " was reset" : " was not reset once"));
            var lines=string.Join(", ",dropped().Skip(told)); Check.Require(lines==(drop ? ApiResult.Stale+"|"+id : ""),ui.GetType().Name+": "+pair+": wrong lines about a dropped yes: "+lines);
        }
        async Task Answers(ScreenActivity ui,Func<Task> ask,Func<bool> idle) {
            foreach(var recovered in new[]{true,false}) {
                await Error(ui,nameof(TextKey.FailRootChanged));
                await End(ui,ask,idle,recovered ? "a recovered pair" : "a stopped pair",recovered,recovered ? ()=>Error(ui,null) : null);
            }
        }
        await Error(main,nameof(TextKey.FailRootChanged));
        sheet.pair=main.Pairs.Single(p=>p.Definition.Id==id);
        await OnScreen(runner,sheet.Show,"Reset from the notice");
        await UiWait.Rendered(runner,main,()=>sheet.RowsReady && Items(sheet).Count==1 && Items(sheet).ChildCount==1,"notice of the stopped pair");
        async Task Press() {
            // The sheet reads its rows again for each change of the pair.
            await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working && Items(sheet).Count==1 && Items(sheet).ChildCount==1,"notice of the stopped pair");
            ShellNavigationTests.Pick(runner,()=>Items(sheet).GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),ClientText.Get(ClientKey.ConfirmResetRootsTitle));
        }
        await Answers(main,Press,()=>!sheet.working);
        // Accept the healthy status of the accepted Reset before the pair stops again: without it the sheet sees no change and keeps its empty list.
        await UiWait.Rendered(runner,main,()=>main.Pairs.Any(p=>p.Definition.Id==id && p.Definition.LastError==null),"healthy pair after its Reset");
        await Error(main,nameof(TextKey.FailRootChanged));
        await End(main,Press,()=>!sheet.working,"a stopped pair without a status",false,()=>{ runner.RunOnMainSync(()=>{ SyncService.Status.Stop(); ShellNavigationTests.Take(main,null); }); return Task.CompletedTask; });
        foreach(var fromNotice in new[]{true,false}) {
            await Error(main,null); await UiWait.Rendered(runner,main,()=>sheet.RowsReady && !sheet.working,"notices of the recovered pair");
            Task other=Task.CompletedTask;
            await End(main,()=>{ runner.RunOnMainSync(()=>{
                var pair=main.Pairs.Single(p=>p.Definition.Id==id);
                if(!fromNotice) { other=Afresh(pair.Definition); return; }
                // The row of a read that the recovery overtook: the notice is still there, its pair is not stopped any more.
                var row=new NoticeRows.Target(pair,new ItemInfo(null,nameof(TextKey.FailRootChanged))); var actions=new Screens.NoticeActions(main,sheet);
                actions.Start([row],false,actions.Offered(row).Single(a=>a.Label==ClientKey.ConfirmResetRoots));
            }); return Task.CompletedTask; },()=>!sheet.working && other.IsCompleted,fromNotice ? "a pair that had recovered before the press" : "a healthy pair, on purpose,",fromNotice);
            await other;
        }
        // As the menu of the pair does it.
        async Task Afresh(PairDef pair)=>await Pair.AcceptExisting(main,pair,await Pair.Accounts(main),false,FirstSyncChoice.DefaultDiffers,FirstSyncChoice.DefaultOneSide);
        runner.RunOnMainSync(sheet.overlay.Dismiss);
        await Error(main,nameof(TextKey.FailRootChanged));
        var editor=await UiWait.Opened<PairActivity>(runner,()=>PairActivity.Open(main,id));
        try {
            await UiWait.Rendered(runner,editor,()=>editor.FindViewById(Resource.Id.editor_fields)?.IsShown==true,"editor of the stopped pair");
            runner.RunOnMainSync(()=>{
                var tabs=editor.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!;
                Enumerable.Range(0,tabs.TabCount).Select(tabs.GetTabAt).Single(t=>t!.Text==ClientText.Get(ClientKey.SettingsPage))!.Select();
            });
            await Answers(editor,()=>{ runner.RunOnMainSync(()=>UiWait.Tree(editor.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ConfirmResetRoots)).PerformClick()); return Task.CompletedTask; },
                ()=>(editor.Window!.Attributes!.Flags & WindowManagerFlags.NotTouchable)==0);
        } finally { runner.RunOnMainSync(editor.Finish); }
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"back from the editor");
    }

    // Every request of the page goes through this stand-in until the real host is set again.
    internal static void Reach(Main main,ScreenHost host)=>typeof(ScreenActivity).GetProperty(nameof(ScreenActivity.Host),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(main,host);

    /// <summary>An entry of a menu that is switched off is grey, its words and its sign, beside a usable one with the same sign.
    /// Would notice an entry that does nothing but looks as if it could, and a sign that stays bright beside grey words.</summary>
    private static async Task OffEntry(Instrumentation runner,Main main)
    {
        const string on="usable",off="switched off";
        Google.Android.Material.BottomSheet.BottomSheetDialog menu=null!;
        TextView? Words(string label)=>Visible().OfType<TextView>().LastOrDefault(v=>v.Text==label);
        ImageView? Sign(string label)=>Words(label)?.Parent?.Parent is ViewGroup entry ? UiWait.Tree(entry).OfType<ImageView>().FirstOrDefault(v=>v.IsShown) : null;
        global::Android.Graphics.Bitmap Drawn(string label) {
            var sign=Sign(label)!;
            var bitmap=global::Android.Graphics.Bitmap.CreateBitmap(sign.Width,sign.Height,global::Android.Graphics.Bitmap.Config.Argb8888!)!;
            using var canvas=new global::Android.Graphics.Canvas(bitmap);
            sign.Draw(canvas);
            return bitmap;
        }
        runner.RunOnMainSync(()=>{
            menu=ChoiceMenu.Sheet(main,nameof(OffEntry));
            ChoiceMenu.Add(menu,on,GlyphPaths.Copy,()=>{});
            ChoiceMenu.Add(menu,off,GlyphPaths.Copy,()=>{},enabled:false);
            menu.Show();
        });
        try {
            await UiWait.Rendered(runner,main,()=>new[]{on,off}.All(label=>Sign(label) is {IsLaidOut:true,Width:>0,Height:>0}),"the menu with an entry that is switched off");
            runner.RunOnMainSync(()=>{
                int usable=Words(on)!.CurrentTextColor;
                Check.Require(usable==Google.Android.Material.Color.MaterialColors.GetColor(main,Resource.Attribute.colorOnSurface,nameof(OffEntry)),"A usable entry has another colour than the text of the app");
                Check.Require(Words(off)!.CurrentTextColor!=usable,"The words of an entry that is switched off look usable");
                using var bright=Drawn(on); using var grey=Drawn(off);
                Check.Require(!grey.SameAs(bright),"The sign of an entry that is switched off looks usable");
                using var expected=global::Android.Graphics.Bitmap.CreateBitmap(grey.Width,grey.Height,global::Android.Graphics.Bitmap.Config.Argb8888!)!;
                using var canvas=new global::Android.Graphics.Canvas(expected);
                var sign=ActivityIcon.Sign(main,GlyphPaths.Copy); sign.SetBounds(0,0,grey.Width,grey.Height);
                sign.SetTintList(global::Android.Content.Res.ColorStateList.ValueOf(new global::Android.Graphics.Color(Words(off)!.CurrentTextColor))); sign.Draw(canvas);
                Check.Require(grey.SameAs(expected),"The sign of an entry that is switched off has another colour than its words");
            });
        } finally { runner.RunOnMainSync(menu.Dismiss); }
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus,"the menu closes");
    }

    /// <summary>The end that a pause choice names is the end that is sent, although the clock has moved on since the question opened.</summary>
    private static async Task PauseEnds(Instrumentation runner,Main main)
    {
        var sent=new List<SetPaused>(); var host=main.Host; var saved=main.Pairs.Single(p=>p.Definition.Id=="pair");
        var pair=saved with {Definition=saved.Definition with {Rules=saved.Definition.Rules with {Paused=false}}};
        try {
            runner.RunOnMainSync(()=>Reach(main,new ScreenHost(main.Token,(_,input,_,_)=>{ sent.Add((SetPaused)input); return Task.FromResult(new ApiResult(ApiResult.Ok)); })));
            foreach(var (choice,key) in PauseChoice.All) {
                var before=DateTimeOffset.Now;
                runner.RunOnMainSync(()=>main.Command(pair,false));
                Button Offer()=>Visible().OfType<Button>().Single(b=>b.Text!.StartsWith(ClientText.Get(key),StringComparison.Ordinal));
                await UiWait.Rendered(runner,main,()=>!main.HasWindowFocus,"the pause question opens");
                var shown=DateTimeOffset.Now; string label="";
                await UiWait.Rendered(runner,main,()=>DateTimeOffset.Now>shown,"the clock moves on");
                runner.RunOnMainSync(()=>{ label=Offer().Text!; Check.Require(Offer().PerformClick(),choice); });
                await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && sent.Count!=0,"the pause is sent");
                Check.Require(sent is [{ Paused:true,Id:"pair" }],"One choice sent "+sent.Count+" requests");
                var end=sent[0].ResumeAt; sent.Clear();
                Check.Require(end==null ? choice==PauseChoice.Indefinite && label==ClientText.Get(key) :
                    label==ClientText.Format(choice==PauseChoice.Tomorrow ? ClientKey.PauseEndsTomorrow : ClientKey.PauseEnds,ClientText.Get(key),end.Value.LocalDateTime.ToShortTimeString()),label+" sent "+end);
                if(choice==PauseChoice.HalfHour) Check.Require(end>=before.AddMinutes(30) && end<=shown.AddMinutes(30),"The end was taken again after the question had opened: "+end);
            }
        } finally { runner.RunOnMainSync(()=>{ Reach(main,host); main.Message(null); }); }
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
        await StageLimit.Run("the store takes the record", token => fixture.Store.Base.RecordAsync(id,[new(row,RecordKind.Failed,row.Local,row.Remote,null,nameof(TextKey.FailLocalInUse),long.MaxValue)],token));
        foreach(bool? hidden in new bool?[]{null,false,true}) {
            await RefreshPairs(runner,main);
            var view=hidden==null?"closed":hidden.Value?"ignored":"current";
            var sheet=hidden==null?null:new Notices(main){hidden=hidden.Value,search=marker};
            if(sheet!=null)await OnScreen(runner,sheet.Show,"K1 "+view);
            try {
                if(sheet!=null)await UiWait.Rendered(runner,main,()=>Items(sheet).Count==(sheet.hidden?0:1),"K1 baseline "+view);
                Check.Require(await StageLimit.Run("the store takes the ignored notice", token => fixture.Store.Pairs.IgnoreAsync(id,marker,token)),"K1 current marker");
                runner.RunOnMainSync(SyncService.Status.Refresh);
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
            Check.Require(await StageLimit.Run("the store takes the ignored notice", token => fixture.Store.Pairs.IgnoreAsync(id,marker,token,false)),"K1 restore marker");
        }
    }

    private static async Task RestoreIgnored(Instrumentation runner,Main main,Notices notices)
    {
        const string leaf="blocked";
        ShellNavigationTests.Pick(runner,()=>notices.overlay.FindViewById(Resource.Id.notice_bulk),SetLabel(ClientKey.NoticeIgnore,1));
        runner.RunOnMainSync(()=>ClickDialog(global::Android.Resource.Id.Button1));
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && !notices.working &&
            notices.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!.Contains(Notices.T(ClientKey.OneNoticeIgnored)) &&
            notices.overlay.FindViewById(Resource.Id.notice_bulk)!.Visibility==ViewStates.Gone,"bulk ignore reported the committed count");
        void Click(string text)=>Check.Require(Visible().OfType<TextView>().Last(v=>v.Text==text).PerformClick(),text);
        runner.RunOnMainSync(()=>notices.overlay.FindViewById(Resource.Id.notice_filter)!.PerformClick()); UiWait.Rest(runner);
        runner.RunOnMainSync(()=>{
            Check.Require(Chosen(ClientKey.Pair)==Notices.T(ClientKey.AllPairs) && ((ViewGroup)Choice(ClientKey.Pair).FindViewById(Resource.Id.choice_options)!).ChildCount==main.Pairs.Count+1,
                "Default notice scope must include all pairs");
            UiWait.Tree(Choice(ClientKey.ActivityShow)).OfType<CheckedTextView>().Single(v=>v.Text==Notices.T(ClientKey.IgnoredRows)).PerformClick();
            Check.Require(Chosen(ClientKey.ActivityShow)==Notices.T(ClientKey.IgnoredRows),nameof(ClientKey.IgnoredRows)); Click(main.GetString(Resource.String.apply_filters));
        });
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && notices.hidden && Visible().OfType<TextView>().Any(v=>v.Text==leaf));
        ShellNavigationTests.Pick(runner,()=>Items(notices).GetChildAt(0)!.FindViewById(Resource.Id.activity_menu),Notices.T(ClientKey.NoticeUnhide));
        await UiWait.Rendered(runner,main,()=>notices.RowsReady && notices.overlay.FindViewById<ListView>(Resource.Id.notice_items)!.Count==0);
        var restored=ScreenHost.Value<Page<ItemInfo>>(await StageLimit.Run("the notices of the pair",token=>main.Host.Call(ScreenHost.Method(nameof(ItemList)),new NoticeFilter().Page("pair",false,null,null)).WaitAsync(token)));
        Check.Require(restored.Items.Single().Path==leaf,nameof(RestoreIgnored));
    }

    /// <summary>"Use This Phone's Version" is sent once, for the notice of its row. The opened row of a file with two versions has a button for each version and Ignore, one below the other; a button sends its one request,
    /// and only a refusal is told. A version that the bin refused is deleted only after a yes, and the request names that version; Cancel sends nothing.
    /// Would notice an action that only shows its words, a button that sends the other version, a deletion without its question or after Cancel, and one that does not name the version.</summary>
    private static async Task KeptVersionSent(Instrumentation runner,Main main)
    {
        const string leaf="kept.txt", version="refused-version"; var real=main.Host; var sent=new List<(string Method,object Input)>(); var sheet=new Notices(main);
        var pair=main.Pairs[0]; string id=pair.Definition.Id, code=nameof(TextKey.InfoNewestRemoteWon);
        var held=new ItemInfo(leaf,nameof(TextKey.FailChooseVersion),Actions:[NoticeOffer.ChooseDevice,NoticeOffer.ChooseDropbox,NoticeOffer.Ignore,NoticeOffer.Mute]);
        var answer=new ApiResult(ApiResult.Ok); bool serves=false;
        void Start(ItemInfo item,NoticeAction action)=>runner.RunOnMainSync(()=>new Screens.NoticeActions(main,sheet).Start([new(pair,item)],false,action));
        bool Idle()=>!sheet.working && sheet.RowsReady && Question()==null;
        try {
            await OnScreen(runner,sheet.Show,"notices for the kept version");
            runner.RunOnMainSync(()=>Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                if(serves && input is ItemList list) return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<ItemInfo>(list.GroupBy==null && list.Pair==id ? [held] : [],null)));
                if(input is not (ItemPath or DeleteRefusedVersion)) return real.Request(method,input,progress);
                sent.Add((method,input)); return Task.FromResult(answer);
            })));
            Start(new(leaf,code,Actions:[NoticeOffer.UseThisVersion]),NoticeAction.UseThisVersion);
            await UiWait.Rendered(runner,main,()=>Idle() && Feedback(sheet)==ClientText.Format(ClientKey.ThisVersionUsed,DeviceWords.Device,DeviceWords.Bin),"the phone's version is used");
            Check.Require(sent.SequenceEqual([(ScreenHost.Method(CommandKeys.UseThisVersion),new ItemPath(id,leaf,code))]),"Another request for the phone's version: "+string.Join(", ",sent));
            serves=true;
            await OnScreen(runner,()=>sheet.Load(),"the row of a file with two versions");
            string[] words=["Use This Phone's Version","Use Dropbox's Version",Notices.T(ClientKey.NoticeIgnore)+"\n"+Notices.T(ClientKey.IgnoreHint)];
            foreach(var status in new[]{ApiResult.Ok,ApiResult.Absent}) foreach(var (button,command) in new[]{(0,CommandKeys.ChooseDevice),(1,CommandKeys.ChooseDropbox)}) {
                string step=command+", "+status; sent.Clear(); answer=new(status);
                await UiWait.Rendered(runner,main,()=>Idle() && Items(sheet) is {Count:1,IsLayoutRequested:false} list && list.GetChildAt(0) is {IsLaidOut:true},"the row on screen, "+step);
                runner.RunOnMainSync(()=>Check.Require(((ViewGroup)Items(sheet).GetChildAt(0)!).GetChildAt(0)!.PerformClick(),"the row"));
                await UiWait.Rendered(runner,main,()=>SheetActionButtons().Length!=0,"the opened row, "+step);
                runner.RunOnMainSync(()=>{
                    var shown=SheetActionButtons();
                    Check.Require(shown.Select(b=>b.Text).SequenceEqual(words) && ((LinearLayout)shown[0].Parent!).Orientation==Orientation.Vertical,"The opened row: "+string.Join(", ",shown.Select(b=>b.Text)));
                    Check.Require(sent.Count==0 && shown[button].PerformClick(),"A version was chosen before the answer");
                });
                await UiWait.Rendered(runner,main,()=>Idle() && SheetActionButtons().Length==0 && sent.Count!=0 && Feedback(sheet)==(answer.IsOk() ? "" : ScreenHost.Failure(answer)),"the end of the choice, "+step);
                Check.Require(sent.SequenceEqual([(ScreenHost.Method(command),new ItemPath(id,leaf,held.Code))]),"Another request for "+step+": "+string.Join(", ",sent));
            }
            serves=false; answer=new(ApiResult.Ok); sent.Clear();
            foreach(var yes in new[]{false,true}) {
                Start(new(leaf,nameof(TextKey.RecycleUnavailable),Actions:[NoticeOffer.DeleteRefusedVersion],Version:version),NoticeAction.Delete);
                await UiWait.Rendered(runner,main,()=>!sheet.working && Question()!=null,"the question before the version is deleted");
                Check.Require(sent.Count==0,"The version was deleted before the answer");
                runner.RunOnMainSync(()=>ClickDialog(yes ? global::Android.Resource.Id.Button1 : global::Android.Resource.Id.Button2));
                await UiWait.Rendered(runner,main,()=>Idle() && (!yes || sent.Count!=0),"the end of the question");
            }
            Check.Require(sent.SequenceEqual([(ScreenHost.Method(CommandKeys.DeleteNotice),new DeleteRefusedVersion(id,leaf,version))]),"Cancel deleted the version, or the yes named another: "+string.Join(", ",sent));
        } finally { runner.RunOnMainSync(()=>{ Reach(main,real); sheet.overlay?.Dismiss(); }); }
    }

    /// <summary>Rename in Dropbox stands in the menu of one notice, not of the set. The box starts with the refused name; a name the host refuses is told in it and nothing is sent,
    /// and a good one is sent once, with the target, its ID and the name.</summary>
    private static async Task RefusedNameRenamed(Instrumentation runner,Main main)
    {
        const string good="short", target="id:refused"; string refused=new('a',RelativePaths.AndroidNameBytes+1), path=refused+"/item", code=nameof(TextKey.FailNameForbidden);
        var real=main.Host; var sent=new List<ItemRename>(); var sheet=new Notices(main); var actions=new Screens.NoticeActions(main,sheet);
        var row=new NoticeRows.Target(main.Pairs[0],new(path,code,Actions:[NoticeOffer.Rename,NoticeOffer.KeepDropboxOnly,NoticeOffer.Ignore]));
        EditText? Box()=>Visible().OfType<EditText>().LastOrDefault(v=>v.Id==Resource.Id.picker_child_name);
        string? Wrong()=>Box() is {} box ? UiWait.Tree(box.RootView!).OfType<Google.Android.Material.TextField.TextInputLayout>().Single().Error?.ToString() : null;
        var results=UpdateCheckTests.Results(nameof(ClientKey.Rename),action:true);
        var failures=UpdateCheckTests.Results(nameof(Screens.NoticeActions),action:true);
        void Type(string name)=>runner.RunOnMainSync(()=>{ Box()!.Text=name; ClickDialog(global::Android.Resource.Id.Button1); });
        try {
            await OnScreen(runner,sheet.Show,"notices for the refused name");
            runner.RunOnMainSync(()=>{
                var shown=sheet.scope; sheet.scope=[row];
                string one=string.Join(", ",actions.Offered(row).Select(c=>c.Word)), set=string.Join(", ",actions.Offered(null).Select(c=>c.Word)); sheet.scope=shown;
                Check.Require(one==string.Join(", ",NoticeOffer.Ignore,NoticeOffer.Rename,NoticeOffer.KeepDropboxOnly) && set==string.Join(", ",NoticeOffer.Ignore,NoticeOffer.KeepDropboxOnly),"Offered for one: "+one+"; for the set: "+set);
                Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                    if(input is not ItemRename asked) return real.Request(method,input,progress);
                    if(!asked.Preview) { sent.Add(asked); return Task.FromResult(new ApiResult(ApiResult.Ok,NoticeActionResult.Of([NoticeActionResult.Done]))); }
                    var line=asked.Rows.Single(); var name=line.NewName ?? refused;
                    if(line.Path=="unavailable/item") throw new IOException("preview");
                    if(name=="failed-name") throw new IOException(path);
                    if(name=="cancelled-name") throw new OperationCanceledException(name);
                    return Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RenameLine>([new(line.Path,line.Notice,refused,target,name,RelativePaths.AndroidRefuses(name) ? NoticeActionResult.Word(RenameOutcome.Unusable) : null)],null)));
                }));
                actions.Start([row with {Item=row.Item with {Path="unavailable/item"}}],false,NoticeAction.Rename);
            });
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Box()==null && Feedback(sheet).Length!=0,"initial rename preview failed");
            Check.Require(failures().SequenceEqual(["IOException||IOException: preview"]) && results().Length==0,"Initial preview failure must be reported only by the notice sheet");
            runner.RunOnMainSync(()=>actions.Start([row],false,NoticeAction.Rename));
            await UiWait.Rendered(runner,main,()=>!sheet.working && Box()?.Text==refused && Question()==ClientText.Format(ClientKey.RenameExplain,refused,"phone","Android"),"the box with the refused name");
            runner.RunOnMainSync(()=>Box()!.Text="not/valid");
            Check.Require(results().Length==0,"Opening or typing logged a rename");
            Type("not/valid");
            Type("not/valid");
            Type(new string('b',RelativePaths.AndroidNameBytes+1));
            await UiWait.Rendered(runner,main,()=>Wrong()=="Android cannot use this name either.","a name that is still too long is told in the box");
            Check.Require(sent.Count==0,"A name that is too long was sent");
            Type("failed-name");
            Type("cancelled-name");
            Type(good);
            await UiWait.Rendered(runner,main,()=>Box()==null && !sheet.working && sheet.RowsReady && Feedback(sheet)==ClientText.Format(ClientKey.RenameDoneCount,1),"the end of the rename");
            Check.Require(failures().Length==1 && results().SequenceEqual([ApiResult.Invalid+"||",ApiResult.Invalid+"||",ApiResult.Refused+"||",ApiResult.Failed+"||",ApiResult.Cancelled+"||"]),
                "Each rejected, failed or cancelled submission alone must log one path-free result");
            Check.Require(sent is [{ Preview:false } only] && only.Pair==row.Pair.Definition.Id && only.Rows.SequenceEqual([new RenameLine(path,code,refused,target,good)]),"Another rename was sent: "+string.Join(", ",sent.SelectMany(s=>s.Rows)));
        } finally { runner.RunOnMainSync(()=>{ Reach(main,real); if(Box()!=null)ClickDialog(global::Android.Resource.Id.Button2); sheet.overlay?.Dismiss(); }); }
    }

    /// <summary>A notice that names the kept version offers it first, in the words for this phone; a word the app does not know offers nothing. A file with two versions offers both first, and its summary, as the host sends it, neither.</summary>
    private static void KeptVersion(Main main)
    {
        var sheet=new Notices(main); var actions=new Screens.NoticeActions(main,sheet); var pair=main.Pairs[0];
        foreach(var code in new[]{nameof(TextKey.InfoNewestRemoteWon),nameof(TextKey.InfoTieRemoteWon)}) {
            var target=new NoticeRows.Target(pair,new("a.txt",code,Actions:[NoticeOffer.UseThisVersion,NoticeOffer.Ignore,"unknownWord"]));
            var offered=actions.Offered(target);
            Check.Require(offered.Select(c=>c.Word).SequenceEqual([NoticeOffer.UseThisVersion,NoticeOffer.Ignore]) && actions.Label(offered[0],target)=="Use This Phone's Version","Offered for "+code+": "+string.Join(", ",offered.Select(c=>c.Word)));
        }
        const string choose=nameof(TextKey.FailChooseVersion);
        var held=new NoticeRows.Target(pair,new("a.txt",choose,Actions:[NoticeOffer.ChooseDevice,NoticeOffer.ChooseDropbox,NoticeOffer.Ignore,NoticeOffer.Mute]));
        sheet.scope=[new(pair,new(null,choose,Actions:[NoticeOffer.Ignore],Count:2))];
        string one=string.Join(", ",actions.Offered(held).Select(c=>actions.Label(c,held))), set=string.Join(", ",actions.Offered(null).Select(c=>c.Word));
        Check.Require(one==string.Join(", ","Use This Phone's Version","Use Dropbox's Version",Notices.T(ClientKey.NoticeIgnore),Notices.T(ClientKey.NoticeMuteFile)) && set==NoticeOffer.Ignore,"Offered for two versions: "+one+"; for the set: "+set);
        var refused=new NoticeRows.Target(pair,new("a.txt",nameof(TextKey.RecycleUnavailable),Actions:[NoticeOffer.Retry,NoticeOffer.DeleteRefusedVersion],Version:"version"));
        Check.Require(actions.Refused(refused) && actions.Label(NoticeAction.Retry,refused)==Notices.T(ClientKey.TryBinAgain),"A version the bin refused is not sent to the bin again by name");
    }

    /// <summary>A pair with folders deeper than its card is wide still names the last folder of each side, and a short account, also at text size 1.5.
    /// Would notice a line that is wider than its place, so that its end is cut off, one that is shortened at its end, and a Dropbox line that keeps only the account.</summary>
    private static void DeepPairFolders(Main main)
    {
        const string last="Last",account="Me";
        string deep="/"+string.Join('/',Enumerable.Range(1,20).Select(i=>"Folder "+i))+"/"+last;
        var pair=main.Pairs[0]; var rows=new PairRows(main);
        foreach(float scale in new[]{1f,1.5f}) {
            var config=new global::Android.Content.Res.Configuration(main.Resources!.Configuration){FontScale=scale};
            using var context=new global::Android.Views.ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
            rows.Update([pair with {Definition=pair.Definition with {LocalRoot=deep,RemoteRoot=deep}}],new Dictionary<string,string>{[pair.Definition.ConnectionId]=account});
            var row=rows.GetView(0,LayoutInflater.From(context)!.Inflate(Resource.Layout.pair_row,null),null);
            int width=(int)(360*context.Resources!.DisplayMetrics!.Density);
            row.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
            row.Layout(0,0,width,row.MeasuredHeight);
            foreach(var (id,end) in new[]{(Resource.Id.pair_local_root,last),(Resource.Id.pair_remote_root,last+main.GetString(Resource.String.row_separator)+account)}) {
                var line=row.FindViewById<TextView>(id)!; var shown=line.Text!;
                Check.Require(shown.EndsWith(end,StringComparison.Ordinal) && line.Paint!.MeasureText(shown)<=line.Width-line.CompoundPaddingLeft-line.CompoundPaddingRight,
                    "The end of the folder is not in view at text size "+scale+": "+shown);
            }
        }
    }

    private static void LargeHomeSummary(Main main)
    {
        var config=new global::Android.Content.Res.Configuration(main.Resources!.Configuration){FontScale=2f};
        using var context=new global::Android.Views.ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        var row=LayoutInflater.From(context)!.Inflate(Resource.Layout.home_pair_line,null)!;
        var name=row.FindViewById<TextView>(Resource.Id.home_line_name)!;
        var word=row.FindViewById<TextView>(Resource.Id.home_line_word)!;
        name.Text="Archive \u6587\u4ef6\u5939 - long pair name for a narrow screen";
        word.Text=ClientText.Get(ClientKey.HomeIdle);
        int width=(int)(360*context.Resources!.DisplayMetrics!.Density);
        row.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
        row.Layout(0,0,width,row.MeasuredHeight);
        Check.Require(name.LineCount==1 && name.Layout!.GetEllipsisCount(0)>0 && name.Right<=word.Left &&
            word.Width>=word.Paint!.MeasureText(word.Text!) && word.Right<=width,nameof(LargeHomeSummary));
    }

    private static void SummaryCases(Main main)
    {
        var def=main.Pairs.First().Definition;
        var upload=new PairActivityInfo(PairActivityKind.Upload,Side.Local,Side.Remote,"source","target",2,
            BytesDone:3,BytesTotal:4,ProcessedChanges:1,PlannedChanges:2);
        var pair=new PairInfo(def with {Rules=def.Rules with {Paused=false},LastError=null},true,null,6,null,CurrentLog:"run",Activity:upload);
        var now=DateTimeOffset.UtcNow;
        HomeActivityCard? Card(PairInfo value)=>HomeActivityCard.Summary(value,now,main.GetString(Resource.String.this_phone),DeviceWords.Device);
        Check.Require(Card(pair) is {Headline:"Uploading 2 files",Source:Side.Local,Destination:Side.Remote,
            ProgressText:"1 of 2",Percent:50,Note:null,Contents:null,Reason:null},"plan before bytes, even with notices");
        foreach(var stale in new[]{pair with {Running=false},pair with {CurrentLog=null},pair with {ProblemText="problem"},
            pair with {Phase=nameof(PairPhase.DiskFull)},pair with {Definition=def with {Rules=def.Rules with {Paused=true}}}})
            Check.Require(Card(stale)==null,"stale operation replaced by state");
        HomeActivityCard Show(PairActivityInfo activity)=>Card(pair with {Activity=activity})!;
        Check.Require(Show(upload with {Kind=PairActivityKind.Download}) is {Source:Side.Remote,Destination:Side.Local},"reverse transfer");
        var rename=upload with {Kind=PairActivityKind.Move,ReadSide=Side.Remote,ItemCount=1};
        Check.Require(Show(rename) is {Headline:"Renaming 1 item",Source:Side.Remote,Destination:null} &&
            Show(rename with {WritePath="another/target"}).Headline=="Moving 1 item","rename or move");
        Check.Require(Show(upload with {ProcessedChanges=0}).Percent==0 && Show(upload with {ProcessedChanges=2}).Percent==100 &&
            Show(upload with {PlannedChanges=null}) is {Percent:0,ProgressName:null} && Show(rename with {PlannedChanges=0}) is {ProgressText:not null,ProgressName:null},"progress bounds");
        var waiting=Show(new(PairActivityKind.WaitForRetry,RetryAtUtc:now));
        Check.Require(waiting.ProgressText==null,"no progress while waiting");
        Check.Require(ClientText.OpenNotices(PairStateMapper.NoticeCount([pair,pair with {Notices=null}]))==null,"no partial count");
    }

    private static async Task CardNotices(Instrumentation runner,Main main,string? id,int count)
    {
        var label=ClientText.OpenNotices(count)!;
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && !main.Page.IsLayoutRequested,label);
        runner.RunOnMainSync(()=>{
            var card=main.Page.GetChildAt(0)!;
            var buttons=UiWait.Tree(card).OfType<Google.Android.Material.Button.MaterialButton>().Where(b=>b.IsShown).ToArray();
            var notice=buttons.Single(b=>b.ContentDescription==label);
            var red=Google.Android.Material.Color.MaterialColors.GetColor(main,Resource.Attribute.colorError,label);
            Check.Require(buttons.Length==(id==null?2:3) && notice.TooltipText==label && notice.IconTint!.DefaultColor==red &&
                notice.Width>=main.Resources!.GetDimensionPixelSize(Resource.Dimension.touch_target) && notice.PerformClick(),label);
        });
        await UiWait.Rendered(runner,main,()=>main.CurrentNotices is {RowsReady:true} sheet && sheet.overlay.IsShowing &&
            sheet.Id==id && !sheet.hidden && Items(sheet).Count==count,label);
        runner.RunOnMainSync(()=>main.CurrentNotices!.overlay.Dismiss());
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus);
    }

    private static void Peers(Main main)
    {
        var nav = main.FindViewById<Google.Android.Material.BottomNavigation.BottomNavigationView>(Resource.Id.peer_navigation)!;
        Check.Require(nav.Menu.Size() == 5 && nav.SelectedItemId == Resource.Id.tab_home, nameof(Resource.Id.peer_navigation));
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
            UiWait.Tree(main.Page).OfType<TextView>().FirstOrDefault(v => v.Id == Resource.Id.row_pair)?.Text == newest,
            $"Home uploads {count}, newest pair {newest}");
        var original = fixture.Definition("pair").Name;
        await Expect("1", original);
        await fixture.Add(other, "/Another");
        try {
            await StageLimit.Run("the store takes the pause", token => fixture.Store.Pairs.SetPausedAsync([other], true, token));
            await RecordNotices(fixture,other,["blocked","two","three","four","five"],TextKey.FailLocalInUse);
            ShellNavigationTests.SeedRun(fixture, other);
            await RefreshPairs(runner, main);
            await Expect("2", other);
            await CardNotices(runner,main,null,6);
            ShellNavigationTests.Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),original);
            await CardNotices(runner,main,"pair",1);
            await Expect("1",original);
            await ShellNavigationTests.Entries(runner,main,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),true,original,ClientText.Get(ClientKey.AllPairs),other);
            ShellNavigationTests.Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),ClientText.Get(ClientKey.AllPairs));
            await StageLimit.Run("the store takes the name", token => fixture.Store.Pairs.SetNameAsync(other, renamed, token));
            await RefreshPairs(runner, main);
            await Expect("2", renamed);
            ShellNavigationTests.Pick(runner, () => main.Page.FindViewById(Resource.Id.home_pair_picker), renamed);
            await Expect("1", renamed);
        } finally {
            await StageLimit.Run("the store removes the pair", token => fixture.Store.Pairs.RemoveAsync(other, token));
            fixture.Accounts.Remove(other);
            await RefreshPairs(runner, main);
        }
        await Expect("1", original);
        runner.RunOnMainSync(() => Check.Require(main.Page.FindViewById(Resource.Id.home_pair_picker) is { IsShown: true } picker && picker.TooltipText ==
            original && !picker.Activated && main.Page.FindViewById<TextView>(Resource.Id.home_pair_name) is { IsShown: true } name && name.Text == original,
            "Removing the selected pair shows the only one left with its name, and without the dot"));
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
        await UiWait.Rendered(runner, main, () => main.Pairs.Count(p => p.CurrentLog != null && p.Phase == nameof(PairPhase.Idle)) == 2);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        ActivityRows? Rows()=>UiWait.Tree(main.Page).OfType<ListView>().Select(list=>list.Adapter)
            .OfType<ActivityRows>().FirstOrDefault();
        ActivityRows? initial=null;
        await UiWait.Rendered(runner,main,()=> (initial=Rows()) is { Count: >0 } && initial.Count==names.Length-1 && initial[0].Line.Log == logId &&
            initial[0].Line.Event.Path==names[0] && initial[initial.Count-1].Line.Event.Path==names[^2] && !List().IsLayoutRequested && List().ChildCount>0);
        ListView List() => UiWait.Tree(main.Page).OfType<ListView>().Single(v => v.Adapter is ActivityRows);
        HistoryMemory memory = null!;
        runner.RunOnMainSync(() => memory = ShellNavigationTests.History(main).memory);
        var real = memory.Request;
        var observed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.SetInTouchMode(false);
        try {
            runner.RunOnMainSync(() => memory.Request = async (method, input, token, progress) => {
                // Only the overlapping move loses its seed. Both live logs still read the intact file.
                if (input is ActivityRequest { Action: ActivityRead.Older, Prefix.Length: > 0, Anchor.Length: > 0 } move)
                    return await ActivityReader.ReadPage(move, main.Pairs, (_, _) => throw new InvalidDataException(),
                        (_, _, _) => Task.FromResult(new ApiResult(ApiResult.Unreadable)), ScreenHost.PageSize,
                        DeviceWords.Device, DeviceWords.Bin, _ => Task.CompletedTask, token);
                // A queued growth could otherwise clear Retry before the first frame that checks it.
                if (memory.Reading.Retry?.Action == ActivityRead.Older) await observed.Task.WaitAsync(token);
                return await real(method, input, token, progress);
            });
            await HistoryMemoryTests.Press(runner, main, Keycode.DpadDown, names.Length - 2);
            await UiWait.Rendered(runner, main, () => memory.Reading.Retry is { Action: ActivityRead.Older, Prefix.Length: > 0, Anchor.Length: > 0 } &&
                Shows(main.Page, ClientText.Get(ClientKey.ActivityUnreadable)) && Shows(main.Page, ClientText.Get(ClientKey.Retry)), "failed movement offers retry");
            runner.RunOnMainSync(() => Check.Require(ReferenceEquals(initial, Rows()) && List().FirstVisiblePosition > 0 && initial![0].Line.Event.Path == names[0] &&
                memory.Reading.Page!.Next.Positions!.All(p => p.Fault == null), "failed movement shifted the list or marked a log"));
        } finally {
            runner.RunOnMainSync(() => memory.Request = real);
            observed.TrySetResult();
            runner.SetInTouchMode(true);
        }
        // Append only after the initial snapshot was painted. A reopened view must not satisfy the test.
        fixture.Accounts[second].User.Create(fixture.Definition(second).RemoteRoot+"/"+leaf,[1]);
        int SettledRow() => Enumerable.Range(0, initial!.Count).FirstOrDefault(i =>
            initial[i].Line is { Pair: second, Event.Path: leaf, IsPerFile: true, RecordEnd: not null }, -1);
        await UiWait.Rendered(runner, main, () => {
            if (!ReferenceEquals(initial, Rows()) || SettledRow() < 0) return false;
            var retry = ActivityClient.RetryRequest(memory.Reading.Page, memory.Reading.Retry)?.Action;
            Check.Require(retry == null && !Shows(main.Page, ClientText.Get(ClientKey.Retry)) && !Shows(main.Page, ClientText.Get(ClientKey.ActivityUnreadable)),
                "Warning on the new live page: " + (retry switch { ActivityRead.Older => "stale movement retry", ActivityRead.Retry => "marked log",
                    null => "working files", _ => retry.ToString() }));
            return true;
        });
        // A live update can restore the old position during layout. Select only after it finishes.
        const string renamed="renamed pair";
        bool Names(string name)
        {
            if (!ReferenceEquals(initial, Rows()) || List() is not { IsLayoutRequested: false } list) return false;
            int row = SettledRow();
            if (row < 0) return false;
            if (list.GetChildAt(row - list.FirstVisiblePosition)?.FindViewById<TextView>(Resource.Id.row_pair) is { IsShown: true } label)
                return label.Text == name;
            list.SetSelection(row);
            return false;
        }
        await UiWait.Rendered(runner,main,()=>Names(second),"the row of the second pair on the screen");
        await fixture.Call("pair.update",new PairUpdate(second,Name:renamed));
        await UiWait.Rendered(runner,main,()=>ReferenceEquals(initial,Rows()) &&
            Enumerable.Range(0,initial!.Count).Where(i=>initial[i].Line.Pair==second).All(i=>initial[i].PairName==renamed) && Names(renamed),"renamed pair");
    }
    /// <summary>Closes what a failed case left in front of the page: a question, a menu or another page. Each window gets one Back, so none reaches the page itself.</summary>
    internal static Task CloseLeft(Instrumentation runner, Main? main) => StageLimit.Run("the page is in front again", async token => {
        View? front = null, sent = null;
        bool done = false;
        while (true) {
            token.ThrowIfCancellationRequested();
            runner.RunOnMainSync(() => {
                done = main == null || main.HasWindowFocus || main.IsFinishing || main.IsDestroyed;
                front = WindowInspector.GlobalWindowViews.FirstOrDefault(v => v.HasWindowFocus);
            });
            if (done) return;
            if (front == null || front == sent) { await Task.Yield(); continue; }
            sent = front;
            StageLimit.Block("Back closes what is in front", () => { runner.SendKeyDownUpSync(Keycode.Back); return true; });
        }
    });

    internal static async Task Overlay(ConvergenceTests runner, TestHost fixture)
    {
        using var intent = new Intent(runner.TargetContext!, typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        Main main = null!;
        Notices notices = null!;
        Task Step(Action step) { runner.RunOnMainSync(step); return Task.CompletedTask; }
        try
        {
            await runner.Run("Main with the seeded notice", async () => {
                main = UiWait.Start<Main>(runner, intent);
                var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var root = main.Window!.DecorView;
                void Layout(object? sender, EventArgs args)
                {
                    if (main.Pairs.Any(p => p.Notices > 0)) rendered.TrySetResult();
                }
                runner.RunOnMainSync(() => { root.ViewTreeObserver!.GlobalLayout += Layout; Layout(null, EventArgs.Empty); });
                try { await StageLimit.Run("Main shows the seeded notice", token => rendered.Task.WaitAsync(token)); }
                finally { runner.RunOnMainSync(() => root.ViewTreeObserver!.GlobalLayout -= Layout); }
                // A fresh Main may also have its own first-run setup in front of the toolbar: Android 13 and later ask a question first, then come the steps.
                foreach (var answer in new[] { global::Android.Resource.Id.Button2, Resource.Id.sheet_close }) {
                    runner.RunOnMainSync(() => Visible().LastOrDefault(v => v.Id == answer)?.PerformClick());
                    UiWait.Rest(runner);
                }
            }, () => CloseLeft(runner, main),
                (nameof(HomeHistory), () => HomeHistory(runner, main, fixture)),
                (nameof(HistoryMemoryTests.HomeRecovers), () => HistoryMemoryTests.HomeRecovers(runner, main, fixture)),
                (nameof(HomeHistoryReaderTests.DamagedLogIsReadOnce), () => HomeHistoryReaderTests.DamagedLogIsReadOnce(runner, main, fixture)),
                (nameof(HistoryMemoryTests.RemovedPairResetsChoice), () => HistoryMemoryTests.RemovedPairResetsChoice(runner, main, fixture)),
                (nameof(HistoryMemoryTests.GoneBookmarkOpensAgain), () => HistoryMemoryTests.GoneBookmarkOpensAgain(runner, main, fixture)),
                (nameof(HistoryMemoryTests.WaitingScrollTakesTheNewPlace), () => HistoryMemoryTests.WaitingScrollTakesTheNewPlace(runner, main, fixture)),
                (nameof(HistoryMemoryTests.PlaceReturnsOnce), () => HistoryMemoryTests.PlaceReturnsOnce(runner, main, fixture)),
                (nameof(HistoryMemoryTests.LostHostReturns), () => HistoryMemoryTests.LostHostReturns(runner, main, fixture)),
                (nameof(HistoryMemoryTests.WarningEndsWithItsFailure), () => HistoryMemoryTests.WarningEndsWithItsFailure(runner, main, fixture)),
                (nameof(HistoryFeedTests.Rows), () => HistoryFeedTests.Rows(runner, main)),
                (nameof(HistoryFeedTests.Days), () => Step(() => HistoryFeedTests.Days(main))),
                (nameof(KeptVersion), () => Step(() => KeptVersion(main))),
                (nameof(KeptVersionSent), () => KeptVersionSent(runner, main)),
                (nameof(RefusedNameRenamed), () => RefusedNameRenamed(runner, main)),
                (nameof(AppearanceTests), () => AppearanceTests.Run(runner, main, fixture)),
                (nameof(Peers), () => Step(() => Peers(main))),
                (nameof(LiveNotices), () => LiveNotices(runner, main, fixture)),
                (nameof(PauseEnds), () => PauseEnds(runner, main)),
                (nameof(OffEntry), () => OffEntry(runner, main)),
                (nameof(Notices), async () => {
                    notices = new Notices(main);
                    await OnScreen(runner, notices.Show, "notice overlay loaded");
                    runner.RunOnMainSync(() => Check.Require(notices.overlay.IsShowing && notices.filter.Reasons.Single().Count == 1, nameof(Notices)));
                }),
                (nameof(DeepPairFolders), () => Step(() => DeepPairFolders(main))),
                (nameof(LargeHomeSummary), () => Step(() => LargeHomeSummary(main))),
                (nameof(SummaryCases), () => Step(() => SummaryCases(main))),
                (nameof(RestoreIgnored), async () => {
                    runner.RunOnMainSync(() => Check.Require(notices?.overlay?.IsShowing == true, "not run, because the notice overlay is not open"));
                    await RestoreIgnored(runner, main, notices);
                    runner.RunOnMainSync(notices.overlay.Dismiss);
                }),
                (nameof(FolderPickerTests.Account), () => FolderPickerTests.Account(runner, main)),
                (nameof(ExportScreenTests), () => ExportScreenTests.Cancel(runner, main)),
                (nameof(FolderSettingsTests.Editor), () => FolderSettingsTests.Editor(runner, main, fixture)),
                (nameof(ShellNavigationTests), () => ShellNavigationTests.Run(runner, main, fixture)),
                (string.Join(", ", nameof(PairCardTests), nameof(HealthScreenTests), nameof(AllPairsActivity)), () => Cards(runner, main, intent, fixture)),
                (nameof(FilesPageTests), () => FilesPageTests.Run(runner)),
                (nameof(ShownDeviceTests), () => ShownDeviceTests.Run(runner)),
                (nameof(ShownPagesTests), () => ShownPagesTests.Run(runner)));
        }
        finally { runner.RunOnMainSync(() => main?.Finish()); }
    }

    // These share a Main of their own.
    private static async Task Cards(ConvergenceTests runner, Main before, Intent intent, TestHost fixture)
    {
        Main cards = null!;
        try
        {
            await runner.Run("Main for the pair cards", async () => {
                // The last case of the shell replaces the page before. When the shell failed earlier that page is still there, and Android would only bring it to the front.
                runner.RunOnMainSync(before.Finish);
                cards = UiWait.Start<Main>(runner, intent);
                cards = await ShellNavigationTests.LivingMain(runner, cards, current => current.Page.IsShown, "the page for the pair cards");
            }, () => CloseLeft(runner, cards),
                (nameof(PairCardTests), () => PairCardTests.Run(runner, cards, fixture)),
                (nameof(HealthScreenTests), () => HealthScreenTests.Run(runner, fixture)),
                (nameof(AllPairsActivity), () => AllPairsActivity(runner, cards, fixture)));
        }
        finally { runner.RunOnMainSync(() => cards?.Finish()); }
    }
}
