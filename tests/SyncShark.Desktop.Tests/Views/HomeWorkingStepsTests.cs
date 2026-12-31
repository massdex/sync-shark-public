using Massdex.SyncShark.Desktop.Presentation;
using System.Windows.Controls.Primitives;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using System.Windows.Automation;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;
using SyncShark.Core.Contracts;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks the live Home card as one mounted view moves between operation steps.</summary>
[Collection(nameof(WpfCollection))]
public sealed class HomeWorkingStepsTests(WpfTestApp wpf)
{
    /// <summary>Live text changes, including overflow, must not move the following panels.</summary>
    // Desktop content width: ShellWidth minus ExpandedRailColumn.
    // The last width is that of the smallest window: ShellMinWidth minus CollapsedRailColumn.
    [Theory, InlineData("Light",1044), InlineData("Dark",1044), InlineData("Light",840), InlineData("Dark",840), InlineData("Light",544), InlineData("Dark",544), InlineData("Light",442), InlineData("Dark",442)]
    [InlineData("Light",1044,1.75), InlineData("Dark",1044,1.75), InlineData("Light",1044,1.25), InlineData("Light",1044,1.5), InlineData("Light",1044,2.0), InlineData("Light",1044,2.25), InlineData("Light",1044,2.5)]
    public void Home_renders_the_observed_detail_of_each_working_step(string theme,int width,double? dpi=null) => wpf.Run(theme, app => {
        var pair=TestHost.Pair("a","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="sample"};
        var second=pair with {Definition=pair.Definition with {Id="b",Name="Pair B"},Activity=new(K.ReadFile,ReadPath:"Archive.txt")};
        var third=second with {Definition=second.Definition with {Id="c",Name="Pair C"},Activity=new(K.ReadFile,ReadPath:"Last.txt")};
        var host=new StatusPairsHost(new([pair,second,third])); host.Set(pair);
        var reader=new TestHostProxy(TestHost.CreateHost());
        var today=new DateTimeOffset(DateTime.Today.AddHours(1));
        reader.ListLogsHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("sample",today.UtcDateTime,true)],null)));
        reader.ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([],0,null)));
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader);
        var view=new HomeView {DataContext=home,Width=width,Height=600,FontFamily=new FontFamily("Segoe UI"),FontSize=13,
            UseLayoutRounding=true,Background=(Brush)app.FindResource("Canvas"),Foreground=(Brush)app.FindResource("Ink")};
        if(dpi is double factor) VisualTreeHelper.SetRootDpi(view,new DpiScale(factor,factor));
        var page=(Grid)((ScrollViewer)view.Content).Content;
        var card=(Border)page.Children[1]; var following=page.Children[2];
        var viewport=Assert.IsType<ScrollViewer>(card.Child);
        var headline=(TextBlock)view.FindName("LiveHeadline");
        var upload=new PairActivityInfo(K.Upload,Side.Local,Side.Remote,"Notes/Plan.txt","Notes/Plan.txt",8,3,512,1024,PlannedChanges:12,ProcessedChanges:2);
        var wait=new PairActivityInfo(K.WaitForObservations,Side.Remote);
        var deep=string.Concat(Enumerable.Repeat("Reference material/Quarterly reports/",5));
        var general=global::SyncShark.Core.Contracts.Text.Get(TextKey.RequestFailed);
        (Size Size,double Y)? initial=null;
        var missing=new List<string>();
        try {
            Render("all-idle",new(K.Idle),"Watching");
            Render("all-idle-notices",new(K.Idle));
            Render("all-paused",null,"Paused");
            Render("all-apply",upload,"Uploading 8 files","2 of 12");
            Assert.Equal(0,viewport.ScrollableHeight);
            Render("busy-two",upload,"Uploading 8 files","2 of 12","Pair A","Downloading 3 files","5 of 20","Pair B");
            Assert.Equal(0,viewport.ScrollableHeight);
            foreach(var action in new[]{"Uploading 8 files","Downloading 3 files"}) {
                var words=FindVisualChildren<TextBlock>(card).Single(t=>t.Name=="Action" && t.Text==action);
                var row=(DockPanel)words.Parent;
                var direction=FindVisualChildren<StackPanel>(row).Single(p=>p.Name=="Direction");
                Assert.True(direction.TranslatePoint(new(direction.ActualWidth,0),row).X<=words.TranslatePoint(new(),row).X);
                Assert.InRange(words.TranslatePoint(new(0,words.ActualHeight/2),row).Y,0,direction.ActualHeight);
            }
            Render("busy-three",upload,"Uploading 8 files","Downloading 3 files","Pair C");
            Assert.True(viewport.ScrollableHeight>0);
            Render("idle",new(K.Idle));
            Render("delete",new(K.Delete,WriteSide:Side.Remote,ItemCount:4,PlannedChanges:12,ProcessedChanges:5),"Removing 4 items","Dropbox");
            Assert.Contains("5 of 12",VisibleText(card));
            Assert.Equal(TrayState.Working,home.State);
            Render("idle-notices",new(K.Idle));
            Assert.Equal(TrayState.NeedsAttention,home.State);
            Render("remote",wait,"Waiting for Dropbox changes to be read");
            Render("page",new(K.CheckRemote,DropboxPage:3),"Checking Dropbox changes","Dropbox page 3");
            Render("pc",new(K.ReadLocal,ReadPath:"Notes/Budget.txt",ItemCount:48),"Checking PC changes","Pair A","48 items in this journal batch");
            foreach(var leaf in new[]{"Budget.txt","Plan.txt"})
                Render("scan-"+leaf,new(K.ReadLocal,ReadPath:deep+leaf,ItemCount:48),"Checking PC changes");
            Render("dropbox",new(K.CheckRemote,ReadPath:"Reports/April.pdf",DropboxPage:3),"Checking Dropbox changes","Dropbox page 3");
            Render("compare",new(K.Compare,ReadPath:"Images/Cover.png",ItemCount:18),"Comparing changes");
            foreach(var (side,difference) in new[]{("pc","Edited on This PC"),("dropbox","Edited on Dropbox"),("both","Edited on This PC and Dropbox"),("folder","Changed on This PC")})
                Render("compare-"+side,new(K.Compare,ReadPath:"Images/Cover.png",ItemCount:18,PlannedChanges:18,ProcessedChanges:0) {Reason=difference},"Comparing changes","Cover.png  "+difference,"0 of 18");
            Render("compare-before",new(K.Compare,ReadPath:"Images/Cover.png",ItemCount:18,PlannedChanges:18,ProcessedChanges:0),"Cover.png");
            Render("scan-before",new(K.Apply,PlannedChanges:5,ProcessedChanges:5,RepairFolder:"Documents"),"Processing this batch","5 of 5");
            var now=DateTimeOffset.UtcNow;
            var scan=new PairActivityInfo(K.ReadBoth,ReadPath:"Letters/Offer.pdf",DropboxPage:240,RepairFolder:@"C:\Pair",RepairLocalRows:212400,RepairRemoteRows:402000,
                RepairLocalComplete:false,RepairRemoteComplete:false,RepairStartedAtUtc:now.AddMinutes(-6),RepairFirstSync:true);
            Scan("scan-both",scan,0,"First Sync","Reading files",$"{212400:N0} found so far","Reading the file list",$"{402000:N0} found so far","Step 1 of 2. Dropbox page 240, total not known yet.","Running for 6 min");
            var ended=scan with {Kind=K.CheckRemote,DropboxPage=1590,RepairLocalRows=251300,RepairRemoteRows=1204000,RepairLocalComplete=true,RepairStartedAtUtc=now.AddMinutes(-72)};
            Scan("scan-one-ended",ended,1,"Files read",$"{251300:N0} found\n","Reading the file list",$"{1204000:N0} found so far",$"Dropbox page {1590:N0}","Running for 1 h 12 min");
            var compared=ended with {Kind=K.Compare,DropboxPage=null,RepairRemoteRows=1463000,RepairRemoteComplete=true,RepairStartedAtUtc=now.AddMinutes(-80)};
            Scan("scan-compare",compared,2,"File list read",$"{1463000:N0} found\n","Comparing both sides","Step 2 of 2","Running for 1 h 20 min");
            Scan("scan-folder",scan with {RepairFolder="Documents",RepairFirstSync=false},0,"Repair: Documents");
            Scan("scan-wait",scan with {Kind=K.WaitForDropbox,DropboxPage=null,RetryAtUtc=now.AddMinutes(1)},0,"Waiting to read from Dropbox",$"{212400:N0} found so far",$"{402000:N0} found so far","Retrying in","Running for 6 min");
            var copy=new PairActivityInfo(K.Download,Side.Remote,Side.Local,ItemCount:3,PlannedChanges:251000,ProcessedChanges:2140,RepairStartedAtUtc:now.AddMinutes(-85));
            Render("scan-copy",copy,"Downloading 3 files",$"{2140:N0} of {251000:N0}","Running for 1 h 25 min");
            Assert.Equal(0,viewport.ScrollableHeight);
            Render("all-scan-copy",copy,"Downloading 3 files","Pair A","Running for 1 h 25 min");
            Assert.Equal(0,viewport.ScrollableHeight);
            Render("all-scan",scan,"First Sync","Reading files","Pair A","Running for 6 min");
            Render("all-scan-two",compared,"First Sync","Comparing both sides","Pair A","Repair: Documents","7 found so far","Pair B");
            Render("all-scan-two-end",compared,"Pair B");
            viewport.ScrollToTop();
            Layout();
            Render("plan",new(K.Apply,PlannedChanges:12,ProcessedChanges:0),"Processing this batch","0 of 12");
            Render("apply",upload,"Uploading 8 files","2 of 12","This PC","Dropbox","Pair A");
            Render("next",upload with {ProcessedChanges=3},"3 of 12");
            Render("save",new(K.Record,WritePath:"Notes/Plan.txt",ItemCount:7),"Saving sync results");
            Render("wait",new(K.WaitForDropbox,ReadPath:"Contracts/Offer.pdf",RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1)),"Waiting to read from Dropbox","Offer.pdf  Dropbox is throttling requests","Retrying in");
            Render("wave",new(K.Compare,ItemCount:2,PlannedChanges:5,ProcessedChanges:2),"Comparing changes","2 of 5");
            Render("wave-wait",new(K.WaitForDropbox,RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1),PlannedChanges:5,ProcessedChanges:2),"Retrying in","; 2 of 5");
            Render("replay",new(K.Apply,PlannedChanges:1000,ProcessedChanges:453),"Processing this batch");
            Render("download",new(K.Download,ReadPath:"Files/Plan.txt",FileSize:512),"Downloading 1 file","Dropbox","This PC","Pair A");
            Render("group",new(K.FinishUpload,ItemCount:3),"Finishing upload of 3 files");
            foreach(bool folder in new[]{false,true}) {
                var move=new PairActivityInfo(K.Move,Side.Remote,Side.Remote,"A/Reports","A/Archive") {IsFolder=folder,Reason="Changed on This PC"};
                Render(folder?"folder-rename":"file-rename",move,"Renaming 1 item","Dropbox");
                Render(folder?"folder-move":"file-move",move with {WritePath="B/Reports"},"Moving 1 item","Dropbox");
            }
            Render("upload-one",new(K.Upload,Side.Local,Side.Remote,"Notes/Plan.txt","Notes/Plan.txt",BytesDone:512,BytesTotal:1024,PlannedChanges:12,ProcessedChanges:2) {Reason="This file is missing on Dropbox"},"Uploading 1 file","2 of 12");
            Render("upload-many",upload with {Reason="This file is missing on Dropbox"},"Uploading 8 files","2 of 12");
            Render("download-many",new(K.Download,Side.Remote,Side.Local,"Files/Plan.txt","Files/Plan.txt",BytesDone:512,BytesTotal:1024,PlannedChanges:12,ProcessedChanges:2),"Downloading 1 file","2 of 12");
            Render("move-long",new(K.Move,Side.Remote,Side.Remote,"Reports/Quarterly report of the northern region, first draft.docx","Archive/2026/Quarterly report of the northern region, first draft.docx") {IsFolder=false,Reason="Changed on This PC"},
                "Moving 1 item","Quarterly report of the northern region, first draft.docx -> Archive/2026/Quarterly report of the northern region, first draft.docx  Changed on This PC");
            Render("wait-send",new(K.WaitForDropbox,WriteSide:Side.Remote,ReadPath:"Photos/Hillside.jpg",RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1),PlannedChanges:12,ProcessedChanges:2),"Waiting to send to Dropbox","Hillside.jpg  Dropbox is throttling requests","Retrying in","; 2 of 12");
            Render("wait-unnamed",new(K.WaitForDropbox,RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1)),"Waiting to read from Dropbox","Dropbox is throttling requests");
            Render("wait-pair",new(K.WaitForRetry,RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1),WaitReason:"The folder of this pair cannot be read."),"Waiting to retry","The folder of this pair cannot be read.","Retrying in");
            Render("wait-technical",new(K.WaitForRetry,RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1),WaitReason:general),"Waiting to retry",general);
            Render("all-paused-full",upload,"Uploading 8 files","Pair B","Waiting for disk space");
            Render("paused-notices",null,"Notices; Paused, until ");
            Render("untick",new(K.Delete,WriteSide:Side.Local,WritePath:"Projects/Garden") {Reason="Folder selection changed"},"Removing 1 item","Garden  Folder selection changed","This PC");
            Render("paused-until",null,"Paused, until ");
            Render("all-mixed",upload,"Uploading 8 files","Paused, until ","Waiting for the network","Needs attention","Folder missing");
            Render("all-mixed-end",upload,"Folder missing");
            viewport.ScrollToTop(); Layout();
            Render("running",new(K.Apply,ProcessedChanges:27),"27 plan items processed");
            Render("off",null); Assert.Equal("Off",headline.Text);
            Render("paused",null,"Paused"); Render("empty",null);
            Render("all",new(K.ReadFile,ReadPath:"Notes/Plan.txt"),"Pair A","Reading 1 file","Pair B");
            var external=FindVisualChildren<Button>(following).Single(b=>b.Command==home.NoticesPage);
            Assert.Equal(Visibility.Visible,external.Visibility); Assert.True(external.IsEnabled);
            Render("overflow",upload,"Pair B","Pair C","Reading 1 file");
            Assert.True(viewport.Focusable); Assert.True(viewport.ScrollableHeight>0);
            System.Windows.Controls.Primitives.ScrollBar.PageDownCommand.Execute(null,viewport); Layout();
            Assert.True(viewport.VerticalOffset>0);
            viewport.ScrollToBottom(); Layout(); Assert.Equal(viewport.ScrollableHeight,viewport.VerticalOffset);
            var last=FindVisualChildren<TextBlock>(card).Single(t=>t.Text=="Pair C");
            // Compare rendered edges: fractional DPI can put the same pixel a few ULPs apart in DIPs.
            var scale=VisualTreeHelper.GetDpi(viewport).DpiScaleY;
            var top=last.TranslatePoint(new(),viewport).Y;
            Assert.InRange(Math.Round(top*scale),0,Math.Round(viewport.ViewportHeight*scale)-Math.Round(last.ActualHeight*scale));
            Render("again",wait,"Waiting for Dropbox changes to be read"); Assert.Equal(0,viewport.VerticalOffset);
            // WPF retains the overflow step's ScrollToBottom request even when the shorter card clamps its offset to zero.
            viewport.ScrollToTop(); Layout();
            reader.ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(HomeRefreshTests.CompletedLines(today),4,null)));
            home.Reload(); Layout();
            Render("completed",upload with {Reason="This file is missing on Dropbox"},"Uploading 8 files");
            Assert.Contains("New folder synced to PC",VisibleText(view.RecentList));
            Assert.Empty(FindVisualChildren<ToggleButton>(card));
            home.TogglePause.Execute(null); Assert.NotEmpty(home.Output);
            home.ErrorMessage=string.Join(Environment.NewLine,Enumerable.Repeat("Connection interrupted",12));
            Layout(); Assert.True(viewport.ScrollableHeight>0);
            Assert.Contains(home.Output,VisibleText(card)); Assert.Contains(home.ErrorMessage,VisibleText(card));
            Assert.Empty(missing);
        } finally { home.ShowActivity(false); home.StopHistory(); }

        // The form of one pair fits without scrolling, names no file, and has the pair in the row of its title.
        void Scan(string step,PairActivityInfo activity,int ended,params string[] details) {
            Render(step,activity,details);
            Assert.DoesNotContain("Offer.pdf",string.Join("\n",VisibleText(card)));
            Assert.Equal(0,viewport.ScrollableHeight);
            var shown=FindVisualChildren<CommandGlyph>(card).Where(IsShown).ToArray();
            Assert.Equal(ended,shown.Count(glyph=>glyph.IconName=="check"));
            var link=Assert.Single(shown,glyph=>glyph.IconName=="link");
            Assert.InRange(link.TranslatePoint(new(0,link.ActualHeight/2),headline).Y,0,headline.ActualHeight);
            Assert.True(link.TranslatePoint(new(),headline).X>=headline.ActualWidth);
        }
        bool IsShown(FrameworkElement element) {
            for(DependencyObject at=element;at!=card;at=VisualTreeHelper.GetParent(at))
                if(at is UIElement {Visibility:not Visibility.Visible}) return false;
            return true;
        }
        void Layout() {
            view.Measure(new Size(width,view.Height)); view.Arrange(new Rect(0,0,width,view.Height)); view.UpdateLayout();
            var bounds=(card.RenderSize,following.TranslatePoint(new(),view).Y);
            initial??=bounds; Assert.Equal(initial.Value,bounds);
        }
        void Render(string step,PairActivityInfo? activity,params string[] details) {
            var current=pair with {Running=activity!=null,CurrentLog=activity==null?null:"sample",Activity=activity,Notices=step is "delete" or "idle-notices" or "all-idle-notices"?6:step=="replay"?28:activity?.Kind==K.Upload?1:0};
            if(step=="paused-until") current=Paused(pair);
            if(step=="paused-notices") current=Paused(pair) with {Notices=6};
            if(step is "paused" or "all-paused") current=current with {Definition=pair.Definition with {Rules=pair.Definition.Rules with {Paused=true}}};
            bool all=step is "all" or "overflow" or "busy-two" or "busy-three" || step.StartsWith("all-",StringComparison.Ordinal);
            PairInfo[] pairs=step switch { "empty"=>[], "all"=>[current,second], "overflow"=>[current,second,third],
                "busy-two"=>[current,Busy(second)], "busy-three"=>[current,Busy(second),Busy(third)],
                "all-scan-two" or "all-scan-two-end"=>[current,second with {Activity=new(K.ReadBoth,DropboxPage:3,RepairFolder:"Documents",RepairLocalRows:7,RepairRemoteRows:2000,
                    RepairLocalComplete:false,RepairRemoteComplete:false,RepairStartedAtUtc:DateTimeOffset.UtcNow.AddSeconds(-40),RepairFirstSync:false)}],
                "all-paused-full"=>[current,Paused(second) with {Phase=nameof(PairPhase.DiskFull)}],
                "all-mixed" or "all-mixed-end"=>[second with {Running=false,ProblemText="Folder missing"},third with {Running=false,HoldReason="Waiting for the network"},
                    Paused(third with {Definition=third.Definition with {Id="d",Name="Pair D"}}),second with {Activity=new(K.Idle),Definition=second.Definition with {Id="e",Name="Pair E"}},current],
                _ when all=>[current,second with {Running=current.Running,Activity=null,CurrentLog=null,Definition=second.Definition with {Rules=current.Definition.Rules}}], _=>[current] };
            host.Set(pairs); home.ApplyStatus(new(new(ApiResult.Ok),new("sample",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),pairs),false);
            home.SelectedPairId=all ? string.Empty : pair.Definition.Id;
            home.ShowActivity(true); Layout();
            if(step is "all-mixed-end" or "all-scan-two-end") { viewport.ScrollToBottom(); Layout(); }
            var text=string.Join("\n",VisibleText(card));
            foreach(var label in new[]{"File:","Contents:","Reason:"}) Assert.DoesNotContain(label,text);
            if(activity?.Kind is K.Upload or K.Download or K.FinishUpload)
                foreach(var hidden in new[]{"Plan.txt","512 B","missing on Dropbox"}) Assert.DoesNotContain(hidden,text);
            missing.AddRange(details.Where(detail=>!text.Contains(detail,StringComparison.Ordinal)).Select(detail=>step+": "+detail));
            Assert.Equal(TextWrapping.NoWrap,headline.TextWrapping); Assert.Equal(headline.Text,headline.ToolTip);
            Assert.Equal(TextTrimming.CharacterEllipsis,headline.TextTrimming);
            if(home.Card is {} projected) {
                var line=FindVisualChildren<TextBlock>(card).Single(t=>t.Name=="Detail");
                Assert.Equal(projected.Contents,line.ToolTip);
                Assert.Equal(projected.Contents??string.Empty,AutomationProperties.GetName(line));
                var meter=FindVisualChildren<ProgressBar>(card).Single(p=>p.Name=="TransferProgress");
                Assert.Equal(projected.ProgressName!=null,meter.Visibility==Visibility.Visible);
                if(projected.ProgressName!=null) {
                    var count=FindVisualChildren<TextBlock>(card).Single(t=>t.Text==projected.ProgressText);
                    Assert.True(count.TranslatePoint(new(),meter).X>=meter.ActualWidth);
                    Assert.InRange(meter.TranslatePoint(new(),count).Y,0,count.ActualHeight);
                }
            }
            var link=FindVisualChildren<Button>(card).Single(b=>b.Command==home.NoticesPage);
            Assert.Equal(current.Notices>0 ? Visibility.Visible : Visibility.Collapsed,link.Visibility);
            if(current.Notices>0) {
                var label=current.Notices==1 ? "1 notice" : $"{current.Notices} notices";
                Assert.DoesNotContain(label,text);
                Assert.Equal(label,link.ToolTip);
                Assert.Equal(label,AutomationProperties.GetName(link));
                Assert.True(link.IsEnabled);
                Assert.Same(app.FindResource("DangerIconButton"),link.Style);
                Assert.Equal("attention",Assert.IsType<CommandGlyph>(link.Content).IconName);
            }
            if(!all && activity?.Kind==K.Upload) {
                var icons=FindVisualChildren<CommandGlyph>(card);
                Assert.Contains(icons,g=>g.IconName=="link");
                var arrow=icons.Single(g=>g.Name=="Arrow");
                Assert.Equal("FilterUpload",arrow.IconName);
                Assert.Equal(90,Assert.IsType<RotateTransform>(arrow.LayoutTransform).Angle);
                var bar=FindVisualChildren<ProgressBar>(card).Single(p=>p.Name=="TransferProgress");
                Assert.Equal(100*((double)activity.ProcessedChanges!.Value/activity.PlannedChanges!.Value),bar.Value); Assert.Equal(0,viewport.VerticalOffset); Assert.Equal(0,viewport.ScrollableHeight);
                Assert.True(bar.ActualHeight>0 && link.ActualHeight>0);
                Assert.True(link.TranslatePoint(new(0,link.ActualHeight),viewport).Y<=viewport.ViewportHeight);
            }
            if(Environment.GetEnvironmentVariable("SYNC_SHARK_HOME_SCREENSHOTS") is not {} directory) return;
            var scale=dpi??1;
            WpfPng.Save(view,width,(int)view.Height,directory,$"Home-{theme}-{width}-{step}-{scale*100}.png",scale);
        }
        static PairInfo Busy(PairInfo pair) => pair with {Activity=new(K.Download,Side.Remote,Side.Local,"Files/Plan.txt","Files/Plan.txt",3,BytesDone:512,BytesTotal:1024,PlannedChanges:20,ProcessedChanges:5)};
        static PairInfo Paused(PairInfo pair) => pair with {Running=false,CurrentLog=null,Activity=null,Definition=pair.Definition with {Rules=pair.Definition.Rules with {Paused=true,ResumeAt=DateTime.Today.AddDays(1).AddHours(9)}}};
    });

    private static IEnumerable<string> VisibleText(DependencyObject parent) {
        if(parent is UIElement {Visibility:not Visibility.Visible}) yield break;
        if(parent is TextBlock block) yield return new System.Windows.Documents.TextRange(block.ContentStart,block.ContentEnd).Text;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach(var text in VisibleText(VisualTreeHelper.GetChild(parent,i))) yield return text;
    }
}
