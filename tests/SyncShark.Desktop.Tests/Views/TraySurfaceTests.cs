using System.Windows;
using System.Windows.Controls;
using MouseButtons = System.Windows.Forms.MouseButtons;
using Massdex.SyncShark.Desktop.Host.Contracts;
using ReleasedCommandHost = Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.ViewModels;
using Massdex.SyncShark.Desktop.ViewModels.Runs;
using Massdex.SyncShark.Desktop.Views.Shell;
using Massdex.SyncShark.Desktop.Views.Tray;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class XamlSmokeTests
{
    /// <summary>Only an armed single click can show the flyout, once per press.</summary>
    [Fact]
    public void Single_click_expires_once_reuses_hidden_flyout_and_replaces_closed_flyout() => wpf.Run(app => {
        int opens = 0;
        using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null, new SynchronousDispatcher(), null,
            () => opens++, () => {}, _ => Task.CompletedTask, () => {});
        using var theme = RenderThemes(app);
        using var controller = new TrayController(model, theme);
        IEnumerable<TrayFlyoutWindow> Flyouts() => app.Windows.OfType<TrayFlyoutWindow>().Where(window => window.DataContext == model);
        TrayFlyoutWindow Open()
        {
            controller.MouseDown(MouseButtons.Left);
            controller.MouseClick(MouseButtons.Left);
            Assert.DoesNotContain(Flyouts(), window => window.IsVisible);
            controller.ExpireSingleClick();
            var flyout = Assert.Single(Flyouts());
            Assert.True(flyout.IsVisible);
            return flyout;
        }

        controller.ExpireSingleClick();
        Assert.Empty(Flyouts());
        var first = Open();
        first.Hide();
        controller.ExpireSingleClick();
        Assert.False(first.IsVisible);
        Assert.Same(first, Open());
        controller.MouseDown(MouseButtons.Left);
        first.Hide();
        controller.MouseClick(MouseButtons.Left);
        controller.ExpireSingleClick();
        Assert.False(first.IsVisible);
        Assert.Same(first, Open());
        first.Close();
        Assert.NotSame(first, Open());
        Assert.Equal(0, opens);
    });

    /// <summary>Double-click, right-click and disposal each cancel an armed flyout.</summary>
    [Fact]
    public void Cancelled_single_click_cannot_open_a_flyout() => wpf.Run(app => {
        int opens = 0;
        using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null, new SynchronousDispatcher(), null,
            () => opens++, () => {}, _ => Task.CompletedTask, () => {});
        using var theme = RenderThemes(app);
        using var controller = new TrayController(model, theme);
        void Arm()
        {
            controller.MouseDown(MouseButtons.Left);
            controller.MouseClick(MouseButtons.Left);
        }
        void CheckCancelled()
        {
            controller.ExpireSingleClick();
            Assert.DoesNotContain(app.Windows.OfType<TrayFlyoutWindow>(), window => window.DataContext == model);
            Assert.Equal(1, opens);
        }

        controller.MouseDoubleClick(MouseButtons.Right);
        Arm();
        Assert.Equal(0, opens);
        controller.MouseDown(MouseButtons.Left);
        controller.MouseDoubleClick(MouseButtons.Left);
        CheckCancelled();
        Arm();
        controller.MouseDown(MouseButtons.Right);
        controller.MouseClick(MouseButtons.Right);
        CheckCancelled();
        Arm();
        controller.Dispose();
        CheckCancelled();
    });

    [Fact]
    public void Left_double_click_opens_desktop_once_without_activating_the_flyout() => wpf.Run(app => {
        int opens = 0;
        using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null, new SynchronousDispatcher(), null, () => opens++, () => {}, _ => Task.CompletedTask, () => {});
        using var theme = RenderThemes(app);
        using var controller = new TrayController(model,theme);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var icon = (System.Windows.Forms.NotifyIcon)typeof(TrayController).GetField("_notifyIcon",flags)!.GetValue(controller)!;
        var timer = (System.Windows.Forms.Timer)typeof(TrayController).GetField("_singleClick",flags)!.GetValue(controller)!;
        void Notify(string name, System.Windows.Forms.MouseButtons button, int clicks) => typeof(System.Windows.Forms.NotifyIcon).GetMethod(name,flags)!.Invoke(icon,[new System.Windows.Forms.MouseEventArgs(button,clicks,0,0,0)]);
        Notify("OnMouseDoubleClick", System.Windows.Forms.MouseButtons.Right, 2); Assert.Equal(0,opens);
        Notify("OnMouseClick", System.Windows.Forms.MouseButtons.Left, 1); Assert.True(timer.Enabled); Assert.Equal(0,opens);
        Notify("OnMouseDoubleClick", System.Windows.Forms.MouseButtons.Left, 2); Assert.False(timer.Enabled); Assert.Equal(1,opens);
    });

    [Fact]
    public void Tray_tooltip_keeps_text_up_to_the_platform_limit_and_truncates_longer_text() => wpf.Run(app => {
        var status = TestHost.ReadStatusAsync(TestHost.CreateHost()).GetAwaiter().GetResult();
        var pair = TestHost.Pair(status, TestHost.ArchivePairId);
        const string prefix = "Sync Shark - Uploading ";
        foreach (int length in new[] { 64, 127, 128 }) {
            using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null,new SynchronousDispatcher(),null,()=>{},()=>{},_ => Task.CompletedTask,()=>{});
            using var theme=RenderThemes(app); using var controller=new TrayController(model,theme);
            var icon=(System.Windows.Forms.NotifyIcon)typeof(TrayController).GetField("_notifyIcon",System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(controller)!;
            var filename = new string('a', length - prefix.Length);
            var upload = pair with { Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Upload, ReadPath: filename) };
            model.ApplyStatus(status with { Pairs = [upload] }, false, true);
            Assert.Equal(prefix + filename, model.Tooltip);
            Assert.Equal(model.Tooltip[..Math.Min(length, 127)], icon.Text);
        }
    });

    [Fact]
    public void Tray_click_closes_without_reloading_and_closed_window_can_reopen() => wpf.Run(app => {
        using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null,new SynchronousDispatcher(),null,()=>{},()=>{},_ => Task.CompletedTask,()=>{});
        using var theme=RenderThemes(app); using var controller=new TrayController(model,theme);
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var icon=(System.Windows.Forms.NotifyIcon)typeof(TrayController).GetField("_notifyIcon",flags)!.GetValue(controller)!;
        var timer=(System.Windows.Forms.Timer)typeof(TrayController).GetField("_singleClick",flags)!.GetValue(controller)!;
        TrayFlyoutWindow Flyout()=>(TrayFlyoutWindow)typeof(TrayController).GetField("_flyout",flags)!.GetValue(controller)!;
        void Notify(string name)=>typeof(System.Windows.Forms.NotifyIcon).GetMethod(name,flags)!.Invoke(icon,[new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left,1,0,0,0)]);
        void Open(){Notify("OnMouseDown"); Notify("OnMouseClick"); Assert.True(timer.Enabled);typeof(System.Windows.Forms.Timer).GetMethod("OnTick",flags)!.Invoke(timer,[EventArgs.Empty]);Assert.True(Flyout().IsVisible);}
        Open(); var first=Flyout(); Notify("OnMouseDown"); first.Hide(); Notify("OnMouseClick");
        Assert.False(timer.Enabled); Assert.False(first.IsVisible); Open(); first.Close(); Open(); Assert.NotSame(first,Flyout());
    });

    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Tray_virtualises_and_scrolls_both_lists_and_update_uses_house_progress(string theme) => wpf.Run(app => {
        var dictionaries=app.Resources.MergedDictionaries; var prior=dictionaries[0];
        dictionaries[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host);
        var pair=TestHost.Pair("pair", "Pair A", @"C:\Pair", "/Pair", "account") with { CurrentLog="run",Phase="Acting",Notices=null,
            Activity=new(global::SyncShark.Core.Contracts.PairActivityKind.Upload,ReadPath:"Reports/Example.txt") };
        var status=TestHost.ReadStatusAsync(host).Result with {Pairs=[pair]};
        reader.StatusHook=_=>Task.FromResult(status);
        var released=new ReleasedCommandHost([pair]);
        using var shell=new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),released);
        var main=new MainWindow { DataContext=shell, ShowActivated=false, ShowInTaskbar=false };
        var tray=new TrayFlyoutWindow { DataContext=shell.Tray, ShowActivated=false, ShowInTaskbar=false };
        try {
            shell.LoadAsync().GetAwaiter().GetResult(); main.Show(); main.UpdateLayout();
            Assert.Equal(TrayState.Working,shell.Tray.State);
            var homeMark=FindVisualChildren<ContentPresenter>(main).First(c=>Equals(c.Content,TrayState.Working));
            var fin=(System.Windows.Shapes.Path)homeMark.ContentTemplate.FindName("Fin",homeMark);
            Assert.Equal("#FFE8BC74",fin.Fill.ToString());
            using(var icons=new TrayIconFactory()) using(var icon=icons.Get(TrayState.Working).ToBitmap()) {
                Assert.Contains(System.Drawing.Color.FromArgb(232,188,116).ToArgb(),(from y in Enumerable.Range(0,icon.Height) from x in Enumerable.Range(0,icon.Width) select icon.GetPixel(x,y).ToArgb()));
            }
            tray.Show(); tray.UpdateLayout();
            var rows=(System.Collections.ObjectModel.ObservableCollection<RunLineRowViewModel>)shell.Tray.Activity.SourceCollection;
            var at=DateTimeOffset.Now; var option=new PairOption(pair.Definition.Id,pair.Definition.Name,false);
            for(int i=0;i<200;i++)rows.Add(new(new(i,option.PairId,"run",at.AddSeconds(-i),new(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload",$"File {i}.txt","","Remote")),option));
            CheckScroll();
            for(int i=0;i<200;i++) released.Items(pair.Definition.Id).Add(TestHost.Notice("Unable to sync file",$"Reports/File {i}.txt",null));
            shell.Tray.ToggleNotices.Execute(null); CheckScroll();
            Capture((FrameworkElement)tray.Content,$"Notices-{theme}");
            void CheckScroll() {
                tray.UpdateLayout();
                var list=Assert.Single(FindVisualChildren<ListBox>(tray),l=>l.IsVisible && l.Items.Count>=200);
                var body=FindVisualChildren<ScrollViewer>(list).First();
                var visible=FindVisualChildren<ListBoxItem>(list).ToArray();
                Assert.InRange(visible.Length,1,list.Items.Count-1);
                Assert.True(VirtualizingPanel.GetIsVirtualizingWhenGrouping(list));
                Assert.Equal(ScrollUnit.Pixel,VirtualizingPanel.GetScrollUnit(list));
                Assert.Equal(VirtualizationMode.Recycling,VirtualizingPanel.GetVirtualizationMode(list));
                Assert.True(body.ScrollableHeight>0); Wheel(visible[0]); Assert.True(body.VerticalOffset>0);
                var offset=body.VerticalOffset; Wheel(body); Assert.True(body.VerticalOffset>offset);
                Assert.Equal(PanningMode.VerticalOnly,ScrollViewer.GetPanningMode(list));
                body.ScrollToTop(); tray.UpdateLayout();
            }
            reader.StatusHook=_=>Task.FromResult(StatusRead.Installing); shell.RefreshAsync().GetAwaiter().GetResult();
            main.UpdateLayout(); tray.UpdateLayout();
            foreach(var window in new Window[]{main,tray}) {
                var loading=Assert.Single(FindVisualChildren<ContentControl>(window),c=>c.IsVisible && c.Template==window.FindResource("PageLoading"));
                Assert.Equal(DesktopText.Get("UpdateInProgress"),loading.Content);
                Assert.NotNull(Assert.Single(FindVisualChildren<Image>(loading)).Source);
                Assert.Single(FindVisualChildren<ProgressBar>(window),b=>b.IsVisible && b.IsIndeterminate && System.Windows.Automation.AutomationProperties.GetName(b)==DesktopText.Get("UpdateInProgress"));
            }
            void Wheel(UIElement element) { element.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=UIElement.MouseWheelEvent});tray.UpdateLayout(); }
        } finally {tray.Close();main.Hide();main.DataContext=null;main.Close();dictionaries[0]=prior;}
    });

    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Pair_settings_targets_the_open_pair_and_reports_refusal_inline(string theme) => wpf.Run(app => {
        var prior=app.Resources.MergedDictionaries[0];
        var host=TestHost.CreateHost(); using var themes=RenderThemes(app);
        using var shell=RenderShell(host,themes);
        var window=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
        try {
            app.Resources.MergedDictionaries[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            shell.LoadAsync().GetAwaiter().GetResult();
            var page=shell.PairsPage;
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==page);
            var first=page.Selected!.Definition;
            page.SelectPair(TestHost.TeamPairId); Assert.NotEqual(first.Id,page.Selected!.Definition.Id);
            window.Show(); window.UpdateLayout();
            var tabs=FindVisualChildren<TabControl>(window).Single(t=>t.IsVisible && t.Items.OfType<TabItem>().Any(i=>Equals(i.Header,DesktopText.Get("Exclusions"))));
            var sections=tabs.Items.Cast<TabItem>().ToArray();
            Assert.Equal(new[]{"FolderTab","PairStorage","Exclusions","SettingsPage"}.Select(DesktopText.Get),sections.Select(t=>t.Header));
            tabs.SelectedItem=sections[^1]; window.UpdateLayout();
            var combo=Assert.Single(FindVisualChildren<ComboBox>(tabs),c=>c.IsVisible && System.Windows.Automation.AutomationProperties.GetName(c)==DesktopText.Get("ExplorerIcon"));
            Assert.True(combo.IsEnabled); // a saved pair's Explorer icon can be changed
            var editor=page.ExplorerIcon; bool old=editor.Value;
            Capture((FrameworkElement)window.Content,$"PairSettings-{theme}");
            host.Commands.StartupRefusal="The host is unavailable."; combo.SelectedValue=!old;
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);window.UpdateLayout();
            Assert.Equal(old,combo.SelectedValue); Assert.Contains(FindVisualChildren<TextBlock>(tabs),t=>t.IsVisible && t.Text.Contains(host.Commands.StartupRefusal));
            Assert.False(page.HasError);host.Commands.StartupRefusal=null; combo.SelectedValue=!old; window.UpdateLayout();
            Assert.Equal(!old,editor.Value);Assert.False(editor.HasError);
            Assert.Equal(!old,host.Commands.Pairs.Single(p=>p.Definition.Id==TestHost.TeamPairId).Definition.Rules.DropboxIcon);
            Assert.Equal(first.Rules.DropboxIcon,host.Commands.Pairs.Single(p=>p.Definition.Id==first.Id).Definition.Rules.DropboxIcon);
            tabs.SelectedItem=sections[^2]; window.UpdateLayout();
            var list=FindVisualChildren<ListBox>(tabs).Single(l=>l.IsVisible);
            Assert.Equal(nameof(page.LoadingExclusions),list.GetBindingExpression(FrameworkElement.TagProperty)!.ParentBinding.Path.Path);
            Assert.True(SpinWait.SpinUntil(()=>{window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);return list.HasItems;},TimeSpan.FromSeconds(5)));
            Assert.NotEmpty(list.Items);window.UpdateLayout();Capture((FrameworkElement)window.Content,$"PairExclusions-{theme}");
        } finally {window.Hide();window.DataContext=null;window.Close();app.Resources.MergedDictionaries[0]=prior;}
    });

    /// <summary>Checks the full window in each theme during startup, account loading, refusal, host absence and update.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Shell_connection_and_loading_states_render_as_full_windows(string theme) => wpf.Run(app => {
        var prior=app.Resources.MergedDictionaries[0];
        var host=TestHost.CreateHost(); var reader=new TestHostProxy(host); using var themes=RenderThemes(app);
        var cold=new TaskCompletionSource<StatusRead>(); reader.StatusHook=_=>cold.Task;
        using var shell=new ShellViewModel(reader,new SynchronousDispatcher(),new RecordingDialogService(),new RecordingExternalActions(),host.Commands,themes);
        var window=new MainWindow {DataContext=shell,ShowActivated=false,ShowInTaskbar=false};
        var accounts=new TaskCompletionSource();
        try {
            app.Resources.MergedDictionaries[0]=new ResourceDictionary {Source=new Uri($"/Sync Shark Desktop;component/Themes/{theme}Theme.xaml",UriKind.Relative)};
            var load=shell.LoadAsync(); window.Show(); window.UpdateLayout();
            Assert.True(shell.IsConnecting); Capture((FrameworkElement)window.Content,$"HomeConnecting-{theme}");
            reader.StatusHook=null; cold.SetResult(TestHost.ReadStatusAsync(host).GetAwaiter().GetResult());
            Settle(()=>load.IsCompleted); Assert.True(shell.IsInteractionEnabled); Capture((FrameworkElement)window.Content,$"HomeReady-{theme}");
            host.Commands.HoldReplies=accounts.Task;
            shell.SelectedNavigation=shell.Navigation.Single(n=>n.ViewModel==shell.Accounts);
            Settle(()=>shell.CurrentViewModel==shell.Accounts); Assert.True(shell.Accounts.Reading);
            Capture((FrameworkElement)window.Content,$"ConnectionsLoading-{theme}");
            accounts.SetResult(); host.Commands.HoldReplies=null; Settle(()=>!shell.Accounts.Reading);
            host.SetReachability(HostReachability.Ok,"The host is unavailable.",startupRefused:true); Refresh();
            Assert.True(shell.HasBanner); Assert.False(shell.IsInteractionEnabled); Capture((FrameworkElement)window.Content,$"WorkspaceRefused-{theme}");
            host.SetReachability(HostReachability.NotRunning); Refresh();
            Assert.True(shell.ShowConnectionPanel && shell.ShowStartButton); Capture((FrameworkElement)window.Content,$"ConnectionNotRunning-{theme}");
            reader.StatusHook=_=>Task.FromResult(StatusRead.Installing); Refresh();
            Assert.True(shell.ShowConnectionPanel && shell.Tray.IsUpdating); Capture((FrameworkElement)window.Content,$"ConnectionUpdating-{theme}");
            void Refresh() { var read=shell.RefreshAsync(); Settle(()=>read.IsCompleted); }
            void Settle(Func<bool> done) { Assert.True(SpinWait.SpinUntil(()=>{window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);return done();},TimeSpan.FromSeconds(5))); window.UpdateLayout(); }
        } finally {accounts.TrySetResult();window.Hide();window.DataContext=null;window.Close();app.Resources.MergedDictionaries[0]=prior;}
    });

    private static void Capture(FrameworkElement view,string name) {
        if(Environment.GetEnvironmentVariable("SYNC_SHARK_GUI_SCREENSHOTS") is not {} directory)return;
        WpfPng.Save(view, (int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), directory, name + ".png");
    }
}
