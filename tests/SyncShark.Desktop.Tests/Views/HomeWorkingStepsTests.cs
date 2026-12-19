using System.Windows;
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
    [Theory, InlineData("Light",840), InlineData("Dark",840), InlineData("Light",544), InlineData("Dark",544)]
    public void Home_renders_the_observed_detail_of_each_working_step(string theme,int width) => wpf.Run(app => {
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
        var page=(Grid)((ScrollViewer)view.Content).Content;
        var card=(Border)page.Children[1]; var following=page.Children[2];
        var viewport=Assert.IsType<ScrollViewer>(card.Child);
        var headline=(TextBlock)view.FindName("LiveHeadline");
        var upload=new PairActivityInfo(K.Upload,Side.Local,Side.Remote,"Notes/Plan.txt","Notes/Plan.txt",8,3,512,1024,PlannedChanges:12,ProcessedChanges:2);
        var wait=new PairActivityInfo(K.WaitForObservations,Side.Remote);
        var deep=string.Concat(Enumerable.Repeat("Reference material/Quarterly reports/",5));
        (Size Size,double Y)? initial=null;
        try {
            Render("idle",new(K.Idle));
            Render("remote",wait,"Waiting for Dropbox changes to be read");
            Render("page",new(K.CheckRemote,DropboxPage:3),"Checking Dropbox changes","Progress: Dropbox page 3");
            Render("pc",new(K.ReadLocal,ReadPath:"Notes/Budget.txt",ItemCount:48),"Checking PC changes","Contents: 48 items in this journal batch","Item: Budget.txt");
            foreach(var leaf in new[]{"Budget.txt","Plan.txt"})
                Render("scan-"+leaf,new(K.ReadLocal,ReadPath:deep+leaf,ItemCount:48),"Item: "+leaf);
            Render("dropbox",new(K.CheckRemote,ReadPath:"Reports/April.pdf",DropboxPage:3),"Checking Dropbox changes","Progress: Dropbox page 3","Item: April.pdf");
            Render("compare",new(K.Compare,ReadPath:"Images/Cover.png",ItemCount:18),"Comparing changes","Contents: 18 items to compare","Item: Cover.png");
            Render("plan",new(K.Apply,PlannedChanges:12,ProcessedChanges:0),"Processing this batch","Progress: 0 of 12 plan items processed");
            Render("apply",upload,"Uploading Plan.txt","File: Plan.txt","3 of 8","2 of 12 plan items processed","512","This PC","Dropbox");
            Render("next",upload with {ProcessedChanges=3},"3 of 12 plan items processed");
            Render("save",new(K.Record,WritePath:"Notes/Plan.txt",ItemCount:7),"Saving sync results","Contents: 7 results in this save","Item: Plan.txt");
            Render("wait",new(K.WaitForDropbox,ReadPath:"Contracts/Offer.pdf",RetryAtUtc:DateTimeOffset.UtcNow.AddMinutes(1)),"Waiting for Dropbox to accept requests","Reason: Dropbox rate limit","Retry in","Item: Offer.pdf");
            Render("repair",new(K.ReadBoth,ReadPath:"Documents/Archive",ItemCount:64,DropboxPage:4,RepairFolder:"Documents"),"Repairing Documents","64 PC items seen; Dropbox page 4","Item: Archive");
            Render("replay",new(K.Apply,PlannedChanges:1000,ProcessedChanges:453),"Processing this batch","28 open notices");
            Render("download",new(K.Download,ReadPath:"Files/Plan.txt",FileSize:512),"Contents: File size: 512 B");
            Render("group",new(K.FinishUpload,ItemCount:3),"Contents: 3 files in this request");
            foreach(bool folder in new[]{false,true}) {
                var move=new PairActivityInfo(K.Move,Side.Remote,Side.Remote,"A/Reports","A/Archive") {IsFolder=folder,Reason="Changed on This PC"};
                Render(folder?"folder-rename":"file-rename",move,"Renaming Reports","Reports -> Archive","Reason: Changed on This PC");
                Render(folder?"folder-move":"file-move",move with {WritePath="B/Reports"},"Moving Reports","A/Reports -> B/Reports");
            }
            Render("running",new(K.Apply,ProcessedChanges:27),"Progress: 27 plan items processed");
            Render("off",null); Assert.Equal("Off",headline.Text);
            Render("paused",null,"Paused"); Render("empty",null);
            Render("all",new(K.ReadFile,ReadPath:"Notes/Plan.txt"),"Pair A","Reading Plan.txt","Pair B","Reading Archive.txt");
            Render("overflow",upload,"Pair B","Pair C","Reading Last.txt");
            Assert.True(viewport.Focusable); Assert.True(viewport.ScrollableHeight>0);
            System.Windows.Controls.Primitives.ScrollBar.PageDownCommand.Execute(null,viewport); Layout();
            Assert.True(viewport.VerticalOffset>0);
            viewport.ScrollToBottom(); Layout(); Assert.Equal(viewport.ScrollableHeight,viewport.VerticalOffset);
            var last=FindVisualChildren<TextBlock>(card).Single(t=>t.Text=="Reading Last.txt");
            Assert.InRange(last.TranslatePoint(new(),viewport).Y,0,viewport.ViewportHeight-last.ActualHeight);
            Render("again",wait,"Waiting for Dropbox changes to be read"); Assert.Equal(0,viewport.VerticalOffset);
            // WPF retains the overflow step's ScrollToBottom request even when the shorter card clamps its offset to zero.
            viewport.ScrollToTop(); Layout();
            var toggle=(ToggleButton)view.FindName("Details"); Assert.Equal(Visibility.Collapsed,toggle.Visibility);
            reader.ReadPageHook=(_,_)=>Task.FromResult(new ApiResult(ApiResult.Ok,new LinePage(HomeRefreshTests.CompletedLines(today),4,null)));
            home.Reload(); Layout();
            Assert.True(toggle.Focusable); Assert.False(toggle.IsChecked); Assert.Equal(Visibility.Visible,toggle.Visibility);
            Assert.Equal("Show details",AutomationProperties.GetName(toggle));
            upload=upload with {Reason="This file is missing on Dropbox"};
            Render("collapsed",upload,"Reason: This file is missing on Dropbox");
            toggle.IsChecked=true;
            Render("expanded",upload,"Completed","Archive","Plan.txt");
            Assert.Equal(0,viewport.VerticalOffset);
            Render("tick",upload with {ProcessedChanges=4},"Completed","4 of 12 plan items processed");
            Assert.Equal(0,viewport.VerticalOffset);
            Assert.True(toggle.IsChecked); Assert.Equal("Hide details",AutomationProperties.GetName(toggle));
            var rows=(ItemsControl)view.FindName("CompletedRows");
            Assert.Equal(["Archive","Docs/Plan.txt"],FindVisualChildren<DockPanel>(rows).Where(x=>x.ToolTip!=null).Select(x=>AutomationProperties.GetName(x)));
            toggle.IsChecked=false;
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
            var current=pair with {Running=activity!=null,CurrentLog=activity==null?null:"sample",Activity=activity,Notices=step=="replay"?28:activity?.Kind==K.Upload?1:0};
            if(step=="paused") current=current with {Definition=pair.Definition with {Rules=pair.Definition.Rules with {Paused=true}}};
            bool all=step is "all" or "overflow";
            PairInfo[] pairs=step switch { "empty"=>[], "all"=>[current,second], "overflow"=>[current,second,third], _=>[current] };
            host.Set(pairs); home.ApplyStatus(new(new(ApiResult.Ok),new("sample",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),pairs),false);
            home.SelectedPairId=all ? string.Empty : pair.Definition.Id;
            home.ShowActivity(true); Layout();
            var text=string.Join("\n",VisibleText(card));
            foreach(var detail in details) Assert.Contains(detail,text);
            Assert.Equal(TextWrapping.NoWrap,headline.TextWrapping); Assert.Equal(headline.Text,headline.ToolTip);
            Assert.Equal(TextTrimming.CharacterEllipsis,headline.TextTrimming);
            if(home.Card?.Note is {} note) {
                var line=FindVisualChildren<TextBlock>(card).Single(t=>t.Name=="ItemNote");
                Assert.Equal(note,line.ToolTip); Assert.Equal(note,AutomationProperties.GetName(line));
                Assert.Equal(TextTrimming.CharacterEllipsis,line.TextTrimming);
                if(note.StartsWith("Item:",StringComparison.Ordinal)) {
                    var path=activity!.ReadPath??activity.WritePath!;
                    Assert.StartsWith("Item: "+path,note);
                    Assert.Equal(note.Replace(path,PathNames.Name(path),StringComparison.Ordinal),line.Text);
                }
            }
            if(home.Card is {} projected) {
                var meter=FindVisualChildren<ProgressBar>(card).Single(p=>p.Name=="TransferProgress");
                Assert.Equal(projected.ProgressName!=null,meter.Visibility==Visibility.Visible);
                var lines=new[]{projected.Operation,projected.CompactNote??projected.Note,projected.Contents,projected.Reason,projected.ProgressText}.OfType<string>();
                var offset=-1;
                foreach(var line in lines) {offset=text.IndexOf(line,offset+1,StringComparison.Ordinal); Assert.True(offset>=0,line);}
                if(projected.ProgressName!=null) {
                    var count=FindVisualChildren<TextBlock>(card).Single(t=>t.Text==projected.ProgressText);
                    Assert.True(count.TranslatePoint(new(),meter).Y>=meter.ActualHeight);
                }
            }
            if(!all && activity?.Kind==K.Upload && step is not ("expanded" or "tick")) {
                var link=FindVisualChildren<Button>(card).Single(b=>b.Command==home.NoticesPage);
                // The offscreen fixture cannot activate a window; reserve LinkButton's keyboard-focus chrome.
                link.BorderThickness=new Thickness(2); Layout();
                Assert.True(link.IsEnabled); Assert.Equal("1 open notice",link.Content);
                var bar=FindVisualChildren<ProgressBar>(card).Single(p=>p.Name=="TransferProgress");
                Assert.Equal(50,bar.Value); Assert.Equal(0,viewport.VerticalOffset); Assert.Equal(0,viewport.ScrollableHeight);
                Assert.True(bar.ActualHeight>0 && link.ActualHeight>0);
                Assert.True(link.TranslatePoint(new(0,link.ActualHeight),viewport).Y<=viewport.ViewportHeight);
            }
            if(Environment.GetEnvironmentVariable("SYNC_SHARK_HOME_SCREENSHOTS") is {} directory)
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
