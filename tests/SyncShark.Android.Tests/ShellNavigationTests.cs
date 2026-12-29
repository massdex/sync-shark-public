using Android.App;
using Android.Content.Res;
using Android.Views;
using Android.Views.Inspectors;
using Android.Widget;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Connections = SyncShark.Dropbox.Connections;
using Orientation = Android.Widget.Orientation;

namespace SyncShark.Android.Tests;

/// <summary>Drives the visible shell against the service fixture; no product navigation hooks.</summary>
internal static class ShellNavigationTests
{
    private const string EventFile = "example.txt";
    internal static void SeedRun(TestHost host,string pair)
    {
        var files=new LogFiles(); var id=ResourceNames.NewId();
        var path=files.Resolve(host.Disk.State,pair,id)!;
        var run=new RunHistory(RunHistory.Repair,LogLine.Requested,DateTimeOffset.UtcNow,RunHistory.Completed);
        using (var log=new RunLog(files,path,SettingsParser.Load().LogBufferCharacters)) {
            log.Line(LogLine.Of(nameof(RunEventKind.Effect),nameof(Op.Upload),EventFile,"","")); log.Line(run.Line());
        }
        // A closed file can have a coarser timestamp than the run it contains.
        File.SetLastWriteTimeUtc(path,DateTimeOffset.FromUnixTimeSeconds(run.Start.ToUnixTimeSeconds()).UtcDateTime);
    }
    internal static async Task Run(Instrumentation runner,Main main,TestHost host)
    {
        Check.Require(ClientText.Get(ClientKey.LocalDeviceNoun)=="phone" && ClientText.Get(ClientKey.LocalRecoveryBin)=="bin", "Incorrect Android device words");
        Check.Require(Text.All[TextKey.InfoNewestRemoteWon]=="The newer Dropbox version was used. The previous phone version is in the bin, unless it was online-only.", "Incorrect Android platform template");
        Check.Require(Text.Get(TextKey.ReadLocalFailed,(TextArg.Path,"{0}"),(TextArg.Message,"{1}"))=="Could not read {0} on this phone. {1}", "Argument braces were reinterpreted");
        Check.Require(Text.Get(TextKey.FailNameForbidden)=="Android cannot use this name. Rename it to sync it." &&
            Text.Get(TextKey.FailNameForbiddenRenamed,(TextArg.Path,"a/x:.txt"))=="Renamed in Dropbox to a/x:.txt, a name Android cannot use. The phone copy keeps its old name until the name is fixed in Dropbox.",
            "A name-refusal text did not name Android");
        runner.RunOnMainSync(() => FoundationTests.Rows(main));
        runner.RunOnMainSync(() => ActivityIconTests.Run(main));
        runner.RunOnMainSync(() => { RowFacts(main); PageFrame(main); OneChoice(main); ManyChoices(main); QuestionButtons(main); MenuEntries(main); LargeMenu(main); LongName(main); NothingToShow(main); });
        await Undo(runner,main);
        Check.Require(ScreenHost.DisplayRefusal(new(ApiResult.Failed,Reason:EventFile))==EventFile && ScreenHost.DisplayRefusal(new(ApiResult.Partial,Reason:EventFile))==null &&
            ScreenHost.DisplayRefusal(new(ApiResult.NotReady,Reason:EventFile))==null &&
            ScreenHost.DisplayRefusal(new(ApiResult.Failed,Reason:RepairPair.MemberEnded))==null,nameof(ScreenHost.DisplayRefusal));
        await FoundationTests.RemovedAnchor(runner,main);
        await TargetedFilters(runner,main);
        LeavingActivityReleasesSearch(runner,main);
        EnteringPairsClearsMessage(runner,main);
        await HomeChangesLink(runner,main);
        await HomeScopeLink(runner,main);
        await UnknownNotices(runner,main);
        await PairPlaces(runner,main);
        await RepairAll(runner,main);
        await ChangedList(runner,main);
        await RetryAllAble(runner,main,host);
        await RetryRowAble(runner,main);
        await ZeroNotices(runner,main);
        await DirtyEditor(runner,main);
        await RunBack(runner,main);
        await OlderDay(runner,main);
        await BinSize(runner,main);
        await PauseAll(runner,main);
        await Theme(runner,main);
    }
    private static void RowFacts(Main main)
    {
        var row=ListRow.Create(main.Page);ListRow.Bind(row,null,EventFile,"detail");
        View Part(int id)=>row.FindViewById(id)!;
        ListRow.Facts(row,"pair","10:24",null);
        Check.Require(((LinearLayout.LayoutParams)Part(Resource.Id.row_facts).LayoutParameters!).Gravity==GravityFlags.CenterVertical &&
            Part(Resource.Id.row_size).Visibility==ViewStates.Gone && Part(Resource.Id.row_state).Visibility==ViewStates.Gone,"A time without a size stands in the middle");
        ListRow.Facts(row,"pair","10:24","1 KB");
        var separator=main.GetString(Resource.String.row_separator);
        Check.Require(row.ContentDescription==string.Join(separator,EventFile,"detail","pair","10:24","1 KB"),"A row says each fact once: "+row.ContentDescription);
        ListRow.Progress(row,.5); var bar=(ProgressBar)Part(Resource.Id.row_progress);
        Check.Require(bar.Visibility==ViewStates.Visible && bar.Progress==bar.Max/2,nameof(ListRow.Progress));
        ListRow.Progress(row,null); Check.Require(bar.Visibility==ViewStates.Gone,nameof(ListRow.Progress));
        var config=new Configuration(main.Resources!.Configuration){FontScale=1.3f};
        using var context=new ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        row=ListRow.Create(new LinearLayout(context));ListRow.Bind(row,null,EventFile,"detail");
        // A recycled row is bound more than once.
        foreach(var _ in new int[2]) ListRow.Facts(row,"pair","10:24","1 KB");
        Check.Require(Part(Resource.Id.row_facts).Parent==Part(Resource.Id.row_last) && row.FindViewById<TextView>(Resource.Id.row_time)!.Text==string.Join(separator,"10:24","1 KB") &&
            Part(Resource.Id.row_size).Visibility==ViewStates.Gone,"At large text the time and the size stand on the last line");
    }
    private static void MenuEntries(Main main)
    {
        int taps=0; var menu=ChoiceMenu.Sheet(main,EventFile);
        ChoiceMenu.Add(menu,"signed",GlyphPaths.Pause,()=>taps++); ChoiceMenu.Add(menu,"plain",null,()=>{},"hint"); ChoiceMenu.Add(menu,"off",GlyphPaths.Stop,()=>{},enabled:false);
        var body=Laid(menu); View head=body.GetChildAt(0)!,signed=body.GetChildAt(1)!,plain=body.GetChildAt(2)!;
        Check.Require(MenuName(body)==EventFile && Entries(body).SequenceEqual([("signed",true),("plain",true),("off",false)]),"A menu holds "+MenuName(body)+": "+string.Join(", ",Entries(body)));
        Check.Require(UiWait.Tree(head).Where(v=>v.Clickable).Select(v=>v.Id).SequenceEqual([Resource.Id.sheet_close]) && !head.PerformClick(),"The name of a menu can be chosen");
        var hint=plain.FindViewById<TextView>(Resource.Id.row_detail)!;
        Check.Require(hint.Text=="hint" && hint.Visibility==ViewStates.Visible && VisualHome.Fits(hint) && signed.FindViewById(Resource.Id.row_detail)!.Visibility==ViewStates.Gone,"The hint of an entry is not shown, or stands at another one");
        // The sign of an entry is shown in its row; a missing one keeps its place, so that all labels start at one line.
        var signIcon=signed.FindViewById(Resource.Id.row_icon)!; var plainIcon=plain.FindViewById(Resource.Id.row_icon)!;
        Check.Require(signIcon.Visibility==ViewStates.Visible && plainIcon.Visibility==ViewStates.Invisible,"A sign is shown on its entry, and a missing sign keeps its place: "+signIcon.Visibility+" and "+plainIcon.Visibility);
        // Where the words of a row begin: the text column holds them from its start, at the left where one reads from left to right and at the right where one reads from right to left.
        bool rtl=signed.LayoutDirection==global::Android.Views.LayoutDirection.Rtl;
        int Start(View row) { var words=row.FindViewById(Resource.Id.row_title)!; var column=(View)words.Parent!; return row.Left+column.Left+(rtl ? words.Right : words.Left); }
        Check.Require(Start(signed)==Start(plain) && (rtl ? Start(signed)<=signed.Left+signIcon.Left : Start(signed)>=signed.Left+signIcon.Right) && signIcon.Width>0,"Labels start at "+Start(signed)+" and "+Start(plain));
        Check.Require(signed.PerformClick() && taps==1,"An entry does its action once");
    }
    // Lays a menu out as wide as a narrow phone, and at most as high as given; gives what holds its name and its entries.
    private static ViewGroup Laid(Dialog menu,int? height=null)
    {
        var body=menu.FindViewById<ViewGroup>(Resource.Id.sheet_body)!; var panel=(View)body.Parent!.Parent!;
        float density=body.Resources!.DisplayMetrics!.Density; int width=(int)(360*density);
        panel.Measure(View.MeasureSpec.MakeMeasureSpec(width,MeasureSpecMode.Exactly),height is {} low ? View.MeasureSpec.MakeMeasureSpec((int)(low*density),MeasureSpecMode.AtMost) : View.MeasureSpec.MakeMeasureSpec(0,MeasureSpecMode.Unspecified));
        panel.Layout(0,0,width,panel.MeasuredHeight);
        return body;
    }
    /// <summary>At text size 1.5 on a narrow and low screen the last action below a name of 240 letters can be scrolled into view.
    /// Would notice a name that takes the whole height, so that no action has room.</summary>
    private static void LongName(Main main)
    {
        var config=new Configuration(main.Resources!.Configuration){FontScale=1.5f};
        using var context=new ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        var menu=ChoiceMenu.Sheet(context,new string('W',240));
        foreach(var label in new[]{"first","last"}) ChoiceMenu.Add(menu,label,null,()=>{});
        var body=Laid(menu,360); var scroll=(View)body.Parent!; var last=body.GetChildAt(body.ChildCount-1)!;
        scroll.ScrollTo(0,body.Height);
        Check.Require(last.Height>0 && last.Top>=scroll.ScrollY && last.Bottom<=scroll.ScrollY+scroll.Height,"The last action stands at "+last.Top+" to "+last.Bottom+", in view are "+scroll.Height+" from "+scroll.ScrollY);
    }
    /// <summary>At text size 1.5 on a narrow phone the longest entries of the menus and their hints show all their words.
    /// Would notice an entry or a hint that is held to one line, so that two actions look the same or a hint loses what still happens.</summary>
    private static void LargeMenu(Main main)
    {
        var config=new Configuration(main.Resources!.Configuration){FontScale=1.5f};
        using var context=new ContextThemeWrapper(main.CreateConfigurationContext(config),Resource.Style.ShellTheme);
        var menu=ChoiceMenu.Sheet(context,EventFile);
        foreach(var (label,hint) in new (ClientKey,ClientKey?)[]{(ClientKey.ConfirmKeepRoots,null),(ClientKey.ConfirmResetRoots,null),(ClientKey.ConfirmKeepRootsTitle,null),(ClientKey.ConfirmResetRootsTitle,null),
            (ClientKey.DuplicatePairFields,null),(ClientKey.NoticeIgnore,ClientKey.IgnoreHint),(ClientKey.NoticeMuteFile,ClientKey.MuteHint)})
            ChoiceMenu.Add(menu,ClientText.Get(label),null,()=>{},hint is {} more ? ClientText.Get(more) : null);
        var words=UiWait.Tree(Laid(menu)).OfType<TextView>().Where(v=>!string.IsNullOrEmpty(v.Text)).ToArray();
        Check.Require(words.Length==10 && words.All(VisualHome.Fits),"Cut off in a menu: "+string.Join(" | ",words.Where(v=>!VisualHome.Fits(v)).Select(v=>v.Text)));
    }
    private static void NothingToShow(Main main)
    {
        int taps=0; var page=new FrameLayout(main);
        var view=EmptyState.Show(page,"nothing",action:"go",act:()=>taps++);
        Check.Require(view.Parent==page && view.FindViewById<TextView>(Resource.Id.empty_text)!.Text=="nothing" && view.FindViewById(Resource.Id.empty_hint)!.Visibility==ViewStates.Gone &&
            view.FindViewById(Resource.Id.empty_action)!.PerformClick() && taps==1,nameof(EmptyState));
    }
    private static async Task Undo(Instrumentation runner,Main main)
    {
        int taps=0; runner.RunOnMainSync(()=>main.Say(EventFile,nameof(Undo),()=>taps++));
        Button? action=null;
        await UiWait.Rendered(runner,main,()=>(action=UiWait.Tree(main.Window!.DecorView).OfType<Button>().FirstOrDefault(b=>b.IsShown && b.Text==nameof(Undo)))!=null,nameof(main.Say));
        runner.RunOnMainSync(()=>Check.Require(action!.PerformClick() && taps==1,nameof(Undo)));
    }
    private static void OneChoice(Main main)
    {
        int changes=0; var form=new LinearLayout(main){Orientation=Orientation.Vertical};
        var choice=new EditorChoice(main,form,"kind",["First","Second"],1); choice.Changed+=()=>changes++;
        var value=form.FindViewById<TextView>(Resource.Id.choice_input)!; var options=(ViewGroup)form.FindViewById(Resource.Id.choice_options)!;
        Check.Require(choice.Index==1 && value.Text=="Second" && options.Visibility==ViewStates.Gone,"A choice starts closed with its present value");
        form.FindViewById(Resource.Id.choice_head)!.PerformClick(); Check.Require(options.Visibility==ViewStates.Visible && ((CheckedTextView)options.GetChildAt(1)!).Checked,"A choice opens in place");
        options.GetChildAt(0)!.PerformClick(); Check.Require(choice.Index==0 && value.Text=="First" && changes==1 && options.Visibility==ViewStates.Gone,"A tap chooses and closes");
    }
    private static void PageFrame(Main main)
    {
        int taps=0; var bar=main.FindViewById(Resource.Id.page_actions)!;
        main.Actions((ClientText.Get(ClientKey.Cancel),()=>taps++,false,true),(ClientText.Get(ClientKey.Save),()=>taps++,true,false));
        var buttons=UiWait.Tree(bar).OfType<Button>().ToArray();
        Check.Require(bar.Visibility==ViewStates.Visible && buttons.Length==2 && !buttons[1].Enabled && buttons[0].PerformClick() && taps==1,nameof(main.Actions));
        main.Actions();
        Check.Require(bar.Visibility==ViewStates.Gone && !UiWait.Tree(bar).OfType<Button>().Any(),"An empty bar stays");
    }
    private static void ManyChoices(Main main)
    {
        var form=new LinearLayout(main){Orientation=Orientation.Vertical};
        var chosen=EditorChoice.Many(main,form,"kinds",[("a","First"),("b","Second")],new HashSet<string>());
        var value=form.FindViewById<TextView>(Resource.Id.choice_input)!; var options=(ViewGroup)form.FindViewById(Resource.Id.choice_options)!;
        Check.Require(value.Text==main.GetString(Resource.String.all_choices) && options.Visibility==ViewStates.Gone,"An empty set means all");
        form.FindViewById(Resource.Id.choice_head)!.PerformClick(); options.GetChildAt(1)!.PerformClick();
        Check.Require(options.Visibility==ViewStates.Visible && value.Text=="Second" && chosen().SetEquals(["b"]),"A choice gives its ID");
        options.GetChildAt(1)!.PerformClick(); Check.Require(chosen().Count==0,"A second tap takes the choice back");
    }
    private static void QuestionButtons(Main main)
    {
        var sheet=DetailSheet.Confirmation(main).SetNegativeButton("no",(_,_)=>{}).SetPositiveButton("yes",(_,_)=>{},danger:true).Dialog;
        var actions=(ViewGroup)sheet.FindViewById(Resource.Id.sheet_actions)!; var action=(Google.Android.Material.Button.MaterialButton)actions.GetChildAt(0)!;
        Check.Require(action.Text=="yes" && action.Icon!=null && action.CurrentTextColor==Google.Android.Material.Color.MaterialColors.GetColor(main,Resource.Attribute.colorError,nameof(QuestionButtons)) &&
            global::Android.Graphics.Color.GetAlphaComponent(action.BackgroundTintList?.DefaultColor ?? 0)==0,"A button that removes a copy has red words, the bin sign and no fill, and stands on top");
        Check.Require(sheet.FindViewById<ImageView>(Resource.Id.sheet_sign)!.ImageTintList?.DefaultColor==action.CurrentTextColor,"The title of such a question has the red bin");
        sheet.Dispose();
    }
    // The page of this screen: a second one would share its history and cancel the read that it waits for.
    private static HistoryPage History(Main main)=>(HistoryPage)typeof(Main).GetField("history",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(main)!;
    private static async Task TargetedFilters(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        // All in one step: the next status of the host takes this pair back, because the host does not have it.
        runner.RunOnMainSync(()=>{
            var history=History(main);
            history.Target(nameof(TargetedFilters),nameof(SeedRun),true); history.Filters();
            Choose(ClientKey.ActivityPeriod,ClientText.Get(ClientKey.Today));
            var fields=FilterViews().ToArray();
            fields.OfType<EditText>().Single().Text=EventFile;
            fields.OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick();
            Check.Require(history.PairId==nameof(TargetedFilters) && history.Period==ActivityFilter.Today && history.Search==EventFile &&
                history.Scope?.Matches(nameof(SeedRun)+"/"+EventFile)==true && !history.Scope.Matches(EventFile),nameof(TargetedFilters));
        });
    }
    // Opens a choice trigger and selects one label from the menu it shows.
    internal static void Pick(Instrumentation runner,Func<View?> trigger,string label)
    {
        runner.RunOnMainSync(()=>Check.Require(trigger()!.PerformClick(),label));UiWait.Rest(runner);
        Press(runner,label);
    }
    // Selects one label from the menu that is open.
    internal static void Press(Instrumentation runner,string label)
    {
        runner.RunOnMainSync(()=>{
            if(OpenMenu() is {} menu) {
                int entry=Enumerable.Range(1,menu.ChildCount-1).Single(i=>menu.GetChildAt(i)!.FindViewById<TextView>(Resource.Id.row_title)!.Text==label);
                Check.Require(menu.GetChildAt(entry) is {Enabled:true} row && row.PerformClick(),label);
                return;
            }
            var list=Choices()!;
            int position=Enumerable.Range(0,list.Count).Single(i=>list.GetItemAtPosition(i)?.ToString()==label);
            Check.Require(list.PerformItemClick(list.GetChildAt(position-list.FirstVisiblePosition),position,list.GetItemIdAtPosition(position)),label);
        });
        UiWait.Rest(runner);
    }
    // The list of the menu that is open at its trigger; null while none is shown. For use on the main thread.
    private static ListView? Choices()=>WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<ListView>().LastOrDefault(v=>v.IsShown);
    // Opens a choice trigger with exactly these choices, looks at the link and the mark of each, and selects the current one again.
    internal static async Task Entries(Instrumentation runner,Main main,Func<View?> trigger,bool linked,string current,params string[] others)
    {
        runner.RunOnMainSync(()=>Check.Require(trigger()!.PerformClick(),current));
        await UiWait.Rendered(runner,main,()=>Choices() is {IsLayoutRequested:false} shown && shown.ChildCount==others.Length+1,"all choices beside "+current);
        runner.RunOnMainSync(()=>{
            using var link=ActivityIcon.Sign(main,GlyphPaths.Link);
            var list=Choices()!;
            var labels=Enumerable.Range(0,list.Count).Select(i=>list.GetItemAtPosition(i)!.ToString()).ToArray();
            Check.Require(labels.Order().SequenceEqual(others.Append(current).Order()),"the choices are "+string.Join(", ",labels));
            foreach(var (i,label) in labels.Index()) {
                var parts=UiWait.Tree(list.GetChildAt(i)!).Where(v=>v.IsShown).ToArray();
                Check.Require(parts.OfType<ImageView>().Any(v=>v.Drawable is global::Android.Graphics.Drawables.BitmapDrawable sign && link.Bitmap!.SameAs(sign.Bitmap))==linked,"the link at the entry "+label);
                Check.Require(parts.OfType<CompoundButton>().Any(b=>b.Checked)==(label==current),"the mark at the entry "+label);
            }
        });
        Press(runner,current);
    }
    private static void LeavingActivityReleasesSearch(Instrumentation runner,Main main)
    {
        runner.SetInTouchMode(true);
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        UiWait.Rest(runner);
        runner.RunOnMainSync(()=>{
            Check.Require(!UiWait.Tree(main.Page).OfType<EditText>().Any(),nameof(ClientKey.ActivitySearch));
            main.FindViewById(Resource.Id.activity_filter)!.PerformClick();
        });
        UiWait.Rest(runner);
        runner.RunOnMainSync(()=>{
            var search=FilterViews().OfType<EditText>().Single();
            Check.Require(search.RequestFocus() && search.HasFocus,nameof(EditText.RequestFocus));
            FilterViews().OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ClearFilters)).PerformClick();
            main.Navigation.SelectedItemId=Resource.Id.tab_home;
            Check.Require(main.CurrentFocus!=search,nameof(LeavingActivityReleasesSearch));
        });
    }
    private static IEnumerable<View> FilterViews()=>WindowInspector.GlobalWindowViews.Where(root=>root.IsShown).Select(UiWait.Tree)
        .Single(views=>views.Any(v=>Names(v,ClientKey.ActivityShow)));
    private static bool Names(View view,ClientKey choice)=>view.Id==Resource.Id.choice_box && view.FindViewById<TextView>(Resource.Id.choice_label)!.Text==ClientText.Get(choice);
    // For use on the main thread.
    private static void Choose(ClientKey choice,string value)=>Check.Require(
        UiWait.Tree(FilterViews().Single(v=>Names(v,choice))).OfType<CheckedTextView>().Single(v=>v.Text==value).PerformClick(),value);
    private static void EnteringPairsClearsMessage(Instrumentation runner,Main main)
    {
        runner.RunOnMainSync(()=>{
            main.Message(nameof(EnteringPairsClearsMessage));
            var strip=main.FindViewById<TextView>(Resource.Id.screen_message)!;
            Check.Require(strip.Visibility==ViewStates.Visible && strip.PaddingStart==main.Resources!.GetDimensionPixelSize(Resource.Dimension.shell_gutter),nameof(Resource.Id.screen_message));
            main.Navigation.SelectedItemId=Resource.Id.tab_pairs;
            Check.Require(strip.Visibility==ViewStates.Gone && string.IsNullOrEmpty(strip.Text),nameof(EnteringPairsClearsMessage));
        });
    }
    private static async Task HomeChangesLink(Instrumentation runner, Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_home);
        View? Uploads()=>main.Page.FindViewById(Resource.Id.home_uploads_row);
        await UiWait.Rendered(runner,main,()=>Uploads() is {} row && ListRow.Trailing(row).GetChildAt(0) is TextView { Text: "1" } &&
            main.Page.FindViewById<TextView>(Resource.Id.home_pair_picker)?.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.Pair),main.Pairs.Single().Definition.Name) &&
            main.Page.FindViewById<TextView>(Resource.Id.home_period_picker)?.TooltipText==ClientText.Get(ClientKey.Today) &&
            UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Text==EventFile),"all-pairs upload count");
        runner.RunOnMainSync(()=>{
            var headings=UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.card_title).Select(v=>v.Text);
            Check.Require(headings.SequenceEqual([main.GetString(Resource.String.home_sync_status),ClientText.Get(ClientKey.ActivityTab),ClientText.Get(ClientKey.HomeChangesToday),main.GetString(Resource.String.health_title)]),"Home card order");
            var toggle=main.Page.FindViewById(Resource.Id.home_health_toggle)!;
            var check=HealthChecks.Summary(main,HealthChecks.Read(main)).Fine;
            var detail=UiWait.Tree(main.Page).OfType<TextView>().Single(t=>t.Id==Resource.Id.row_title && t.Text==check);
            Check.Require(detail.IsShown && toggle.PerformClick() && !detail.IsShown && toggle.PerformClick() && detail.IsShown,"Health collapse and restore");
            Check.Require(Uploads()!.PerformClick(),"upload row click");
        });
        runner.RunOnMainSync(()=>{
            using var state=new global::Android.OS.Bundle(); runner.CallActivityOnSaveInstanceState(main,state);
            var route=state.GetBundle("history")!;
            Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_activity && route.GetString(nameof(HistoryPage.PairId))==null &&
                route.GetString(nameof(HistoryPage.Period))==ActivityFilter.Today &&
                route.GetStringArray(nameof(HistoryPage.Operations))!.SequenceEqual([nameof(ClientKey.FilterUpload)]),"all pairs, today, uploads only");
        });
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_home);
        var frame=main.FindViewById<FrameLayout>(Resource.Id.peer_frame)!;
        await Swipe(runner,main,Resource.Id.peer_frame,FoundationTests.Neighbours);
        await UiWait.Rendered(runner,main,()=>main.Navigation.SelectedItemId==Resource.Id.tab_pairs &&
            frame.GetChildAt(0) is NavigationPager pager && pager.ScrollX==pager.Width,"Home to Pairs swipe");
    }
    private static async Task HomeScopeLink(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_home);
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count>0 && main.Page.FindViewById(Resource.Id.home_pair_picker)!=null);
        var pair=main.Pairs[0].Definition;
        await Entries(runner,main,()=>main.Page.FindViewById(Resource.Id.home_pair_picker),true,pair.Name);
        Pick(runner,()=>main.Page.FindViewById(Resource.Id.home_period_picker),ClientText.Get(ClientKey.ActivityWeek));
        await Entries(runner,main,()=>main.Page.FindViewById(Resource.Id.home_period_picker),false,ClientText.Get(ClientKey.ActivityWeek),ClientText.Get(ClientKey.Today),ClientText.Get(ClientKey.ActivityMonth));
        runner.RunOnMainSync(()=>{
            Check.Require(main.Page.FindViewById(Resource.Id.home_pair_picker) is {} picker && picker.TooltipText==pair.Name && picker.Activated==main.Pairs.Count>1 &&
                main.Page.FindViewById(Resource.Id.home_period_picker)!.TooltipText==ClientText.Get(ClientKey.ActivityWeek) &&
                main.Page.FindViewById(Resource.Id.home_period_picker)!.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.ActivityPeriod),ClientText.Get(ClientKey.ActivityWeek)),"selected Home filters");
            main.Page.FindViewById(Resource.Id.home_open_recent)!.PerformClick();
            using var saved=new global::Android.OS.Bundle();runner.CallActivityOnSaveInstanceState(main,saved);
            Check.Require(main.Navigation.SelectedItemId==Resource.Id.tab_activity && saved.GetBundle("history")!.GetString(nameof(HistoryPage.PairId))==pair.Id,"recent history keeps pair scope");
        });
    }
    /// <summary>Drags the pager that is on the screen to its next page. Red at once when the drag moves nothing.</summary>
    private static async Task Swipe(Instrumentation runner,Activity activity,int frameId,Func<View,bool>? duringDrag = null)
    {
        // A page can be built anew at any time. So its frame is found, seen at rest and dragged in one step on the main thread.
        bool moved=false, held=false;
        await UiWait.Rendered(runner,activity,()=>{
            if (!activity.HasWindowFocus || activity.FindViewById<FrameLayout>(frameId) is not { IsLaidOut: true, IsLayoutRequested: false } frame ||
                frame.GetChildAt(0) is not NavigationPager { IsLaidOut: true } pager || pager.ScrollX!=pager.CurrentItem*pager.Width) return false;
            int rest=pager.ScrollX;
            Drag(frame,()=>{ moved=pager.ScrollX!=rest; held=duringDrag?.Invoke(frame) ?? true; });
            return true;
        },"a page at rest to swipe");
        Check.Require(moved,"The swipe did not move the page");
        Check.Require(held,nameof(FoundationTests.Neighbours));
    }
    private static void Drag(View frame,Action halfway)
    {
        // A non-fling must scroll past ViewPager's forward settle threshold (60% of a page).
        // Drag the available content width, excluding the system Back edges and the pager's edge slop.
        // Deliver each sample through the real view hierarchy before the next one: batched MOVE
        // events can otherwise leave the pager short of the settle threshold when UP arrives.
        int[] origin=new int[2]; frame.GetLocationInWindow(origin);
        var edges=frame.RootWindowInsets?.SystemGestureInsets;
        var slop=ViewConfiguration.Get(frame.Context!)!.ScaledEdgeSlop;
        float start=origin[0]+frame.Width-Math.Max(slop,edges?.Right ?? 0)-1;
        float finish=origin[0]+Math.Max(slop,edges?.Left ?? 0)+1;
        float middle=(start+finish)/2, y=origin[1]+frame.Height*.60f;
        var down=global::Android.OS.SystemClock.UptimeMillis();
        void Send(MotionEventActions action,float x) {
            using var motion=MotionEvent.Obtain(down,global::Android.OS.SystemClock.UptimeMillis(),action,x,y,0)!;
            frame.RootView!.DispatchTouchEvent(motion);
        }
        Send(MotionEventActions.Down,start);
        Send(MotionEventActions.Move,(start+middle)/2);
        Send(MotionEventActions.Move,middle);
        halfway();
        Send(MotionEventActions.Move,finish); Send(MotionEventActions.Up,finish);
    }
    /// <summary>Gives the screen these pairs without a request and without painting them. A lost status has failed, as in the app. For use on the main thread.</summary>
    internal static void Take(Main main,params PairInfo[]? pairs) =>
        typeof(ScreenActivity).GetProperty(nameof(main.Snapshot),System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.SetValue(main,main.Snapshot with {Items=pairs,Failed=pairs==null});
    /// <summary>Shows these pairs at once and without a request, until the next status of the host. For use inside one step on the main thread. Null stands for a status that was lost.</summary>
    internal static void Serve(Main main,params PairInfo[]? pairs)
    {
        Take(main,pairs); main.PairsChanged();
    }
    /// <summary>Home keeps the sign of the notices, grey and without an action, while their number is not known, and its name says so; a known number brings the action back, and none hides it. Red when an unknown number looks like no notices, stands as a word among the signs or keeps the red sign.</summary>
    private static async Task UnknownNotices(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_home);
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count>0 && main.Page.FindViewById(Resource.Id.home_notices)!=null,"Home with its pair");
        runner.RunOnMainSync(()=>{
            PairInfo[] before=[..main.Pairs];
            void Home(long? count,ViewStates seen,bool offered,string? name) {
                Serve(main,before[0] with {Notices=count});
                var button=main.Page.FindViewById<Google.Android.Material.Button.MaterialButton>(Resource.Id.home_notices)!;
                // The red of an error, or the grey that Material gives the button beside it when that is switched off: a translucent colour.
                int Ink(ColorStateList? tint)=>tint!.GetColorForState(button.GetDrawableState(),global::Android.Graphics.Color.Transparent);
                int ink=Ink(button.IconTint), wanted=offered ? Google.Android.Material.Color.MaterialColors.GetColor(main,Resource.Attribute.colorError,nameof(UnknownNotices))
                    : Ink(main.Page.FindViewById<Google.Android.Material.Button.MaterialButton>(Resource.Id.home_pause)!.IconTint);
                Check.Require(button.Visibility==seen && (seen==ViewStates.Gone || button.Enabled==offered && button.Icon!=null && string.IsNullOrEmpty(button.Text) && ink==wanted && (global::Android.Graphics.Color.GetAlphaComponent(ink)==byte.MaxValue)==offered && button.ContentDescription==name),
                    $"Home with {count?.ToString() ?? "unknown"} notices: {button.Visibility}, {button.Enabled}, {button.Text}, {ink:X8}, {button.ContentDescription}");
            }
            var unknown=ClientText.Get(ClientKey.UnknownCount);
            try {
                Home(null,ViewStates.Visible,false,string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.Notices),unknown));
                Home(2,ViewStates.Visible,true,ClientText.OpenNotices(2));
                Home(0,ViewStates.Gone,false,null);
            } finally { Serve(main,before); }
        });
    }
    /// <summary>The menu of a pair copies its folder on the phone and its Dropbox link and opens that link. Red when an entry takes the other side's folder or the short place that the row shows.</summary>
    private static async Task PairPlaces(Instrumentation runner,Main main)
    {
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
        View? Dots()=>UiWait.Tree(main.Page).FirstOrDefault(v=>v.Id==Resource.Id.pair_menu && v.IsShown);
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && main.Pairs.Count==1 && Dots()!=null,"the row of the only pair");
        var pair=main.Pairs[0].Definition; var link=DropboxFolderLink.Build(pair.RemoteRoot);
        await Copied(runner,main,()=>Pick(runner,Dots,ClientText.Format(ClientKey.CopyLocalPath,DeviceWords.Device)),pair.LocalRoot);
        await Copied(runner,main,()=>Pick(runner,Dots,ClientText.Get(ClientKey.CopyRemoteLink)),link);
        await Browsed(runner,main,()=>Pick(runner,Dots,ClientText.Get(ClientKey.OpenRemoteFolder)),link);
    }
    /// <summary>Repair All asks once for each pair that is not paused, only after the tap, and names every pair that failed. Red when it starts by itself, asks for a paused pair, can be tapped again while it runs, hides one of two failures or tells a success.</summary>
    private static async Task RepairAll(Instrumentation runner,Main main)
    {
        PairInfo[] before=[]; var host=main.Host; var sent=new List<string>(); var answer=new TaskCompletionSource();
        Button Action()=>UiWait.Tree(main.Page).OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.SyncAllNow));
        var strip=main.FindViewById<TextView>(Resource.Id.screen_message)!;
        PairInfo Named(string name,bool paused)=>before[0] with {Definition=before[0].Definition with {Id=name,Name=name,Rules=before[0].Definition.Rules with {Paused=paused}}};
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count!=0 && Action().IsShown,"Repair All above the pairs");
        try {
            runner.RunOnMainSync(()=>{
                before=[..main.Pairs];
                ScreensTests.Reach(main,new ScreenHost(main.Token,async(method,input,_,progress)=>{
                    if(input is not RepairPair repair) return await host.Request(method,input,progress);
                    sent.Add(repair.Id); await answer.Task;
                    return repair.Id switch {"refused"=>new(ApiResult.Refused,Reason:EventFile),"stopped"=>new(ApiResult.Cancelled),_=>new(ApiResult.Ok)};
                }));
                Serve(main);
                Check.Require(!Action().IsShown,"Repair All without a pair");
                main.Message(nameof(RepairAll)); Serve(main,Named("off",true));
                Check.Require(Action().IsShown && Action().Enabled && Action().PerformClick() && sent.Count==0 && Action().Enabled && strip.Visibility==ViewStates.Gone,"With every pair paused the tap asks for nothing and says nothing");
                Serve(main,Named("good",false),Named("refused",false),Named("off",true),Named("stopped",false));
                Check.Require(sent.Count==0,"A Repair started before the tap: "+string.Join(", ",sent));
                Check.Require(Action().PerformClick() && sent.SequenceEqual(["good","refused","stopped"]) && !Action().Enabled,"One tap asked for "+string.Join(", ",sent));
            });
            runner.RunOnMainSync(answer.SetResult);
            await UiWait.Rendered(runner,main,()=>Action().Enabled,"the end of all Repairs");
            runner.RunOnMainSync(()=>Check.Require(sent.Count==3 && strip.Visibility==ViewStates.Visible &&
                strip.Text==string.Join(System.Environment.NewLine,"refused: "+EventFile,"stopped: "+ClientText.Get(ClientKey.RunOutcomeStopped)),"The failures are told as "+strip.Text));
        } finally {
            answer.TrySetResult();
            runner.RunOnMainSync(()=>{ ScreensTests.Reach(main,host); if(before.Length!=0)Serve(main,before); main.Message(null); });
        }
    }
    /// <summary>An open list is read again when its pair changes while a load by hand runs, and after one that failed. The late answer to the older question never replaces the newer rows and brings no further question, the search stays, and an unchanged status reads nothing.
    /// Without a status the sheet asks for the pairs itself, page by page. Red when a read that was replaced meanwhile asks for the next page.</summary>
    private static async Task ChangedList(Instrumentation runner,Main main)
    {
        const string search="typed";
        var sheet=new Notices(main){search=search}; PairInfo[] before=[]; int asked=0; var searches=new List<string?>(); var real=main.Host;
        // Answers every question of one read with this row, once the gate is open; without a row the read fails.
        ScreenHost Answers(string? leaf,Task gate)=>new(main.Token,async(_,input,_,_)=>{
            asked++; searches.Add(((ItemList)input).Search);
            await gate;
            return leaf==null ? new(ApiResult.Failed) : new(ApiResult.Ok,new Page<ItemInfo>([new(leaf,nameof(TextKey.FailLocalInUse),Count:1)],null));
        });
        bool Shows(string leaf)=>sheet.RowsReady && UiWait.Tree(sheet.Sheet).OfType<TextView>().Any(v=>v.IsShown && v.Text==leaf);
        // The number of notices changes, and the sheet hears of it.
        void Changed(long count,ScreenHost host) { Serve(main,before[0] with {Notices=count}); sheet.PairsChanged(host); }
        var older=new TaskCompletionSource(); var newer=new TaskCompletionSource(); var held=new TaskCompletionSource();
        try {
            await ScreensTests.OnScreen(runner,sheet.Show,"an open list");
            Task manual=null!;
            runner.RunOnMainSync(()=>{
                main.CurrentNotices=null; // Only this test tells the sheet about a change.
                before=[..main.Pairs];
                Serve(main,before[0] with {Notices=5});
                manual=sheet.Load(host:Answers("older",older.Task));
                Check.Require(!sheet.RowsReady && asked==1,"The load by hand does not wait for its answer");
                Changed(6,Answers("newer",newer.Task));
                Check.Require(asked==2,"A change during a load by hand was not read");
                sheet.PairsChanged(Answers("again",Task.CompletedTask));
                Check.Require(asked==2,"The status that is being read was read twice");
                newer.SetResult();
            });
            await UiWait.Rendered(runner,main,()=>Shows("newer"),"the rows of the change");
            int settled=0;
            runner.RunOnMainSync(()=>{ settled=asked; older.SetResult(); });
            await StageLimit.Run("the end of the older load",token=>manual.WaitAsync(token));
            runner.RunOnMainSync(()=>{
                Check.Require(Shows("newer") && !Shows("older"),"The late answer replaced the newer rows");
                Check.Require(asked==settled,"The replaced load went on asking: "+(asked-settled));
            });
            await ScreensTests.OnScreen(runner,()=>{ Serve(main,before[0] with {Notices=6}); return sheet.Load(host:Answers(null,Task.CompletedTask)); },"a load that fails");
            runner.RunOnMainSync(()=>{
                Check.Require(!sheet.RowsReady,"The failed load shows its rows as read");
                Serve(main,before[0] with {Notices=6}); int failed=asked;
                sheet.PairsChanged(Answers("again",Task.CompletedTask));
                Check.Require(asked==failed,"An unchanged status repeated the failed load");
                Changed(7,Answers("after",Task.CompletedTask));
            });
            await UiWait.Rendered(runner,main,()=>Shows("after"),"the rows after a failed load");
            int pages=0;
            runner.RunOnMainSync(()=>{
                ScreensTests.Reach(main,new ScreenHost(main.Token,async(method,input,_,progress)=>{
                    if(input is not PageFrom) return await real.Request(method,input,progress);
                    bool first=++pages==1; await held.Task;
                    return new(ApiResult.Ok,new Page<PairInfo>([before[0]],first ? "next" : null));
                }));
                Take(main,null);
                manual=sheet.Load();
                Check.Require(!sheet.RowsReady && pages==1,"The load without a status did not ask for the pairs: "+pages);
                Changed(8,Answers("newest",Task.CompletedTask));
            });
            await UiWait.Rendered(runner,main,()=>Shows("newest"),"the rows of the status that arrived");
            runner.RunOnMainSync(held.SetResult);
            await StageLimit.Run("the end of the load without a status",token=>manual.WaitAsync(token));
            runner.RunOnMainSync(()=>Check.Require(pages==1 && Shows("newest"),"The replaced load asked for "+pages+" pages of the pairs"));
            Check.Require(sheet.search==search && searches.All(s=>s==search),"The typed search was lost: "+string.Join(", ",searches));
        } finally {
            older.TrySetResult(); newer.TrySetResult(); held.TrySetResult();
            runner.RunOnMainSync(()=>{ ScreensTests.Reach(main,real); sheet.overlay?.Dismiss(); if(before.Length!=0)Serve(main,before); });
        }
    }
    /// <summary>Four pairs with 1, 2, 4 and 8 notices: one runs, one stopped with its own notice, one is paused and one waits for the network. Retry All counts, asks for and sends the first two alone, and Ignore All keeps all four.
    /// Only the status says so: the host has these pairs with their notices and would take a Retry for each, so its rows show every pair that was sent.
    /// With only the last two Retry All is visible and grey, and after they resume it is back without a new read of the list. Would notice a pair that is counted but not sent, one that is sent but not counted, an entry that is hidden, and a state that is taken from the rows.</summary>
    private static async Task RetryAllAble(Instrumentation runner,Main main,TestHost host)
    {
        PairInfo[] pairs=[]; NoticeRows.Target[] targets=[]; var sheet=new Notices(main); var added=new List<string>();
        // The pairs whose notices the host has made due; those of the others are as they were recorded.
        async Task<string[]> Sent() {
            var sent=new List<string>();
            foreach(var (pair,item) in targets) {
                string id=pair.Definition.Id;
                var page=ScreenHost.Value<Page<ItemInfo>>(await host.Call(ScreenHost.Method(nameof(ItemList)),new NoticeFilter().Page(id,false,null,null)));
                var rows=page.Items.Where(row=>row.Path!=null).ToArray();
                bool due=rows.All(row=>row.Attempts==0 && row.NextRetryMs<long.MaxValue);
                Check.Require(rows.Length==item.Count && (due || rows.All(row=>row.Attempts==1 && row.NextRetryMs==long.MaxValue)),"The notices of "+id+" are lost or only partly sent");
                if(due)sent.Add(id);
            }
            return [..sent];
        }
        // The menu for all of these rows while the status holds these pairs, with its two entries.
        async Task Menu(NoticeRows.Target[] rows,PairInfo[] status,int retry,int ignore,string step) {
            runner.RunOnMainSync(()=>{ Serve(main,status); sheet.scope=rows; new Screens.NoticeActions(main,sheet).Menu(sheet.overlay.FindViewById(Resource.Id.notice_close)!,null); });
            await UiWait.Rendered(runner,main,()=>OpenMenu() is {HasWindowFocus:true,ChildCount:3},step);
            runner.RunOnMainSync(()=>{
                var entries=Entries(OpenMenu()!);
                Check.Require(entries.SequenceEqual([(ClientText.Format(ClientKey.NoticeRetryAll,retry),retry!=0),(ClientText.Format(ClientKey.NoticeIgnoreAll,ignore),true)]),step+": "+string.Join(", ",entries));
            });
        }
        try {
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
            await ScreensTests.OnScreen(runner,sheet.Show,"the sheet for Retry All");
            runner.RunOnMainSync(()=>{
                main.CurrentNotices=null; // The sheet hears of no change, so only the newest status can tell it.
                pairs=RetryPairs(main.Pairs[0]);
                targets=pairs.Select((pair,i)=>new NoticeRows.Target(pair,new(null,nameof(TextKey.FailLocalInUse),Actions:[NoticeOffer.Retry,NoticeOffer.Ignore],Count:1<<i))).ToArray();
            });
            foreach(var (pair,item) in targets) {
                string id=pair.Definition.Id;
                await host.Add(id,"/"+id); added.Add(id);
                for(int i=0;i<item.Count;i++) await ScreensTests.RecordNotice(host,id,"retry-"+i);
                // Without its account the sync that a Retry starts waits before it reads a row, so the rows stay as the press left them.
                host.Accounts.Remove(id);
            }
            await Menu(targets,pairs,3,15,"four pairs");
            runner.RunOnMainSync(()=>Check.Require(OpenMenu()?.GetChildAt(1)?.PerformClick()==true,"Retry All"));
            await UiWait.Rendered(runner,main,()=>!sheet.working && ScreensTests.Question()!=null,"the question of Retry All");
            var sent=await Sent();
            runner.RunOnMainSync(()=>{
                Check.Require(ScreensTests.Question()==string.Format(main.GetString(Resource.String.bulk_actions),3) && sent.Length==0,"Retry All asks: "+ScreensTests.Question()+", sent: "+string.Join(", ",sent));
                ScreensTests.ClickDialog(global::Android.Resource.Id.Button1);
            });
            string Told()=>sheet.overlay.FindViewById<TextView>(Resource.Id.notice_feedback)!.Text!;
            await UiWait.Rendered(runner,main,()=>!sheet.working && sheet.RowsReady && Told().Length!=0 && ScreensTests.Question()==null,"the end of Retry All");
            sent=await Sent();
            runner.RunOnMainSync(()=>Check.Require(sent.SequenceEqual(pairs.Take(2).Select(p=>p.Definition.Id)) && Told()==ClientText.Format(ClientKey.NoticeRetryQueued,3),
                "Retry All sent "+string.Join(", ",sent)+" and says "+Told()));
            foreach(var (status,retry) in new[]{(pairs,0),(pairs.Select(p=>pairs[0] with {Definition=pairs[0].Definition with {Id=p.Definition.Id}}).ToArray(),12)}) {
                await Menu(targets[2..],status,retry,12,"a paused and a held pair, "+retry+" to retry");
                runner.SendKeyDownUpSync(Keycode.Back);
                await UiWait.Rendered(runner,main,()=>OpenMenu()==null,"the menu closes");
            }
        } finally {
            runner.RunOnMainSync(()=>sheet.overlay?.Dismiss());
            foreach(var id in added) {
                // The pause ends the sync that the Retry started.
                await host.Call(ScreenHost.Method(CommandKeys.Pause),new SetPaused(true,id));
                await host.Store.Pairs.RemoveAsync(id,default);
            }
            await ScreensTests.RefreshPairs(runner,main);
        }
    }
    /// <summary>Retry of one row, and Try Moving to Bin Again, stand in its menu and in its sheet for every pair, and are grey while the pair is paused or waits for the network. The list was read while the pair was in the opposite state.
    /// Without a status, and with one that does not name the pair, they can be pressed, although the list was read while the pair was paused.
    /// Would notice an action that is hidden or can be pressed in one of the two places, one of the two names that is left out, another action that turns grey with it, a state that is taken from the row or from the last read, and that of another pair.</summary>
    private static async Task RetryRowAble(Instrumentation runner,Main main)
    {
        PairInfo[] before=[]; var real=main.Host; var sheet=new Notices(main); ItemInfo item=null!;
        ItemInfo[] items=[new(EventFile,nameof(TextKey.FailLocalInUse),Actions:[NoticeOffer.Retry,NoticeOffer.Ignore]),
            new(EventFile,nameof(TextKey.RecycleUnavailable),Actions:[NoticeOffer.Retry,NoticeOffer.DeleteRefusedVersion],Version:"version")];
        ListView List()=>sheet.overlay.FindViewById<ListView>(Resource.Id.notice_items)!;
        try {
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_pairs);
            await ScreensTests.OnScreen(runner,sheet.Show,"the sheet for one Retry");
            runner.RunOnMainSync(()=>{
                main.CurrentNotices=null; before=[..main.Pairs];
                ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>input is ItemList list
                    ? Task.FromResult(new ApiResult(ApiResult.Ok,new Page<ItemInfo>(list.GroupBy==null ? [item] : [],null))) : real.Request(method,input,progress)));
            });
            var pairs=RetryPairs(before[0]);
            (PairInfo Pair,PairInfo[]? Status,bool Able,string Step)[] cases=[..pairs.Select((p,i)=>(p,new[]{p},i<2,p.Definition.Id)),
                (pairs[2],null,true,"no status"),(pairs[2],[pairs[3]],true,"a status of another pair")];
            foreach(var shown in items) foreach(var (pair,status,able,named) in cases) {
                item=shown;
                var opposite=pairs[able ? 2 : 0]; var old=opposite with {Definition=opposite.Definition with {Id=pair.Definition.Id}};
                string step=named+", "+shown.Code, label=ClientText.Get(shown==items[1] ? ClientKey.TryBinAgain : ClientKey.Retry);
                await ScreensTests.OnScreen(runner,()=>{ Serve(main,old); return sheet.Load(); },"the row of "+step);
                await UiWait.Rendered(runner,main,()=>sheet.RowsReady && List() is {Count:1,IsLayoutRequested:false} list && list.GetChildAt(0) is {IsLaidOut:true},"the row on screen, "+step);
                runner.RunOnMainSync(()=>{ Serve(main,status); Check.Require(List().GetChildAt(0)!.FindViewById(Resource.Id.activity_menu)!.PerformClick(),"the menu of the row"); });
                await UiWait.Rendered(runner,main,()=>OpenMenu()?.HasWindowFocus==true,"the menu of "+step);
                runner.RunOnMainSync(()=>{
                    var entries=Entries(OpenMenu()!);
                    Check.Require(entries.Single(e=>e.Label==label).Enabled==able && entries.Count(e=>e.Enabled)==(able ? 2 : 1),"The menu of "+step+": "+string.Join(", ",entries));
                });
                runner.SendKeyDownUpSync(Keycode.Back);
                await UiWait.Rendered(runner,main,()=>OpenMenu()==null,"the menu closes, "+step);
                runner.RunOnMainSync(()=>{ Serve(main,status); Check.Require(((ViewGroup)List().GetChildAt(0)!).GetChildAt(0)!.PerformClick(),"the row"); });
                await UiWait.Rendered(runner,main,()=>ScreensTests.SheetActionButtons().Length==2,"the sheet of "+step);
                runner.RunOnMainSync(()=>{
                    Check.Require(ScreensTests.SheetActionButtons().Single(b=>b.Text==label).Enabled==able && ScreensTests.SheetActionButtons().Single(b=>b.Text!=label).Enabled,"The sheet of "+step+": "+string.Join(", ",ScreensTests.SheetActionButtons().Select(b=>b.Text+" "+b.Enabled)));
                    Check.Require(ScreensTests.Visible().Last(v=>v.Id==Resource.Id.sheet_close).PerformClick(),nameof(Resource.Id.sheet_close));
                });
                await UiWait.Rendered(runner,main,()=>ScreensTests.SheetActionButtons().Length==0,"the sheet closes, "+step);
            }
        } finally { runner.RunOnMainSync(()=>{ ScreensTests.Reach(main,real); sheet.overlay?.Dismiss(); if(before.Length!=0)Serve(main,before); }); }
    }
    /// <summary>What holds the name and then the entries of the menu of actions in front, or null. Only a menu has its name in the part that scrolls.</summary>
    internal static ViewGroup? OpenMenu()=>WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.IsShown)?.FindViewById<ViewGroup>(Resource.Id.sheet_body) is {} body &&
        body.FindViewById(Resource.Id.sheet_title)!=null ? body : null;
    internal static string? MenuName(ViewGroup menu)=>menu.FindViewById<TextView>(Resource.Id.sheet_title)!.Text;
    internal static (string Label,bool Enabled)[] Entries(ViewGroup menu)=>[..Enumerable.Range(1,menu.ChildCount-1).Select(i=>menu.GetChildAt(i)!).Select(row=>(row.FindViewById<TextView>(Resource.Id.row_title)!.Text!,row.Enabled))];
    // One pair that runs, one that stopped with its own notice, one that is paused and one that waits for the network: the first two can take a Retry.
    private static PairInfo[] RetryPairs(PairInfo pair)
    {
        PairInfo Named(string id,bool paused=false,string? hold=null,string? error=null)=>pair with {Running=id=="running",HoldReason=hold,
            Definition=pair.Definition with {Id=id,Name=id,LastError=error,Rules=pair.Definition.Rules with {Paused=paused}}};
        return [Named("running"),Named("stopped",error:nameof(TextKey.LocalRootMissing)),Named("paused",paused:true),Named("held",hold:EventFile)];
    }
    private static async Task ZeroNotices(Instrumentation runner,Main main)
    {
        await main.Host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored("pair","blocked",true));
        await UiWait.Rendered(runner,main,()=>main.Pairs.Count!=0 && main.Pairs.All(p=>p.Notices==0));
        runner.RunOnMainSync(()=>{
            var bell=main.FindViewById<Google.Android.Material.AppBar.MaterialToolbar>(Resource.Id.screen_bar)!.Menu!.FindItem(Resource.Id.notices_action)!.ActionView!;
            Check.Require(bell.IsShown && bell.FindViewById(Resource.Id.notice_count)!.Visibility==ViewStates.Gone && bell.PerformClick(),nameof(Resource.Id.notice_count));
        });
        UiWait.Rest(runner); runner.RunOnMainSync(()=>{
            var close=WindowInspector.GlobalWindowViews.Select(v=>v.FindViewById(Resource.Id.notice_close)).Last(v=>v?.IsShown==true);
            Check.Require(close!.PerformClick(),nameof(Resource.Id.notice_close));
        });
    }
    private static async Task DirtyEditor(Instrumentation runner,Main main)
    {
        // A user reaches Add pair only from the Pairs tab; PerformClick alone would also fire a hidden button.
        var editor=await UiWait.Opened<PairActivity>(runner,()=>{
            main.Navigation.SelectedItemId=Resource.Id.tab_pairs;
            var add=main.FindViewById(Resource.Id.add_pair_fab)!;
            Check.Require(add.IsShown && add.PerformClick(),nameof(Resource.Id.add_pair_fab));
        });
        try {
            await UiWait.Rendered(runner,editor,()=>editor.FindViewById(Resource.Id.editor_input)?.IsShown==true);
            await FolderPickerTests.RefusedSystemTree(runner,editor);
            runner.RunOnMainSync(()=>editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text=nameof(DirtyEditor));
            Google.Android.Material.Tabs.TabLayout Tabs()=>editor.FindViewById<Google.Android.Material.Tabs.TabLayout>(Resource.Id.editor_tabs)!;
            await Swipe(runner,editor,Resource.Id.editor_frame);
            await UiWait.Rendered(runner,editor,()=>Tabs().SelectedTabPosition==1,"editor swipe to Exclusions");
            runner.RunOnMainSync(()=>Tabs().GetTabAt(0)!.Select());
            runner.RunOnMainSync(()=>{
                Check.Require(editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text==nameof(DirtyEditor),nameof(DirtyEditor));
                editor.Navigation.FindViewById(Resource.Id.tab_settings)!.PerformClick();
            });
            UiWait.Rest(runner);runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button2));
            UiWait.Rest(runner);runner.RunOnMainSync(()=>{
                Check.Require(!editor.IsFinishing && editor.FindViewById<EditText>(Resource.Id.editor_input)!.Text==nameof(DirtyEditor),nameof(Resource.Id.editor_input));
                editor.Navigation.FindViewById(Resource.Id.tab_settings)!.PerformClick();
            });
            UiWait.Rest(runner);runner.RunOnMainSync(()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            await UiWait.Rendered(runner,main,()=>main.IsSettings);
            var found=ScreenHost.Value<Page<PairInfo>>(await main.Host.Call(ScreenHost.Method(CommandKeys.PairsList),new PageFrom()));
            Check.Require(found.Items.Single().Definition.Id=="pair",nameof(PairDef.Id));
        } finally { runner.RunOnMainSync(()=>{if(!editor.IsFinishing && !editor.IsDestroyed)editor.Finish();}); }
    }
    private static async Task StartAt(Instrumentation runner,Main main,int tab)
    {
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_activity);
        await UiWait.Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.IsShown==true);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());UiWait.Rest(runner);
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==ClientText.Get(ClientKey.ClearFilters)).PerformClick());
        await UiWait.Rendered(runner,main,()=>main.FindViewById(Resource.Id.activity_filter)?.ContentDescription==ClientText.Get(ClientKey.ActivityFilters));
        runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=tab);
    }
    private static View? Row(IEnumerable<View> views,string label)=>views.FirstOrDefault(v=>v.IsShown && v.Clickable &&
        (v.ContentDescription==label || v.ContentDescription?.StartsWith(label+v.Context!.GetString(Resource.String.row_separator),StringComparison.Ordinal)==true));
    private static async Task RunBack(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        runner.RunOnMainSync(()=>main.FindViewById(Resource.Id.activity_filter)!.PerformClick());UiWait.Rest(runner);
        runner.RunOnMainSync(()=>Choose(ClientKey.ActivityShow,ClientText.Get(ClientKey.ActivityRuns)));
        runner.RunOnMainSync(()=>FilterViews().OfType<Button>().Single(b=>b.Text==main.GetString(Resource.String.apply_filters)).PerformClick());
        View? Repair()=>Row(UiWait.Tree(main.Page),ClientText.Get(ClientKey.RunKindRepair));
        await UiWait.Rendered(runner,main,()=>Repair()!=null,"initial Runs list");
        runner.RunOnMainSync(()=>Check.Require(Repair()!.PerformClick(),nameof(RunBack)));
        UiWait.Rest(runner);
        runner.RunOnMainSync(()=>Check.Require(WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<Button>()
            .Single(b=>b.IsShown && b.Text==ClientText.Get(ClientKey.RunEvents)).PerformClick(),nameof(ClientKey.RunEvents)));
        await UiWait.Rendered(runner,main,()=>Row(UiWait.Tree(main.Page),EventFile)!=null && main.FindViewById(Resource.Id.activity_filter)==null && string.IsNullOrEmpty(main.SupportActionBar!.Subtitle),"selected run events without a line below the title");
        runner.RunOnMainSync(main.OnBackPressedDispatcher.OnBackPressed);
        var filter=string.Join(main.GetString(Resource.String.row_separator),new[]{main.GetString(Resource.String.filters_active),ClientText.Get(ClientKey.AllPairs),ClientText.Get(ClientKey.Today),ClientText.Get(ClientKey.ActivityRuns)});
        await UiWait.Rendered(runner,main,()=>Repair()!=null && main.Navigation.SelectedItemId==Resource.Id.tab_activity && string.IsNullOrEmpty(main.SupportActionBar!.Subtitle) &&
            main.FindViewById(Resource.Id.activity_filter) is {} button && button.ContentDescription==filter && button.TooltipText==filter,"Runs list after Back, and its filter in the name of the button");
    }
    /// <summary>An older day counts as a filter: the button names it and has the dot, no line stands below the title, and Latest takes both back. Red when the name or the sign of the button is that of the newest day.</summary>
    private static async Task OlderDay(Instrumentation runner,Main main)
    {
        await StartAt(runner,main,Resource.Id.tab_activity);
        // A day of another year: its name has one form, also when the year ends while this runs.
        var day=DateTime.Today.AddYears(-1);
        var name=string.Join(main.GetString(Resource.String.row_separator),new[]{main.GetString(Resource.String.filters_active),ClientText.Get(ClientKey.AllPairs),ActivityRows.DayText(day),ClientText.Get(ClientKey.ActivityFileChanges)});
        bool Dotted(global::Android.Graphics.Drawables.Drawable sign) {
            using var image=global::Android.Graphics.Bitmap.CreateBitmap(sign.Bounds.Width(),sign.Bounds.Height(),global::Android.Graphics.Bitmap.Config.Argb8888!)!;
            using var canvas=new global::Android.Graphics.Canvas(image); sign.Draw(canvas);
            return global::Android.Graphics.Color.GetAlphaComponent(image.GetPixel(20*image.Width/24,16*image.Height/24))!=0; // The middle of chosen_dot.
        }
        bool Shows(string text,bool dot)=>main.FindViewById<TextView>(Resource.Id.activity_filter) is {} button && button.ContentDescription==text &&
            button.GetCompoundDrawables()[0] is {} sign && Dotted(sign)==dot && string.IsNullOrEmpty(main.SupportActionBar!.Subtitle);
        await UiWait.Rendered(runner,main,()=>Shows(ClientText.Get(ClientKey.ActivityFilters),false),"no dot before");
        runner.RunOnMainSync(()=>{ var history=History(main); history.LastDay=day; history.Changed(); });
        await UiWait.Rendered(runner,main,()=>Shows(name,true),"the filter button names an older day and has the dot");
        runner.RunOnMainSync(()=>Check.Require(UiWait.Tree(main.Page).OfType<Button>().Single(b=>b.IsShown && b.Text==ClientText.Get(ClientKey.ActivityLatest)).PerformClick(),nameof(ClientKey.ActivityLatest)));
        await UiWait.Rendered(runner,main,()=>Shows(ClientText.Get(ClientKey.ActivityFilters),false),"no filter on the newest day");
    }
    // The choice leaves exactly this text on the clipboard.
    private static async Task Copied(Instrumentation runner,Main main,Action choose,string text)
    {
        ClipboardManager Board()=>(ClipboardManager)main.GetSystemService(Context.ClipboardService)!;
        runner.RunOnMainSync(()=>Board().ClearPrimaryClip()); // An earlier copy can have left the same text.
        choose();
        string? Clip()=>Board().PrimaryClip?.GetItemAt(0)?.Text;
        await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && Clip()==text,"copied: "+text);
    }
    // The choice asks the system for exactly this page; the monitor keeps it from opening.
    private static async Task Browsed(Instrumentation runner,Main main,Action choose,string link)
    {
        using var monitor=new HealthScreenTests.Capture(); runner.AddMonitor(monitor);
        try {
            choose();
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && monitor.Opened!=null,"opened: "+link);
            Check.Require(monitor.Opened!.Action==Intent.ActionView && monitor.Opened.DataString==link,"Opened "+monitor.Opened.DataString);
        } finally { runner.RemoveMonitor(monitor); }
    }
    /// <summary>Disconnecting an account asks first, in the short words of Windows. Cancel sends nothing and keeps the account; the action sends the request once.</summary>
    internal static async Task Disconnect(Instrumentation runner,TestHost fixture)
    {
        const string name="Example account", second="Second account";
        string id=Connections.CreateConnectionId(name), other=Connections.CreateConnectionId(second); var connections=new Connections(); string root=fixture.Disk.State,readRoot=root;
        connections.SetConnected(root,ref readRoot,id,true,name);
        using var intent=new Intent(runner.TargetContext!,typeof(Main)).AddFlags(ActivityFlags.NewTask)!;
        var main=UiWait.Start<Main>(runner,intent);
        // The menu of this account, wherever its row stands.
        View? Menu(string account)=>UiWait.Tree(main.Page).FirstOrDefault(v=>v.Id==Resource.Id.account_menu &&
            v.ContentDescription==string.Format(main.GetString(Resource.String.pair_action),account,main.GetString(Resource.String.row_options)));
        View? Dots()=>Menu(name);
        // Settings reads all accounts again when it is opened. For use inside one step on the main thread.
        void Reopen() { main.Navigation.SelectedItemId=Resource.Id.tab_home; main.Navigation.SelectedItemId=Resource.Id.tab_settings; }
        // Reads of accounts get this answer and are noted with the account they ask for; everything else reaches the host.
        ScreenHost Answering(ScreenHost host,List<string?> asked,Func<ApiResult> answer)=>new(main.Token,(method,input,_,progress)=>{
            if(input is not AccountList list) return host.Request(method,input,progress);
            asked.Add(list.Id); return Task.FromResult(answer());
        });
        // The accounts on the page from top to bottom, each with its facts.
        string[] AccountRows()=>[..UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.row_detail && v.Text!.StartsWith("Status: ",StringComparison.Ordinal))
            .Select(v=>((View)v.Parent!).FindViewById<TextView>(Resource.Id.row_title)!.Text+System.Environment.NewLine+v.Text)];
        static string AccountFacts(string status,string pairs,string space,string plan)=>
            string.Join(System.Environment.NewLine,"Status: "+status,"Folder Pairs: "+pairs,"Storage: "+space,"Plan: "+plan);
        static string AccountRow(string account,string status,string pairs,string space,string plan)=>account+System.Environment.NewLine+AccountFacts(status,pairs,space,plan);
        void Stand(string step,params string[] rows) { var shown=AccountRows(); Check.Require(shown.SequenceEqual(rows),step+": "+string.Join(" | ",shown)); }
        // After a case that served its own pairs: the page is read again and the status of the host is back.
        void Restore(PairInfo[] pairs) { if(pairs.Length!=0)Serve(main,pairs); Reopen(); Runtime.SyncService.Status.Refresh(); }
        // The menu of this account has its name on top, which is no choice, and then exactly these entries.
        async Task Offers(string account,params string[] labels) {
            runner.RunOnMainSync(()=>Check.Require(Menu(account)!.PerformClick(),"the menu of "+account));
            await UiWait.Rendered(runner,main,()=>OpenMenu()?.HasWindowFocus==true,"the menu of "+account);
            runner.RunOnMainSync(()=>{
                var entries=Entries(OpenMenu()!);
                Check.Require(MenuName(OpenMenu()!)==account && entries.SequenceEqual(labels.Select(label=>(label,true))),"The menu of "+account+": "+MenuName(OpenMenu()!)+": "+string.Join(", ",entries));
            });
            runner.SendKeyDownUpSync(Keycode.Back);
            await UiWait.Rendered(runner,main,()=>OpenMenu()==null,"the menu closes: "+account);
        }
        async Task Answer(int button) {
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && Dots()?.IsShown==true,"the connected account");
            Pick(runner,Dots,string.Format(main.GetString(Resource.String.disconnect_account),name));
            View? sheet=null;
            await UiWait.Rendered(runner,main,()=>(sheet=WindowInspector.GlobalWindowViews.LastOrDefault(v=>v.FindViewById(global::Android.Resource.Id.Message)?.IsShown==true))!=null,"the question before the account is disconnected");
            runner.RunOnMainSync(()=>{
                var words=new[]{Resource.Id.sheet_title,global::Android.Resource.Id.Message,global::Android.Resource.Id.Button1,global::Android.Resource.Id.Button2}.Select(part=>sheet!.FindViewById<TextView>(part)!.Text);
                var action=ClientText.Get(ClientKey.DisconnectAction);
                Check.Require(words.SequenceEqual([action,name,action,ClientText.Get(ClientKey.Cancel)]),"The question is not the short one: "+string.Join("|",words));
                Check.Require(sheet!.FindViewById(button)!.PerformClick(),"answer");
            });
        }
        // The account shows the facts of Windows, and each action is for this account: a refresh that asks for all accounts, or that paints nothing, is red.
        // Home and the diagnostics hear what each refresh found, together with what is known of the other account: red when the answer stays in its row, or counts for all accounts.
        async Task Facts() {
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && Dots()?.IsShown==true,"the account with its facts");
            string pairs=""; var asked=new List<string?>(); var host=main.Host; var unknown=ClientText.Get(ClientKey.Unavailable);
            ulong used=5; var answer=new ApiResult(ApiResult.Ok,new AccountInfo[]{new(id,name,used,10,"basic")});
            string Lines(string space,string plan)=>AccountFacts("Configured",pairs,space,plan);
            bool Says(string text)=>UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Id==Resource.Id.row_detail && v.Text==text);
            // Each answer has another number, so its row shows that it has arrived. Null stands for a refresh that fails: the page says so.
            async Task Refreshed(bool? verified,int found,string accounts) {
                var step=accounts+", "+(verified?.ToString() ?? "a failing reply");
                await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && Dots()?.IsShown==true,"the menu before the refresh: "+step);
                runner.RunOnMainSync(()=>{
                    main.Message(null); used++;
                    answer=verified==null ? new(ApiResult.Failed) : new(ApiResult.Ok,new AccountInfo[]{new(id,name,used,10,"basic",Verified:verified)});
                });
                Pick(runner,Dots,ClientText.Get(ClientKey.RefreshAccount));
                await UiWait.Rendered(runner,main,()=>verified==null ? main.FindViewById(Resource.Id.screen_message)!.Visibility==ViewStates.Visible
                    : Says(Lines(ClientText.FormatSpace(ClientKey.AccountStorageFormat,used,10),"basic")),"the end of the refresh: "+step);
                runner.RunOnMainSync(()=>Check.Require(HealthChecks.LastAccount==found,step+": "+main.GetString(HealthChecks.LastAccount)));
            }
            try {
                runner.RunOnMainSync(()=>{
                    pairs=main.Snapshot.Items?.Count(p=>p.Definition.ConnectionId==id).ToString() ?? unknown;
                    Check.Require(Says(Lines(unknown,unknown)),"The facts that are not known: "+string.Join(" | ",UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.row_detail).Select(v=>v.Text)));
                    ScreensTests.Reach(main,Answering(host,asked,()=>answer));
                });
                var logged=FilesPageTests.Presses();
                Pick(runner,Dots,ClientText.Get(ClientKey.RefreshAccount));
                await UiWait.Rendered(runner,main,()=>Says(Lines(ClientText.FormatSpace(ClientKey.AccountStorageFormat,5,10),"basic")),"the refreshed facts");
                Check.Require(logged().SequenceEqual([FilesPageTests.Press(nameof(ClientKey.RefreshAccount))]),"One press on Refresh is not one line without the account: "+string.Join(", ",logged()));
                Check.Require(asked.SequenceEqual([id]),"Refresh asked for "+string.Join(", ",asked));
                (bool? Verified,int Found)[] answers=[(true,Resource.String.health_account_ok),(false,Resource.String.health_account_failed),(null,Resource.String.health_account_unknown)];
                foreach(var (verified,found) in answers) await Refreshed(verified,found,"one account");
                // The fixture has no credential for this account, so the read of all accounts finds that its check failed.
                connections.SetConnected(root,ref readRoot,other,true,second);
                logged=FilesPageTests.Presses(); runner.RunOnMainSync(Reopen);
                await UiWait.Rendered(runner,main,()=>Dots()!=null && UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Id==Resource.Id.row_title && v.Text==second),"both accounts");
                Check.Require(logged().SequenceEqual([FilesPageTests.Press(nameof(Resource.Id.tab_home)),FilesPageTests.Press(nameof(Resource.Id.tab_settings))]),"The page's own read of the accounts is in the log as a press: "+string.Join(", ",logged()));
                foreach(var (verified,_) in answers) await Refreshed(verified,Resource.String.health_account_failed,"beside a failed account");
            } finally {
                connections.SetConnected(root,ref readRoot,other,false);
                runner.RunOnMainSync(()=>ScreensTests.Reach(main,host));
            }
            await Copied(runner,main,()=>Pick(runner,Dots,ClientText.Format(ClientKey.CopyConnectionId,id)),id);
            await Browsed(runner,main,()=>Pick(runner,Dots,ClientText.Get(ClientKey.ManageDropbox)),DropboxFolderLink.Account);
        }
        // An account that only saved pairs still name has one row for all of them, with its ID, above the connected account without a pair, as on Windows. Its menu refreshes it and copies its ID; there is nothing to manage or disconnect. Red when it is left out, stands there for each pair or below, or has no menu, one entry less or another one.
        // Its refresh asks for this account alone. Nothing found and a failed answer leave the rows; an account that is connected by now gets its facts and the whole menu. Red when the refresh needs the account to be connected already, or drops what it does not find.
        // While the pairs are not known its row stays, also when the rows are drawn again. Red when it goes until they are.
        async Task Unconnected() {
            PairInfo[] before=[]; string gone=""; var unknown=ClientText.Get(ClientKey.Unavailable);
            void Both()=>Serve(main,before[0],before[0] with {Definition=before[0].Definition with {Id=nameof(Unconnected)}});
            var host=main.Host; var asked=new List<string?>(); ApiResult answer=null!;
            async Task Refreshed(ApiResult reply,bool told,string step,params string[] rows) {
                int count=asked.Count;
                runner.RunOnMainSync(()=>{ main.Message(null); answer=reply; });
                Pick(runner,()=>Menu(gone),ClientText.Get(ClientKey.RefreshAccount));
                // The answer is there at once, so the page has taken it by the time the request is noted.
                await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && asked.Count>count,step);
                runner.RunOnMainSync(()=>{
                    Stand(step,rows);
                    var message=main.FindViewById<TextView>(Resource.Id.screen_message)!;
                    Check.Require((message.Visibility==ViewStates.Visible)==told,step+" says: "+message.Text);
                });
            }
            try {
                runner.RunOnMainSync(()=>{
                    Runtime.SyncService.Status.Stop(); // The served pairs stay for the whole case.
                    before=[..main.Pairs]; gone=before[0].Definition.ConnectionId; Reopen();
                    Both();
                });
                await UiWait.Rendered(runner,main,()=>Dots()!=null,"the accounts of two pairs");
                runner.RunOnMainSync(()=>{
                    var titles=UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.row_title && v.Text==gone).ToArray();
                    Check.Require(gone!=id && titles.Length==1,"Rows of the account that is not connected: "+titles.Length);
                    var row=(View)((View)titles[0].Parent!).Parent!; var detail=row.FindViewById<TextView>(Resource.Id.row_detail)!.Text;
                    Check.Require(row.FindViewById(Resource.Id.account_menu)?.IsShown==true && !row.Clickable &&
                        detail==AccountFacts(unknown,"2",unknown,unknown),"The account that is not connected: "+detail);
                    var order=UiWait.Tree(main.Page).OfType<TextView>().Where(v=>v.Id==Resource.Id.row_title && (v.Text==gone || v.Text==name)).Select(v=>v.Text);
                    Check.Require(order.SequenceEqual([gone,name]),"The order of the accounts: "+string.Join(", ",order));
                });
                string refresh=ClientText.Get(ClientKey.RefreshAccount), copy=ClientText.Format(ClientKey.CopyConnectionId,gone);
                await Offers(gone,refresh,copy);
                runner.RunOnMainSync(()=>ScreensTests.Reach(main,Answering(host,asked,()=>answer)));
                string lost=AccountRow(gone,unknown,"2",unknown,unknown), kept=AccountRow(name,"Configured","0",unknown,unknown);
                await Refreshed(new(ApiResult.Ok,Array.Empty<AccountInfo>()),false,"a refresh that finds no account",lost,kept);
                await Refreshed(new(ApiResult.Failed),true,"a refresh that fails",lost,kept);
                runner.RunOnMainSync(()=>Serve(main,null));
                await Refreshed(new(ApiResult.Ok,Array.Empty<AccountInfo>()),false,"a refresh while the pairs are not known",
                    AccountRow(name,"Configured",unknown,unknown,unknown),AccountRow(gone,unknown,unknown,unknown,unknown));
                runner.RunOnMainSync(()=>{ Both(); Stand("The accounts once the pairs are known again",lost,kept); });
                await Copied(runner,main,()=>Pick(runner,()=>Menu(gone),copy),gone);
                await Refreshed(new(ApiResult.Ok,new AccountInfo[]{new(gone,null,5,10,"basic")}),false,"a refresh that finds the account",
                    AccountRow(gone,"Configured","2",ClientText.FormatSpace(ClientKey.AccountStorageFormat,5,10),"basic"),kept);
                await Offers(gone,refresh,copy,ClientText.Get(ClientKey.ManageDropbox),string.Format(main.GetString(Resource.String.disconnect_account),gone));
                Check.Require(asked.SequenceEqual([gone,gone,gone,gone]),"Refresh asked for "+string.Join(", ",asked));
            } finally { runner.RunOnMainSync(()=>{ ScreensTests.Reach(main,host); Restore(before); }); }
        }
        // The pairs arrive after the accounts: the account that only they name appears at once and the numbers are there, without another read of the accounts. Red when the page shows the pairs only as its read ends.
        // Afterwards only a change of an account draws the rows again. The page keeps its place, an open menu stays and works, and a lost status changes nothing.
        async Task LatePairs() {
            PairInfo[] before=[]; string gone=""; var unknown=ClientText.Get(ClientKey.Unavailable); View drawn=null!; ScrollView scroll=null!; int height=0,place=0;
            string Lost(int pairs)=>AccountRow(gone,unknown,pairs.ToString(),unknown,unknown);
            string Kept(string pairs)=>AccountRow(name,"Configured",pairs,unknown,unknown);
            PairInfo[] Two()=>[before[0],before[0] with {Definition=before[0].Definition with {Id=nameof(LatePairs)}}];
            try {
                runner.RunOnMainSync(()=>{
                    Runtime.SyncService.Status.Stop(); // The served pairs stay for the whole case.
                    before=[..main.Pairs]; gone=before[0].Definition.ConnectionId; Serve(main,null); Reopen();
                });
                await UiWait.Rendered(runner,main,()=>Dots()!=null,"the accounts before the pairs");
                connections.SetConnected(root,ref readRoot,other,true,second); // Another read of the accounts would show this one.
                runner.RunOnMainSync(()=>{
                    Stand("The accounts before the pairs",Kept(unknown));
                    Serve(main,before[0]);
                    Stand("The accounts once the pairs are there",Lost(1),Kept("0"));
                    drawn=Menu(gone)!;
                    Serve(main,before[0] with {Notices=(before[0].Notices ?? 0)+1});
                    Check.Require(drawn.IsAttachedToWindow,"Another number of notices drew the accounts again");
                });
                await UiWait.Rendered(runner,main,()=>Menu(gone)?.IsLaidOut==true,"the accounts of one pair");
                runner.RunOnMainSync(()=>{
                    // Half as high as its content, so that it scrolls on every screen. Reopen builds another one.
                    scroll=(ScrollView)main.Page.Parent!; height=main.Page.Height/2;
                    var size=scroll.LayoutParameters!; size.Height=height; scroll.LayoutParameters=size;
                });
                await UiWait.Rendered(runner,main,()=>scroll.Height==height && !scroll.IsLayoutRequested,"Settings lower than its content");
                runner.RunOnMainSync(()=>{
                    place=(main.Page.Height-scroll.Height)/2;
                    scroll.ScrollTo(0,place);
                    Check.Require(place>0 && scroll.ScrollY==place,"Settings does not scroll: "+place);
                    Serve(main,Two());
                    Stand("The accounts of two pairs",Lost(2),Kept("0"));
                });
                await UiWait.Rendered(runner,main,()=>Menu(gone)?.IsLaidOut==true,"the accounts of two pairs");
                runner.RunOnMainSync(()=>{
                    Check.Require(scroll.ScrollY==place,"Another pair moved the page from "+place+" to "+scroll.ScrollY);
                    scroll.ScrollTo(0,0);
                    Check.Require(Menu(gone)!.PerformClick(),"the menu of "+gone);
                });
                await UiWait.Rendered(runner,main,()=>OpenMenu()?.HasWindowFocus==true,"the menu before the pairs change");
                runner.RunOnMainSync(()=>{
                    Serve(main,before[0]);
                    Stand("The accounts below the open menu",Lost(1),Kept("0"));
                });
                await UiWait.Rendered(runner,main,()=>Menu(gone)?.IsLaidOut==true,"the accounts below the open menu");
                runner.RunOnMainSync(()=>Check.Require(OpenMenu()?.HasWindowFocus==true,"A change of the pairs closed the open menu"));
                await Copied(runner,main,()=>Press(runner,ClientText.Format(ClientKey.CopyConnectionId,gone)),gone);
                runner.RunOnMainSync(()=>{
                    drawn=Menu(gone)!; Serve(main,null);
                    Check.Require(drawn.IsAttachedToWindow,"A lost status drew the accounts again");
                    Stand("The accounts after a lost status",Lost(1),Kept("0"));
                });
                connections.SetConnected(root,ref readRoot,other,false);
                runner.RunOnMainSync(()=>{ Serve(main,before[0]); Reopen(); });
                await UiWait.Rendered(runner,main,()=>Dots()!=null,"the accounts after the pairs");
                runner.RunOnMainSync(()=>Stand("The accounts when the pairs were there first",Lost(1),Kept("0")));
            } finally {
                connections.SetConnected(root,ref readRoot,other,false);
                runner.RunOnMainSync(()=>Restore(before));
            }
        }
        try {
            await UiWait.Rendered(runner,main,()=>main.Snapshot.Items!=null,"the pairs that the account counts");
            runner.RunOnMainSync(()=>main.Navigation.SelectedItemId=Resource.Id.tab_settings);
            await Facts();
            await Unconnected();
            await LatePairs();
            var requests=UpdateCheckTests.Results("AccountDisconnect");
            await Answer(global::Android.Resource.Id.Button2);
            // The account is asked about again: Cancel has left it on the page.
            await Answer(global::Android.Resource.Id.Button1);
            await UiWait.Rendered(runner,main,()=>UiWait.Tree(main.Page).OfType<TextView>().Any(v=>v.Text==main.GetString(Resource.String.no_accounts)),"the page without the account");
            Check.Require(!connections.Read(root).Contains(id) && requests().Length==1,"Cancel and Disconnect together did not send one request: "+string.Join(" / ",requests()));
        } finally {
            runner.RunOnMainSync(main.Finish);
            connections.SetConnected(root,ref readRoot,id,false);
        }
    }
    // The row of a settings card with this title.
    private static View? Setting(Main main,string title)=>UiWait.Tree(main.Page).FirstOrDefault(v=>v.Clickable && v.FindViewById<TextView>(Resource.Id.row_title)?.Text==title);
    /// <summary>Settings measures the bin when the user asks and not before: a page that measures as it opens has asked before the tap, and a row that does nothing never shows the size.</summary>
    private static async Task BinSize(Instrumentation runner,Main main)
    {
        var measure=Main.BinSize; int reads=0; var see=ClientText.Get(ClientKey.SeeBinSize);
        string? Size()=>Setting(main,see)?.FindViewById<TextView>(Resource.Id.row_detail)!.Text;
        try {
            runner.RunOnMainSync(()=>{
                Main.BinSize=_=>Task.FromResult((long)Interlocked.Increment(ref reads));
                main.Navigation.SelectedItemId=Resource.Id.tab_settings;
            });
            UiWait.Rest(runner);
            runner.RunOnMainSync(()=>Check.Require(reads==0 && string.IsNullOrEmpty(Size()) && Setting(main,see)!.PerformClick(),"Settings measured the bin before it was asked: "+reads));
            await UiWait.Rendered(runner,main,()=>Size()==ClientText.Format(ClientKey.BinBytes,ClientText.FormatSize(1)),"the size of the bin after the tap");
            Check.Require(reads==1,"One tap measured the bin "+reads+" times");
        } finally { runner.RunOnMainSync(()=>{ Main.BinSize=measure; main.Navigation.SelectedItemId=Resource.Id.tab_home; }); }
    }
    /// <summary>Settings pauses all pairs with each end that the tray of Windows offers, and resumes them once all are paused. Red when a choice names one pair, sends another end or more than one request.</summary>
    private static async Task PauseAll(Instrumentation runner,Main main)
    {
        PairInfo[] before=[]; var host=main.Host; var sent=new List<SetPaused>();
        async Task<SetPaused> Choose(bool paused,Action answer) {
            runner.RunOnMainSync(()=>{
                Serve(main,[..before.Select(p=>p with {Definition=p.Definition with {Rules=p.Definition.Rules with {Paused=paused}}})]);
                Check.Require(Setting(main,ClientText.Get(ClientKey.AutomaticSync))!.PerformClick(),"the row of all pairs");
            });
            await UiWait.Rendered(runner,main,()=>!main.HasWindowFocus,"the question about all pairs opens");
            runner.RunOnMainSync(answer);
            await UiWait.Rendered(runner,main,()=>main.HasWindowFocus && sent.Count!=0,"the answer is sent");
            Check.Require(sent is [{Id:null} only] && only.Paused!=paused,"One answer sent "+string.Join(" | ",sent));
            var request=sent[0]; sent.Clear();
            return request;
        }
        try {
            runner.RunOnMainSync(()=>{
                before=[..main.Pairs]; main.Navigation.SelectedItemId=Resource.Id.tab_settings;
                ScreensTests.Reach(main,new ScreenHost(main.Token,(method,input,_,progress)=>{
                    if(input is not SetPaused pause) return host.Request(method,input,progress);
                    sent.Add(pause); return Task.FromResult(new ApiResult(ApiResult.Ok));
                }));
            });
            UiWait.Rest(runner);
            foreach(var (choice,label) in PauseChoice.All) {
                var from=DateTimeOffset.Now;
                var end=(await Choose(false,()=>Check.Require(WindowInspector.GlobalWindowViews.SelectMany(UiWait.Tree).OfType<Button>()
                    .Single(b=>b.IsShown && b.Text==ClientText.Get(label)).PerformClick(),choice))).ResumeAt;
                Check.Require(choice switch {
                    PauseChoice.HalfHour=>end>=from.AddMinutes(30) && end<=DateTimeOffset.Now.AddMinutes(30),
                    PauseChoice.Tomorrow=>end>from && end.Value.LocalDateTime.TimeOfDay==TimeSpan.Zero,
                    _=>end==null },choice+" sent the end "+end);
            }
            var resumed=await Choose(true,()=>ScreensTests.ClickDialog(global::Android.Resource.Id.Button1));
            Check.Require(resumed.ResumeAt==null,"Resume sent an end");
        } finally {
            runner.RunOnMainSync(()=>{ ScreensTests.Reach(main,host); Serve(main,before); main.Message(null); main.Navigation.SelectedItemId=Resource.Id.tab_home; });
        }
    }
    private static async Task Theme(Instrumentation runner,Main main)
    {
        var before=main.Appearance.Theme;
        var after=before==ThemeMode.Dark?ThemeMode.Light:ThemeMode.Dark;
        Main? replacement=null;
        try {
            runner.RunOnMainSync(()=>{
                main.Navigation.SelectedItemId=Resource.Id.tab_settings;
                var title=UiWait.Tree(main.Page).OfType<TextView>().Single(t=>t.Id==Resource.Id.row_title && t.Text==ClientText.Get(ClientKey.ThemeChoice));
                var row=(View)title.Parent!; while(!row.Clickable)row=(View)row.Parent!; row.PerformClick();
            });
            UiWait.Rest(runner);
            runner.RunOnMainSync(()=>{
                var list=Choices()!;
                int pos=Array.IndexOf(Appearance.Themes,after);
                Check.Require(list.PerformItemClick(list.GetChildAt(pos-list.FirstVisiblePosition),pos,list.GetItemIdAtPosition(pos)),nameof(Appearance.Theme));
            });
            await ThemedMain(runner, main, after, current => {
                replacement = current;
                return current.IsSettings && current.Page?.IsShown == true;
            }, "Settings in the chosen theme");
        } finally { new Appearance(runner.TargetContext!).Select(before); if(replacement!=null)runner.RunOnMainSync(replacement.Finish); }
    }
    internal static Task ThemedMain(Instrumentation runner, Main previous, ThemeMode palette, Func<Main, bool> ready, string step)
    {
        var expectedNight = palette == ThemeMode.Dark ? UiMode.NightYes : UiMode.NightNo;
        return UiWait.Rendered(runner, previous, () => {
            foreach (var root in WindowInspector.GlobalWindowViews) {
                var shell = root.FindViewById(Resource.Id.screen_shell);
                if (shell?.IsShown != true || UiWait.Owner(shell) is not Main current || current == previous ||
                    !current.Lifecycle.CurrentState!.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Resumed!)) continue;
                // Give cleanup the resumed owner even if the expected theme never appears.
                if (ready(current) && current.Appearance.Theme == palette &&
                    (current.Resources!.Configuration!.UiMode & UiMode.NightMask) == expectedNight) return true;
            }
            return false;
        }, step);
    }
    /// <summary>The screen that lives in the place of the one this case opened: Android can build it again while it opens and end the first.</summary>
    internal static async Task<Main> LivingMain(Instrumentation runner, Main opened, Func<Main, bool> ready, string step)
    {
        var living = opened;
        // Both have the same task; the screen of an earlier case that is still closing does not count.
        await UiWait.Rendered(runner, opened, () => Main.Shown is { IsFinishing: false } current && current.TaskId == opened.TaskId &&
            current.Lifecycle.CurrentState!.IsAtLeast(AndroidX.Lifecycle.Lifecycle.State.Resumed!) && ready(living = current), step);
        return living;
    }
}
