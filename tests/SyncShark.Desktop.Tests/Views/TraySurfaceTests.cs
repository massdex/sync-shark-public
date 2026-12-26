using MouseButtons = System.Windows.Forms.MouseButtons;
using ReleasedCommandHost = Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost;
using Massdex.SyncShark.Desktop.ViewModels.Tray;
using Massdex.SyncShark.Desktop.Views.Tray;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class XamlSmokeTests
{
    /// <summary>Only an armed single click can show the flyout, once per press.</summary>
    [Fact]
    public void Single_click_expires_once_reuses_hidden_flyout_and_replaces_closed_flyout() => RunTrayClick((app, model, controller, opens) => {
        IEnumerable<TrayFlyoutWindow> Flyouts() => app.Windows.OfType<TrayFlyoutWindow>().Where(window => window.DataContext == model);
        TrayFlyoutWindow Open()
        {
            ArmSingleClick(controller);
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
        Assert.Equal(0, opens());
    });

    /// <summary>Double-click, right-click and disposal each cancel an armed flyout; the double click opens the desktop once.</summary>
    [Fact]
    public void Cancelled_single_click_cannot_open_a_flyout() => RunTrayClick((app, model, controller, opens) => {
        void CheckCancelled()
        {
            controller.ExpireSingleClick();
            Assert.DoesNotContain(app.Windows.OfType<TrayFlyoutWindow>(), window => window.DataContext == model);
            Assert.Equal(1, opens());
        }

        controller.MouseDoubleClick(MouseButtons.Right);
        ArmSingleClick(controller);
        Assert.Equal(0, opens());
        controller.MouseDown(MouseButtons.Left);
        controller.MouseDoubleClick(MouseButtons.Left);
        CheckCancelled();
        ArmSingleClick(controller);
        controller.MouseDown(MouseButtons.Right);
        controller.MouseClick(MouseButtons.Right);
        CheckCancelled();
        ArmSingleClick(controller);
        controller.Dispose();
        CheckCancelled();
    });

    /// <summary>A click on the icon while the flyout is open closes it and reads nothing; the next click reads once more.</summary>
    [Fact]
    public void A_click_on_the_icon_closes_the_open_flyout_without_reading_again() => wpf.Run(app => {
        var host = TestHost.CreateHost(); var proxy = new TestHostProxy(host);
        using var model = new TrayViewModel(proxy, new SynchronousDispatcher(), proxy, () => {}, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        model.ApplyStatus(TestHost.ReadStatusAsync(host).GetAwaiter().GetResult(), false, true);
        using var theme = RenderThemes(app); using var controller = new TrayController(model, theme);
        bool Click() {
            ArmSingleClick(controller);
            controller.ExpireSingleClick();
            return Assert.Single(app.Windows.OfType<TrayFlyoutWindow>(), window => window.DataContext == model).IsVisible;
        }
        Assert.True(Click()); Assert.Single(proxy.ActivityCalls);
        Assert.False(Click()); Assert.Single(proxy.ActivityCalls);
        Assert.True(Click()); Assert.Equal(2, proxy.ActivityCalls.Count);
    });

    private void RunTrayClick(Action<App, TrayViewModel, TrayController, Func<int>> check) => wpf.Run(app => {
        int opens = 0;
        using var model = new TrayViewModel(null, new SynchronousDispatcher(), null,
            () => opens++, _ => Task.CompletedTask, () => {}, new RecordingDialogService(), new RecordingExternalActions());
        using var theme = RenderThemes(app);
        using var controller = new TrayController(model, theme);
        check(app, model, controller, () => opens);
    });

    private static void ArmSingleClick(TrayController controller)
    {
        controller.MouseDown(MouseButtons.Left);
        controller.MouseClick(MouseButtons.Left);
    }

    /// <summary>Windows Forms refuses a tray text above its limit: Windows is given the whole status up to that length and the start of a longer one.</summary>
    [Fact]
    public void Windows_is_given_the_status_up_to_the_tray_text_limit() => wpf.Run(app => {
        var status = TestHost.ReadStatusAsync(TestHost.CreateHost()).GetAwaiter().GetResult();
        var pair = TestHost.Pair(status, TestHost.ArchivePairId);
        const string prefix = "Sync Shark - Uploading ";
        foreach (int length in new[] { 64, 127, 128 }) {
            using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null,new SynchronousDispatcher(),null,()=>{},_ => Task.CompletedTask,()=>{}, new RecordingDialogService(), new RecordingExternalActions());
            using var theme=RenderThemes(app); using var controller=new TrayController(model,theme);
            var filename = new string('a', length - prefix.Length);
            var upload = pair with { Activity = new(global::SyncShark.Core.Contracts.PairActivityKind.Upload, ReadPath: filename) };
            model.ApplyStatus(status with { Pairs = [upload] }, false, true);
            Assert.Equal(prefix + filename, model.Tooltip);
            Assert.Equal((prefix + filename)[..Math.Min(length, 127)], controller.IconText);
        }
    });

    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Tray_virtualises_and_scrolls_both_lists_and_update_uses_house_progress(string theme) => wpf.Run(theme, app => {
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
            var at=DateTimeOffset.Now; var option=new PairOption(pair.Definition.Id,pair.Definition.Name);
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
                Assert.Equal(ClientText.Get(ClientKey.UpdateInProgress),loading.Content);
                Assert.NotNull(Assert.Single(FindVisualChildren<Image>(loading)).Source);
                Assert.Single(FindVisualChildren<ProgressBar>(window),b=>b.IsVisible && b.IsIndeterminate && System.Windows.Automation.AutomationProperties.GetName(b)==ClientText.Get(ClientKey.UpdateInProgress));
            }
            void Wheel(UIElement element) { element.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=UIElement.MouseWheelEvent});tray.UpdateLayout(); }
        } finally {tray.Close();main.Hide();main.DataContext=null;main.Close();}
    });

    private static void Capture(FrameworkElement view,string name) {
        if(Environment.GetEnvironmentVariable("SYNC_SHARK_GUI_SCREENSHOTS") is not {} directory)return;
        WpfPng.Save(view, (int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight), directory, name + ".png");
    }
}
