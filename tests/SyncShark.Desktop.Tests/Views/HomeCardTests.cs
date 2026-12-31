using System.Windows.Media;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.Views.FolderPairs;
using Massdex.SyncShark.Desktop.Views.Home;
using R = Massdex.SyncShark.Desktop.Tests.ViewModels.HomeRefreshTests;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The status, changes and recent activity cards on Home.</summary>
[Collection(nameof(WpfCollection))]
public sealed class HomeCardTests(WpfTestApp wpf)
{
    /// <summary>The card loses its loader and keeps its size when its numbers arrive.</summary>
    [Fact]
    public Task Completing_counts_does_not_resize_the_home_card()
    {
        Task run=Task.CompletedTask; wpf.Run(_=>run=CountsArrive()); return run;
    }

    private static async Task CountsArrive()
    {
        var host=TestHost.CreateHost();
        // Counting: the same history read is still running, so the changes card shows the shared row loader.
        var release=new TaskCompletionSource<ApiResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader=new TestHostProxy(host){ReadPageHook=(_,ct)=>release.Task.WaitAsync(ct)};
        var countingVm=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions(), reader:reader){PreviewCapacity=1};
        countingVm.ShowActivity(true);
        var countingView=new Massdex.SyncShark.Desktop.Views.Home.HomeView { DataContext=countingVm };
        XamlSmokeTests.Layout(countingView);
        var countingCard=Card(countingView,countingVm);
        var loader=Assert.Single(FindVisualChildren<Control>(countingCard),c=>ReferenceEquals(c.Template,countingCard.FindResource("LoadingRows")));
        Assert.Equal(Visibility.Visible,loader.Visibility);
        var counting=countingCard.DesiredSize.Height;
        // Settled: the same read ends, the counts take the loader's place and the card keeps its height.
        var settled=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        countingVm.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(countingVm.Progress) && countingVm.Progress==string.Empty)settled.TrySetResult();};
        var row=new LogLineInfo(DateTimeOffset.Now,new(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload","a.txt","","ok"));
        release.SetResult(new(ApiResult.Ok,new LinePage([row],1,null))); await settled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        XamlSmokeTests.Layout(countingView);
        Assert.NotEqual(0,countingVm.Counts[0].Count);
        Assert.NotEqual(Visibility.Visible,loader.Visibility);
        Assert.Equal(counting,countingCard.DesiredSize.Height);
        countingVm.StopHistory();
        static StackPanel Card(Massdex.SyncShark.Desktop.Views.Home.HomeView view,Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel vm) {
            var counts=FindVisualChildren<ItemsControl>(view).Single(c=>c.ItemsSource==vm.Counts);
            return Assert.IsType<StackPanel>(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(counts)));
        }
    }

    /// <summary>A first read that gets no answer, for the list of logs or for their lines, shows the unknown mark and no 0; the next whole read shows the numbers, and a refusal after that keeps them.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void A_refused_first_read_shows_no_number(bool list) => wpf.Run(_=>{
        var context=SynchronizationContext.Current;
        try {
            var rig=new R.Rig();
            if(list) rig.ListGate=_=>Task.FromResult(new ApiResult(ApiResult.Unreadable)); else rig.Pages["cur"]=rig.Pages["old"]=R.Unreadable;
            rig.Show();
            var view=new HomeView {DataContext=rig.Home}; XamlSmokeTests.Layout(view);
            var unknown=ClientText.Get(ClientKey.UnknownCount);
            Assert.Equal([unknown,unknown,unknown,unknown],Numbers(view,rig.Home)); Assert.False(rig.Home.LoadingCounts); Assert.NotNull(rig.Home.PartialStatus);
            rig.ListGate=null; rig.Pages["cur"]=rig.Log(2,100); rig.Pages["old"]=rig.Log(8,0); rig.Status(rig.A);
            Assert.Equal(["10","0","0","0"],Numbers(view,rig.Home)); Assert.Null(rig.Home.PartialStatus);
            rig.Pages["cur"]=rig.Pages["old"]=R.Unreadable; rig.Home.Show=ActivityFilter.AllActivity;
            Assert.Equal(["10","0","0","0"],Numbers(view,rig.Home)); Assert.NotNull(rig.Home.PartialStatus);
            rig.Home.StopHistory();
        } finally { SynchronizationContext.SetSynchronizationContext(context); }
    });

    /// <summary>An empty log is an answer: when the first read gets one and another log is refused, every number is 0 and the note says that something is missing.</summary>
    [Fact]
    public void A_first_read_of_an_empty_and_a_refused_log_shows_0_and_the_note() => wpf.Run(_=>{
        var context=SynchronizationContext.Current;
        try {
            var rig=new R.Rig(); rig.Pages["cur"]=rig.Log(0,0); rig.Pages["old"]=R.Unreadable;
            rig.Show();
            var view=new HomeView {DataContext=rig.Home}; XamlSmokeTests.Layout(view);
            Assert.Equal(["0","0","0","0"],Numbers(view,rig.Home)); Assert.False(rig.Home.LoadingCounts); Assert.NotNull(rig.Home.PartialStatus);
            rig.Home.StopHistory();
        } finally { SynchronizationContext.SetSynchronizationContext(context); }
    });

    private static string[] Numbers(HomeView view,HomeViewModel home) {
        var counts=FindVisualChildren<ItemsControl>(view).Single(c=>c.ItemsSource==home.Counts);
        return [..FindVisualChildren<TextBlock>(counts).Where(t=>t.DataContext is HomeCount count && t.Text!=count.Label).Select(t=>t.Text)];
    }

    /// <summary>Tray and page restoration deliver only unseen changes to the attached Home view.</summary>
    [Fact]
    public void Restoring_home_delivers_only_changed_headlines_to_the_visible_view() => wpf.Run(_=>{
        var a=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.ReadFile,ReadPath:"One.txt")};
        var b=a with {Definition=a.Definition with {Id="b",Name="Pair B"}};
        var host=new StatusPairsHost(new([a,b])); host.Set(a,b);
        var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ApplyStatus(new(new(ApiResult.Ok),new("peer",1,[],HostInfo.Ready,null,1),[a,b]),false); home.SelectedPairId=string.Empty;
        var heard=new List<string>(); var view=new Massdex.SyncShark.Desktop.Views.Home.HomeView(heard.Add) {DataContext=home};
        var window=new Window {Content=view,ShowActivated=false,ShowInTaskbar=false};
        window.IsVisibleChanged+=(_,_)=>home.ShowActivity(window.IsVisible);
        try {
            window.Show(); Assert.Contains("Pair A:",Assert.Single(heard)); heard.Clear();
            window.Hide(); window.Show(); Assert.Empty(heard);
            window.Hide(); host.Set(a,b with {Activity=b.Activity! with {Kind=global::SyncShark.Core.Contracts.PairActivityKind.Upload,ReadPath="Two.txt"}}); home.RefreshActivity(); Assert.Empty(heard);
            window.Show(); Assert.Equal("Pair B: Uploading 1 file",Assert.Single(heard)); heard.Clear();
            window.Content=null; window.UpdateLayout(); host.Set(a,b); home.RefreshActivity(); Assert.Empty(heard);
            window.Content=new Massdex.SyncShark.Desktop.Views.Home.HomeView(heard.Add) {DataContext=home}; window.UpdateLayout();
            Assert.Equal("Pair B: Reading 1 file",Assert.Single(heard));
        } finally { window.Hide(); window.Close(); }
    });

    /// <summary>A dispatcher tick must repaint the remaining wait without asking the host for status.</summary>
    [Fact]
    public async Task Visible_wait_repaints_on_a_dispatcher_tick_without_another_status_read() {
        Task observation=Task.CompletedTask;
        wpf.Run(_=>observation=ObserveTick());
        await observation;

        static async Task ObserveTick() {
            var due=DateTimeOffset.UtcNow.AddMinutes(1);
            var pair=TestHost.Pair("a","Pair A",@"C:\A","/A","account") with {CurrentLog="log",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.WaitForRetry,RetryAtUtc:due)};
            var host=new ReleasedCommandHost([pair]);
            var home=new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
            home.ApplyStatus(new(new(ApiResult.Ok),new("peer",ApiWire.Version,[],HostInfo.Ready,null,1),[pair]),false);
            home.ShowActivity(true);
            try {
                // Paint a different remaining time; only the real Tick handler can replace it now.
                home.UpdateActivity(due.AddSeconds(-1)); var before=home.Card!.ProgressText;
                var repaint=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                home.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(home.Card) && home.Card?.ProgressText!=before) repaint.TrySetResult();};
                await repaint.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.True(home.CountdownEnabled);
            } finally { home.ShowActivity(false); }
        }
    }

    /// <summary>Both cards show the chosen pair and offer no pause for all pairs.</summary>
    [Fact]
    public void Home_and_pair_cards_render_selected_pair_facts_without_global_pause() => wpf.Run(_ =>
    {
        var p = TestHost.Pair("a","A",@"C:\A","/A","account");
        var paused = p with {Definition=p.Definition with {Rules=p.Definition.Rules with {Paused=true}}};
        var problem = TestHost.Pair("b","B",@"C:\B","/B","account");
        problem = problem with {Definition=problem.Definition with {LastError="StoredKey"},ProblemText="Readable problem"};
        var host = new ReleasedCommandHost([paused,problem]);
        var home = new Massdex.SyncShark.Desktop.ViewModels.Home.HomeViewModel(host,_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        home.ApplyStatus(TestHost.ReadStatusAsync(TestHost.CreateHost()).GetAwaiter().GetResult(), false);
        home.SelectedPairId=paused.Definition.Id;
        var view = new Massdex.SyncShark.Desktop.Views.Home.HomeView {DataContext=home}; XamlSmokeTests.Layout(view);
        Assert.Contains(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(view), g=>g.IconName=="pause" && g.Name=="Symbol");
        home.SelectedPairId=problem.Definition.Id; XamlSmokeTests.Layout(view);
        Assert.Contains(FindVisualChildren<TextBlock>(view), b=>b.Text==problem.ProblemText);
        var external = new RecordingExternalActions();
        var pairs = new PairsView {DataContext=new PairsViewModel(host,new RecordingDialogService(),external,new(host,external))}; XamlSmokeTests.Layout(pairs);
        Assert.Contains(FindVisualChildren<TextBlock>(pairs), b=>b.Text==paused.Definition.Name);
        Assert.Contains(FindVisualChildren<TextBlock>(pairs), b=>b.Text==$"{p.Definition.LocalRoot}{Environment.NewLine}{p.Definition.ConnectionId}: {p.Definition.RemoteRoot}");
    });

    /// <summary>The actions stand beside the heading, not below it.</summary>
    [Fact]
    public void Recent_activity_actions_share_the_heading_row() => wpf.Run(_ =>
        WithView(new HomeView(), view => {
            var list=(ListBox)view.FindName("RecentList");
            var card=(DockPanel)((Canvas)list.Parent).Parent;
            var header=Assert.IsType<DockPanel>(card.Children[0]);
            var filter=Assert.Single(header.Children.OfType<ComboBox>());
            var open=Assert.Single(header.Children.OfType<Button>());
            var title=Assert.Single(header.Children.OfType<TextBlock>());
            Assert.Same(view.FindResource("IconPicker"),filter.Style);
            Assert.True(title.TranslatePoint(new Point(title.ActualWidth,0),header).X <= filter.TranslatePoint(new Point(),header).X);
            Assert.True(filter.TranslatePoint(new Point(filter.ActualWidth,0),header).X <= open.TranslatePoint(new Point(),header).X);
        }));

    /// <summary>A screen reader can read the progress while the focus stays.</summary>
    [Fact]
    public void Home_exposes_the_transfer_value_and_name_without_moving_focus() => wpf.Run(_=> {
        var p=TestHost.Pair("pair","Pair A",@"C:\Pair","/Pair","account") with {CurrentLog="run",Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Upload,
            global::SyncShark.Core.Contracts.Side.Local,global::SyncShark.Core.Contracts.Side.Remote,"Dir/Report.txt","Dir/Report.txt",PlannedChanges:4,ProcessedChanges:1)};
        var vm=new HomeViewModel(new ReleasedCommandHost([p]),_ => Task.CompletedTask,_=>{},_=>{}, new RecordingDialogService(), new WpfUiDispatcher(), new RecordingExternalActions());
        vm.ApplyStatus(new(new(ApiResult.Ok),new("peer",1,["pair.get"],HostInfo.Ready,null,1),[p]),false); vm.ShowActivity(true);
        WithView(new HomeView {DataContext=vm}, view=> {
            Window.GetWindow(view).Width=440; view.UpdateLayout();
            var bar=Assert.Single(XamlSmokeTests.FindVisualChildren<ProgressBar>(view),b=>b.Name=="TransferProgress"); Assert.True(bar.IsVisible);
            var peer=System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(bar);
            Assert.Equal("1 of 4 plan items processed",peer.GetName());
            Assert.Equal(25,Assert.IsAssignableFrom<System.Windows.Automation.Provider.IRangeValueProvider>(peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.RangeValue)).Value);
            Assert.False(bar.Focusable); vm.ShowActivity(false);
            view.UpdateLayout(); Assert.False(bar.IsVisible);
        });
    });

    /// <summary>The status card names and signs the side in the cloud by the service of the saved pair.</summary>
    [Theory, InlineData("Light",true), InlineData("Dark",true), InlineData("Light",false), InlineData("Dark",false)]
    public void The_status_card_names_the_service_of_the_pair(string theme,bool drive) => wpf.Run(theme, app => {
        var pair=PairsPageTests.ServicePair(drive) with {
            CurrentLog="log",
            Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Delete,WriteSide:global::SyncShark.Core.Contracts.Side.Remote,WritePath:"Report.txt",PlannedChanges:4,ProcessedChanges:1) };
        var host=new StatusPairsHost(new([pair]));
        host.Set(pair);
        var vm=new HomeViewModel(host,_=>Task.CompletedTask,_=>{},_=>{},new RecordingDialogService(),new WpfUiDispatcher(),new RecordingExternalActions());
        vm.ApplyStatus(new(new(ApiResult.Ok),new("log",ApiWire.Version,["pair.get"],HostInfo.Ready,null,1),[pair]),false);
        vm.ShowActivity(true);
        WithView(new HomeView {DataContext=vm,Background=(Brush)app.FindResource("Canvas")}, view=> {
            PairsPageTests.Picture(view,$"Home-{PairsPageTests.ServiceWord(drive)}-{theme}.png");
            var direction=FindVisualChildren<StackPanel>(view).Single(panel=>panel.Name=="Direction");
            var source=(FrameworkElement)direction.Children[0];
            var name=ClientText.Get(drive?ClientKey.GoogleDrive:ClientKey.Dropbox);
            Assert.Multiple(
                ()=>Assert.Equal(name,Assert.Single(FindVisualChildren<TextBlock>(source),text=>text.Name=="Label").Text),
                ()=>Assert.Equal(drive?"cloud":"dropbox",Assert.Single(FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(source)).IconName),
                ()=>Assert.Equal($"Delete ({name})",direction.ToolTip));
            pair=pair with {Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Download)};
            host.Set(pair);
            vm.Refresh();
            view.UpdateLayout();
            var local=ClientText.Format(ClientKey.ThisDevice,DesktopText.Device);
            Assert.Equal(ClientText.Format(ClientKey.HomeOperation,ClientText.Get(ClientKey.FilterDownload),$"{name} -> {local}"),
                FindVisualChildren<StackPanel>(view).Single(panel=>panel.Name=="Direction").ToolTip);
            pair=pair with {Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.CheckRemote,DropboxPage:240,RepairLocalRows:1,RepairRemoteRows:2,RepairLocalComplete:true,RepairRemoteComplete:false)};
            host.Set(pair);
            vm.Refresh();
            view.UpdateLayout();
            PairsPageTests.Picture(view,$"Home-scan-{PairsPageTests.ServiceWord(drive)}-{theme}.png");
            var sides=FindVisualChildren<Grid>(view).Where(row=>row.DataContext is HomeActivityCard {Source:not null}).ToArray();
            Assert.Equal(["This PC",name],sides.Select(row=>FindVisualChildren<TextBlock>(row).Single(text=>text.Name=="Label").Text));
            Assert.Equal(["computer",drive?"cloud":"dropbox"],sides.Select(row=>FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(row).Single(glyph=>glyph.Name=="Icon").IconName));
            Assert.Equal([true,false],sides.Select(row=>FindVisualChildren<Massdex.SyncShark.Desktop.Presentation.CommandGlyph>(row).Single(glyph=>glyph.Name=="Ended").IsVisible));
            vm.ShowActivity(false);
        });
    });
}
