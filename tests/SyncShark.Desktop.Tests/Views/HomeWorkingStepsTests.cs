using System.Windows;
using Massdex.SyncShark.Desktop.Presentation;
using System.Windows.Controls.Primitives;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.Home;
using SyncShark.Core.Contracts;
using static Massdex.SyncShark.Desktop.Tests.Views.XamlSmokeTests;
using K = SyncShark.Core.Contracts.PairActivityKind;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>Checks the live Home card as one mounted view moves between operation steps.</summary>
[Collection(nameof(WpfCollection))]
public sealed class HomeWorkingStepsTests(WpfTestApp wpf)
{
    /// <summary>Live text changes, including overflow, must not move the following panels.</summary>
    // Desktop content width: ShellWidth minus ExpandedRailColumn.
    [Theory, InlineData("Light",1044), InlineData("Dark",1044), InlineData("Light",840), InlineData("Dark",840), InlineData("Light",544), InlineData("Dark",544)]
    [InlineData("Light",1044,1.75)]
    public void Home_renders_the_observed_detail_of_each_working_step(string theme,int width,double? dpi=null) => wpf.Run(app => {
        var resources=app.Resources.MergedDictionaries; var previous=resources[0];
        resources[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
        var pair=TestHost.Pair("a","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="sample"};
        var second=pair with {Definition=pair.Definition with {Id="b",Name="Pair B"},Activity=new(K.ReadFile,ReadPath:"Archive.txt")};
        var third=second with {Definition=second.Definition with {Id="c",Name="Pair C"},Activity=new(K.ReadFile,ReadPath:"Last.txt")};
        var host=new StatusPairsHost(new([pair,second,third])); host.Set(pair);
        var reader=new TestHostProxy(TestHost.CreateHost());
        var today=new DateTimeOffset(DateTime.Today.AddHours(1));
        reader.ListLogsHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new Page<RunInfo>([new("sample",today.UtcDateTime,true)],null)));
        reader.ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage([],0,null)));
        var home=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{},reader:reader);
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
        (Size Size,double Y)? initial=null;
        try {
            Render("all-idle",new(K.Idle),"Watching");
            Render("all-idle-notices",new(K.Idle));
            Render("all-paused",null,"Paused");
            Render("all-apply",upload,"Uploading 8 files","2 of 12");
            Assert.Equal(0,viewport.ScrollableHeight);
            Render("idle",new(K.Idle));
            Render("delete",new(K.Delete,WriteSide:Side.Remote,ItemCount:4,PlannedChanges:12,ProcessedChanges:5),"Removing 4 items","Dropbox");
            Assert.Contains("5 of 12",VisibleText(card));
            Assert.Equal(TrayState.Working,home.State);
            Render("idle-notices",new(K.Idle));
            Assert.Equal(TrayState.NeedsAttention,home.State);
            Render("remote",wait,"Waiting for Dropbox changes to be read");
            Render("page",new(K.CheckRemote,DropboxPage:3),"Checking Dropbox changes","Dropbox page 3");
            Render("pc",new(K.ReadLocal,ReadPath:"Notes/Budget.txt",ItemCount:48),"Checking PC changes","Pair A");
            foreach(var leaf in new[]{"Budget.txt","Plan.txt"})
                Render("scan-"+leaf,new(K.ReadLocal,ReadPath:deep+leaf,ItemCount:48),"Checking PC changes");
            Render("dropbox",new(K.CheckRemote,ReadPath:"Reports/April.pdf",DropboxPage:3),"Checking Dropbox changes","Dropbox page 3");
            Render("compare",new(K.Compare,ReadPath:"Images/Cover.png",ItemCount:18),"Comparing changes");
            Render("plan",new(K.Apply,PlannedChanges:12,ProcessedChanges:0),"Processing this batch","0 of 12");
            Render("apply",upload,"Uploading 8 files","2 of 12","This PC","Dropbox","Pair A");
            Render("next",upload with {ProcessedChanges=3},"3 of 12");
            Render("save",new(K.Record,WritePath:"Notes/Plan.txt",ItemCount:7),"Saving sync results");
            Render("wait",new(K.WaitForDropbox,ReadPath:"Contracts/Offer.pdf",RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1)),"Waiting for Dropbox to accept requests","Retry in");
            Render("repair",new(K.ReadBoth,ReadPath:"Documents/Archive",ItemCount:64,DropboxPage:4,RepairFolder:"Documents"),"Repairing Documents","64 PC items seen; Dropbox page 4");
            Render("replay",new(K.Apply,PlannedChanges:1000,ProcessedChanges:453),"Processing this batch");
            Render("download",new(K.Download,ReadPath:"Files/Plan.txt",FileSize:512),"Downloading 1 file","Dropbox","This PC");
            Render("group",new(K.FinishUpload,ItemCount:3),"Finishing upload of 3 files");
            foreach(bool folder in new[]{false,true}) {
                var move=new PairActivityInfo(K.Move,Side.Remote,Side.Remote,"A/Reports","A/Archive") {IsFolder=folder,Reason="Changed on This PC"};
                Render(folder?"folder-rename":"file-rename",move,"Renaming 1 item","Dropbox");
                Render(folder?"folder-move":"file-move",move with {WritePath="B/Reports"},"Moving 1 item","Dropbox");
            }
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
        } finally { home.ShowActivity(false); home.StopHistory(); resources[0]=previous; }

        void Layout() {
            view.Measure(new Size(width,view.Height)); view.Arrange(new Rect(0,0,width,view.Height)); view.UpdateLayout();
            var bounds=(card.RenderSize,following.TranslatePoint(new(),view).Y);
            initial??=bounds; Assert.Equal(initial.Value,bounds);
        }
        void Render(string step,PairActivityInfo? activity,params string[] details) {
            var current=pair with {Running=activity!=null,CurrentLog=activity==null?null:"sample",Activity=activity,Notices=step is "delete" or "idle-notices" or "all-idle-notices"?6:step=="replay"?28:activity?.Kind==K.Upload?1:0};
            if(step is "paused" or "all-paused") current=current with {Definition=pair.Definition with {Rules=pair.Definition.Rules with {Paused=true}}};
            bool all=step is "all" or "overflow" || step.StartsWith("all-",StringComparison.Ordinal);
            PairInfo[] pairs=step switch { "empty"=>[], "all"=>[current,second], "overflow"=>[current,second,third],
                _ when all=>[current,second with {Running=current.Running,Activity=null,CurrentLog=null,Definition=second.Definition with {Rules=current.Definition.Rules}}], _=>[current] };
            host.Set(pairs); home.ApplyStatus(new(new(ApiResult.Ok),new("sample",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),pairs),false);
            home.SelectedPairId=all ? string.Empty : pair.Definition.Id;
            home.ShowActivity(true); Layout();
            var text=string.Join("\n",VisibleText(card));
            foreach(var detail in details) Assert.Contains(detail,text);
            Assert.Equal(TextWrapping.NoWrap,headline.TextWrapping); Assert.Equal(headline.Text,headline.ToolTip);
            Assert.Equal(TextTrimming.CharacterEllipsis,headline.TextTrimming);
            Assert.DoesNotContain("File:",text);
            Assert.DoesNotContain("Contents:",text);
            Assert.DoesNotContain("Reason:",text);
            if(home.Card is {} projected) {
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
                Assert.Same(app.FindResource("IconButton"),link.Style);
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
            if(dpi is null && Environment.GetEnvironmentVariable("SYNC_SHARK_HOME_SCREENSHOTS") is {} directory)
                WpfPng.Save(view,width,(int)view.Height,directory,$"Home-{theme}-{width}-{step}.png");
        }
    });

    private static IEnumerable<string> VisibleText(DependencyObject parent) {
        if(parent is UIElement {Visibility:not Visibility.Visible}) yield break;
        if(parent is TextBlock block) yield return block.Text;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            foreach(var text in VisibleText(VisualTreeHelper.GetChild(parent,i))) yield return text;
    }
}
