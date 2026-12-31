using Android.App;
using Android.Views;
using Android.Widget;
using System.Reflection;
using SyncShark.Android.Screens;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host.Presentation;
using Path = System.IO.Path;

namespace SyncShark.Android.Tests;

/// <summary>Captures and checks Home for each state of one synthetic pair beside a second one at rest, and records the fixture's configuration.</summary>
internal sealed class VisualHome(Instrumentation runner, Main main, string profile) : VisualCapture(runner, main, profile)
{
    private void RecordFixture()
    {
        Directory.CreateDirectory(output);
        var revision = typeof(Main).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "SyncSharkSourceRevision").Value;
        var config = main.Resources!.Configuration!;
        File.WriteAllText(Path.Combine(output, "fixture.txt"), $"revision={revision}\nfixture=visual-fixture\nprofile={profile}\nwidthDp={config.ScreenWidthDp}\ndensityDpi={config.DensityDpi}\nfontScale={config.FontScale}\nnight={(config.UiMode & global::Android.Content.Res.UiMode.NightMask)}\n");
    }

    internal async Task EmptyHome()
    {
        RecordFixture();
        // Before the capture scrolls: what is said and offered stands whole in the card of a fixed height.
        await Ready(() => Id(Resource.Id.home_headline) is TextView title && Fits(title) && Whole(title) && Id(Resource.Id.home_add_pair) is Button add && Fits(add) && Whole(add) &&
            Text(ClientText.Get(ClientKey.EmptyFileChangesToday)) is TextView note && Fits(note), "the texts of the empty Home fit");
        // One line, because a word that is broken in two would still be there to its end.
        await Ready(() => Text(main.GetString(Resource.String.health_title)) is TextView { LineCount: 1 } health && Fits(health) && Id(Resource.Id.home_health_summary) is TextView summary && Fits(summary),
            "the heading of Health Check and what stands beside it");
        await Capture("home-empty", () => Text(ClientText.Get(ClientKey.EmptyPairs)) is TextView advisory &&
            advisory.Id==Resource.Id.home_headline && advisory.ContentDescription==advisory.Text &&
            advisory.Layout is { LineCount: > 0 } layout && Enumerable.Range(0,layout.LineCount).All(i=>layout.GetEllipsisCount(i)==0) &&
            Id(Resource.Id.home_add_pair) is Button { Clickable:true } add && add.Text==ClientText.Get(ClientKey.AddPair) &&
            Text(ClientText.Get(ClientKey.EmptyFileChangesToday))!=null &&
            Id(Resource.Id.home_pair_picker)==null && Id(Resource.Id.home_pair_name)==null && Id(Resource.Id.home_health_toggle)!=null);
    }

    // Every line of the text is there to its end and inside its view.
    internal static bool Fits(TextView text) => text.Layout is { LineCount: > 0 } layout && layout.GetLineEnd(layout.LineCount-1)==text.Text!.Length &&
        layout.Height<=text.Height-text.CompoundPaddingTop-text.CompoundPaddingBottom && Enumerable.Range(0,layout.LineCount).All(i=>
            layout.GetEllipsisCount(i)==0 && layout.GetLineMax(i)<=text.Width-text.CompoundPaddingLeft-text.CompoundPaddingRight);

    // The status card has a fixed height, so a part that does not fit would be cut.
    internal static bool Whole(View part)
    {
        using var bounds=new global::Android.Graphics.Rect();
        return part.GetGlobalVisibleRect(bounds) && bounds.Height()==part.Height && bounds.Width()==part.Width;
    }

    internal async Task HomeStates(TestHost host, ThemeMode palette, FakeDropbox cloud, MoveDeleteWriter writer)
    {
        var id = palette.ToString().ToLowerInvariant();
        var resting = id + "-resting";
        const string renamed = "renamed.txt";
        var source = Path.Combine(host.Parent, Leaf);
        var target = Path.Combine(host.Parent, renamed);
        await Ready(() => main.HasWindowFocus && main.Navigation.SelectedItemId == Resource.Id.tab_home &&
            main.Page.FindViewById<TextView>(Resource.Id.home_headline) is { IsShown: true } advisory &&
            advisory.Text == ClientText.Get(ClientKey.EmptyPairs) && advisory.ContentDescription == advisory.Text &&
            !main.Page.IsLayoutRequested, "empty themed Home");
        var height = 0;
        runner.RunOnMainSync(() => height = main.Page.GetChildAt(0)!.Height);
        await host.Add(id, account:cloud);
        await host.Store.Pairs.SetNameAsync(id, Folder, default);
        await host.Add(resting, "/Resting");
        await host.Store.Pairs.SetNameAsync(resting, Resting, default);
        await host.Store.Pairs.SetPausedAsync([id,resting], true, default);
        await ScreensTests.RefreshPairs(runner,main);
        ShellNavigationTests.Pick(runner,()=>Id(Resource.Id.home_pair_picker),Folder);
        await Tap(()=>Named(ClientText.Get(ClientKey.ResumeSync)),"Resume selected pair");
        await Ready(()=>Seen is { Running:true },"resumed pair");
        await host.Settle(id);
        await Ready(() => Seen?.Activity?.Kind == PairActivityKind.Idle &&
            main.Page.GetChildAt(0)!.Height > 0 && !main.Page.IsLayoutRequested, "settled Home");
        Task Frames(string state, PairActivityKind? kind) => HomeFrames(palette, state, kind, height);
        await Frames("idle", PairActivityKind.Idle);
        await Tap(()=>Named(main.GetString(Resource.String.home_pause)),"Pause duration");
        await Ready(()=>Top!=main.Window!.DecorView && Id(global::Android.Resource.Id.Button2)!=null && Text(ClientText.Format(ClientKey.PauseQuestion,Folder))!=null,"Pause choices");
        Back();
        await Ready(()=>main.HasWindowFocus && Seen is { Running:true },"dismiss without pausing");
        writer.Destination = PathNames.Child(host.Definition(id).RemoteRoot, renamed);
        try {
            await File.WriteAllBytesAsync(source, [1,2,3]);
            await Frames("upload", PairActivityKind.Upload);
            const string blocked = "blocked";
            await ScreensTests.RecordNotice(host,id,blocked);
            await ScreensTests.RefreshPairs(runner,main);
            await Frames("upload-notices", PairActivityKind.Upload);
            await host.Call(ScreenHost.Method(CommandKeys.Ignore),new SetIgnored(id,blocked,true));
            await Ready(()=>Seen is { Notices:0 },"notice cleared while upload is active");
            writer.UploadRelease!.TrySetResult();
            await host.Settle(id);
            File.Move(source, target);
            await StageLimit.Run("provider rename", token => writer.Moved.Task.WaitAsync(token));
            await Frames("rename", PairActivityKind.Move);
        } finally {
            writer.UploadRelease!.TrySetResult();
            writer.Release.TrySetResult();
        }
        await host.Settle(id);
        await host.Call(ScreenHost.Method(CommandKeys.Pause), new SetPaused(true,id));
        await Frames("paused", null);
        await host.Store.Pairs.SetPairErrorAsync(id,nameof(TextKey.FailRootChanged),default);
        await ScreensTests.RefreshPairs(runner,main);
        await Frames("attention", null);
        await WorkFrames(palette, Seen!);
        foreach(var pair in new[]{id,resting}) {
            await host.Store.Pairs.RemoveAsync(pair,default);
            host.Accounts.Remove(pair);
        }
        File.Delete(target);
        await ScreensTests.RefreshPairs(runner,main);
        await Ready(() => main.Pairs.Count == 0 && Id(Resource.Id.home_pair_picker) == null, "empty after removing both pairs");
    }

    // A first sync from the reading to the copying, for the chosen pair and beside a second busy pair. With All Pairs the form of a pair that reads both sides fills the card, so the end of the card has a picture of its own.
    private async Task WorkFrames(ThemeMode palette, PairInfo live)
    {
        var reading=PairCardTests.Reading();
        var one=reading with {RepairLocalRows=251300,RepairLocalComplete=true};
        var compare=one with {Kind=PairActivityKind.Compare,RepairRemoteRows=1463000,RepairRemoteComplete=true};
        // Serve supplies the status, but Home still reads each pair's history from the fixture host.
        var upload=PairCardTests.Busy(main.Pairs.Single(p=>p.Definition.Name==Resting),new(PairActivityKind.Upload,Side.Local,Side.Remote,ItemCount:2));
        foreach(var (state,activity) in new[]{("read-both",reading),("read-one",one),("compare",compare),
            ("repair-folder",reading with {RepairFirstSync=null,RepairFolder="Projects"}),
            ("read-wait",reading with {Kind=PairActivityKind.WaitForDropbox,RetryAtUtc=DateTimeOffset.UtcNow.AddHours(1)}),
            ("copy",new PairActivityInfo(PairActivityKind.Download,Side.Remote,Side.Local,ItemCount:3,PlannedChanges:251000,ProcessedChanges:2140,RepairStartedAtUtc:reading.RepairStartedAtUtc))})
            await PairCardTests.Serve(runner,[PairCardTests.Busy(live,activity),upload],null,async()=>{
                View? Picker()=>main.Page.FindViewById(Resource.Id.home_pair_picker);
                foreach(var scope in new[]{ClientText.Get(ClientKey.AllPairs),Folder}) {
                    var name=$"home-{(scope==Folder?"selected":"all")}-{palette}-{state}";
                    await Ready(()=>Seen?.Activity==activity && Picker()?.IsShown==true,name);
                    bool other=false; runner.RunOnMainSync(()=>other=Picker()!.TooltipText!=scope);
                    if(other) ShellNavigationTests.Pick(runner,Picker,scope);
                    foreach(var end in new[]{false,true}) {
                        bool Painted()=>main.HasWindowFocus && Top==main.Window!.DecorView && Picker()?.TooltipText==scope && !main.Page.IsLayoutRequested;
                        await Ready(Painted,name);
                        runner.RunOnMainSync(()=>{var card=main.Page.FindViewById<ScrollView>(Resource.Id.home_viewport)!;card.ScrollTo(0,end?card.GetChildAt(0)!.Height:0);});
                        using var shot=await Settled(name+(end?"-end":""),Painted);
                        if(!end && profile=="large") runner.RunOnMainSync(()=>CheckWorkText(name,scope==Folder));
                        Save(shot,name+(end?"-end":""));
                    }
                }
            });
    }

    // Fits alone allows Android to break a word or a grouped number across lines.
    private void CheckWorkText(string step,bool single)
    {
        var pairs=main.Page.FindViewById<LinearLayout>(Resource.Id.home_pairs)!;
        var line=pairs.GetChildAt(0)!;
        var time=line.FindViewById<TextView>(single?Resource.Id.home_running:Resource.Id.home_line_time)!;
        var name=line.FindViewById<TextView>(single?Resource.Id.home_pair_name:Resource.Id.home_line_pair_name)!;
        var action=single?main.Page.FindViewById<TextView>(Resource.Id.home_headline)!:line.FindViewById<TextView>(Resource.Id.home_line_name)!;
        var fact=line.FindViewById<TextView>(Resource.Id.home_fact)!;
        Check.Require(name.IsShown && name.Text==Folder && time.IsShown && time.LineCount==1 && !string.IsNullOrEmpty(time.Text) &&
            action.IsShown && !string.IsNullOrEmpty(action.Text) && fact.IsShown && !string.IsNullOrEmpty(fact.Text),step+": missing work text");
        int indent=fact.CompoundPaddingLeft;
        Check.Require(name.Left==0 && name.CompoundPaddingLeft==indent && time.Left==indent,step+": name, time and fact do not align");
        var above=single?name:fact;
        Check.Require(time.Top>=((View)above.Parent!).Bottom && (single || name.Top>=((View)action.Parent!).Bottom),step+": crowded work text");
        foreach(var text in UiWait.Tree(pairs).OfType<TextView>().Where(v=>v.IsShown).Append(action).Distinct()) {
            var words=text.Text!;
            Check.Require(Fits(text),step+": clipped: "+words);
            for(int i=1;i<text.LineCount;i++) {
                int start=text.Layout!.GetLineStart(i);
                Check.Require(char.IsWhiteSpace(words[start-1]) || char.IsWhiteSpace(words[start]),$"{step}: split at {start}: {words}");
            }
        }
    }

    private const string Resting = "Resting";
    // The pair whose states are shown.
    private PairInfo? Seen => main.Pairs.SingleOrDefault(p=>p.Definition.Name==Folder);

    private async Task HomeFrames(ThemeMode palette,string state,PairActivityKind? kind,int height)
    {
        await Ready(() => main.Pairs.Count==2 && Seen is {} p && p.Activity?.Kind==kind && p.Definition.Rules.Paused==(kind==null) &&
            (p.ProblemText!=null)==(state=="attention") && p.Notices==(state is "attention" or "upload-notices"?1:0) &&
            main.HasWindowFocus, state);
        foreach (bool single in new[]{false,true}) {
            var name=$"home-{(single?"selected":"all")}-{palette}-{state}";
            var scope=single?Folder:ClientText.Get(ClientKey.AllPairs);
            View? Picker()=>main.Page.FindViewById(Resource.Id.home_pair_picker);
            bool select=false;
            runner.RunOnMainSync(()=>select=Picker()!.TooltipText!=scope);
            if(select)ShellNavigationTests.Pick(runner,Picker,scope);
            bool Painted()=>main.HasWindowFocus && Top==main.Window!.DecorView && main.Navigation.SelectedItemId==Resource.Id.tab_home &&
                Picker()?.TooltipText==scope && Seen!.Activity?.Kind==kind && !main.Page.IsLayoutRequested;
            await Ready(Painted,name);
            runner.RunOnMainSync(()=>CheckHome(palette,Seen!,single,height));
            using var shot=await Settled(name,Painted);
            Save(shot,name);
            if(state!="upload-notices")continue;
            await Tap(()=>Named(ClientText.OpenNotices(1)!),"Home notices");
            await Capture(name+"-sheet",()=>main.CurrentNotices is { RowsReady:true, hidden:false } sheet && sheet.overlay.IsShowing &&
                sheet.Id==(single?Seen!.Definition.Id:null) && Text("blocked")!=null);
            Back();
            await Ready(Painted,"return to unchanged Home scope");
        }
    }

    private void CheckHome(ThemeMode palette,PairInfo pair,bool single,int height)
    {
        var config=main.Resources!.Configuration!;
        var night=config.UiMode & global::Android.Content.Res.UiMode.NightMask;
        Check.Require(main.Appearance.Theme==palette && (night==global::Android.Content.Res.UiMode.NightYes)==(palette==ThemeMode.Dark) &&
            config.ScreenWidthDp==360 && config.FontScale==(profile=="large"?1.5f:1f),"Home capture configuration");
        var card=main.Page.GetChildAt(0)!;
        var phone=main.GetString(Resource.String.this_phone);
        var summary=HomeActivityCard.Summary(pair,DateTimeOffset.UtcNow,phone,DeviceWords.Device);
        var upload=pair.Activity?.Kind==PairActivityKind.Upload;
        var live=upload || pair.Activity?.Kind==PairActivityKind.Move;
        var paused=pair.Definition.Rules.Paused;
        var word=live?ClientText.Get(ClientKey.Working):pair.ProblemText!=null?ClientText.Get(ClientKey.NeedsAttention):ClientText.Get(paused?ClientKey.PausedState:ClientKey.HomeIdle);
        var headlineText=single && live?upload?"Uploading 1 file":"Renaming 1 item":word;
        var state=live?TrayState.Working:PairStateMapper.Map(single?[pair]:main.Pairs);
        var fin=UiWait.Tree(card).OfType<ImageView>().Single(v=>v is not ImageButton && v.Parent==Id(Resource.Id.home_headline)!.Parent);
        using var expected=ActivityIcon.Mark(main,state,main.Appearance.Badges,Resource.Dimension.home_fin_size);
        Check.Require(fin.Width==fin.Height && fin.Width>main.Resources.GetDimensionPixelSize(Resource.Dimension.activity_icon_size) &&
            fin.Drawable is global::Android.Graphics.Drawables.BitmapDrawable mark && mark.Bitmap!.Width==fin.Width &&
            expected.Bitmap!.SameAs(mark.Bitmap),"Home fin size and state");
        Check.Require(card.Height==height && main.Page.GetChildAt(1)!.Top==card.Bottom+((ViewGroup.MarginLayoutParams)card.LayoutParameters!).BottomMargin &&
            Id(Resource.Id.home_headline) is TextView { LineCount: 1 } headline && headline.Text==headlineText && headline.ContentDescription==headlineText,"fixed summary bounds and headline");
        var bar=Id(Resource.Id.home_line_progress) as ProgressBar;
        // Both views have a bar only with this name, so without it a missing bar would pass.
        Check.Require(!live || summary?.ProgressName!=null,"an operation with a known total has its progress");
        if(single) {
            Check.Require(Id(Resource.Id.home_line_name)==null && (Id(Resource.Id.home_pair_name) as TextView)?.Text==Folder,"the chosen pair has its own line");
            var side=live?upload?ClientText.Format(ClientKey.HomeNow,phone,ClientText.Get(ClientKey.Dropbox)):ClientText.Get(ClientKey.Dropbox):null;
            var fact=pair.ProblemText ?? (live?string.Join(main.GetString(Resource.String.row_separator),new[]{side,summary!.Note,summary.Reason,summary.ProgressText}.Where(part=>part!=null)):null);
            Check.Require((Id(Resource.Id.home_fact) as TextView)?.Text==fact && (Id(Resource.Id.home_fact_opens)!=null)==(pair.ProblemText!=null),"scoped problem, direction and count");
            Check.Require((Id(Resource.Id.home_running) as TextView)?.Text==summary?.Running,"the time only of a first sync or a Repair");
            Check.Require((bar!=null)==(summary?.ProgressName!=null) && (bar==null || !bar.Indeterminate && bar.Progress==(int)summary!.Percent),"determinate progress");
        } else {
            Check.Require(Id(Resource.Id.home_pair_name)==null,"All pairs has one line for each pair");
            var lines=UiWait.Tree(card).Where(v=>v.Id==Resource.Id.home_pairs).Cast<ViewGroup>().Single();
            string? Part(int line,int part)=>lines.GetChildAt(line)!.FindViewById<TextView>(part)!.Text;
            Check.Require(lines.ChildCount==2 && (live?Part(0,Resource.Id.home_line_name)==summary!.Headline && Part(0,Resource.Id.home_line_pair_name)==Folder:
                    Part(0,Resource.Id.home_line_name)==Folder && Part(0,Resource.Id.home_line_word)==word) &&
                Part(1,Resource.Id.home_line_name)==Resting && Part(1,Resource.Id.home_line_word)==ClientText.Get(ClientKey.PausedState),"name and status word of each pair, in order");
            Check.Require(!live || Part(0,Resource.Id.home_fact)==string.Join(main.GetString(Resource.String.row_separator),new[]{summary!.Note,summary.Reason,summary.ProgressText}.Where(part=>part!=null)),"the item and the count of a line");
            var progress=lines.GetChildAt(0)!.FindViewById<ProgressBar>(Resource.Id.home_line_progress)!;
            Check.Require((progress.Visibility==ViewStates.Visible)==(summary?.ProgressName!=null) && Enumerable.Range(0,lines.ChildCount).All(i=>Whole(lines.GetChildAt(i)!)),"a bar only for a known total, and whole lines");
        }
        var buttons=UiWait.Tree(card).OfType<Google.Android.Material.Button.MaterialButton>().Where(b=>b.IsShown).ToArray();
        var action=paused?ClientText.Get(ClientKey.ResumeSync):main.GetString(Resource.String.home_pause);
        Check.Require(buttons.Select(b=>b.ContentDescription).SequenceEqual(new[]{ClientText.OpenNotices(pair.Notices),single?action:null,
            string.Format(main.GetString(Resource.String.pair_action),ClientText.Get(ClientKey.Pair),single?Folder:ClientText.Get(ClientKey.AllPairs))}.Where(x=>x!=null)),"no Home Repair or Cancel, and the pair picker last");
        var picker=buttons.Last();
        using var link=ActivityIcon.Sign(main,GlyphPaths.Link,chosen:single);
        Check.Require(string.IsNullOrEmpty(picker.Text) && picker.Activated==single && picker.Icon is global::Android.Graphics.Drawables.BitmapDrawable sign && link.Bitmap!.SameAs(sign.Bitmap),"the pair picker is a sign, with a dot for a chosen pair");
        if(single && !paused) {
            using var pause=ActivityIcon.Sign(main,GlyphPaths.Pause);
            Check.Require(buttons[^2].Icon is global::Android.Graphics.Drawables.BitmapDrawable image &&
                pause.Bitmap!.SameAs(image.Bitmap) && buttons[^2].TooltipText==action,"Pause glyph and long press");
        }
    }
}
