using System.Windows;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host.Fake;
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
    [Fact]
    public void Left_double_click_opens_desktop_once_without_activating_the_flyout() => wpf.Run(app => {
        int opens = 0;
        using var model = new Massdex.SyncShark.Desktop.ViewModels.Tray.TrayViewModel(null, new SynchronousDispatcher(), null, () => opens++, () => {}, _ => {}, () => {});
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

    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Tray_wheel_scrolls_rows_and_body_and_update_uses_house_progress(string theme) => wpf.Run(app => {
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
            Assert.Same(main.FindResource("PausedBrush"),fin.Fill);
            Assert.Equal(theme=="Light"?"#FF9B6400":"#FFE8BC74",fin.Fill.ToString());
            using(var icons=new TrayIconFactory()) using(var icon=icons.Get(TrayState.Working).ToBitmap()) {
                Assert.Contains(System.Drawing.Color.FromArgb(232,188,116).ToArgb(),(from y in Enumerable.Range(0,icon.Height) from x in Enumerable.Range(0,icon.Width) select icon.GetPixel(x,y).ToArgb()));
            }
            tray.Show(); tray.UpdateLayout();
            var rows=(System.Collections.ObjectModel.ObservableCollection<RunLineRowViewModel>)shell.Tray.Activity.SourceCollection;
            var at=DateTimeOffset.Now; var option=new PairOption(pair.Definition.Id,pair.Definition.Name,false);
            for(int i=0;i<32;i++)rows.Add(new(new(i,option.PairId,"run",at.AddSeconds(-i),new(global::SyncShark.Cli.Shared.RunEventKind.Effect,"Upload",$"File {i}.txt","","Remote")),option));
            tray.UpdateLayout(); var body=(ScrollViewer)tray.FindName("Body");
            var row=FindVisualChildren<ListBoxItem>(tray).First();
            Assert.True(body.ScrollableHeight>0);
            Wheel(row); Assert.True(body.VerticalOffset>0);
            var offset=body.VerticalOffset; Wheel((FrameworkElement)body.Content); Assert.True(body.VerticalOffset>offset);
            Assert.Equal(PanningMode.VerticalOnly,body.PanningMode);
            reader.StatusHook=_=>Task.FromResult(StatusRead.Installing); shell.RefreshAsync().GetAwaiter().GetResult();
            main.UpdateLayout(); tray.UpdateLayout();
            foreach(var window in new Window[]{main,tray}) {
                var bar=Assert.Single(FindVisualChildren<ProgressBar>(window),b=>b.IsVisible && b.IsIndeterminate);
                Assert.Equal(DesktopText.Get("UpdateInProgress"),System.Windows.Automation.AutomationProperties.GetName(bar));
            }
            void Wheel(UIElement element) { element.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice,Environment.TickCount,-120){RoutedEvent=UIElement.MouseWheelEvent});tray.UpdateLayout(); }
        } finally {tray.Close();main.Hide();main.DataContext=null;main.Close();dictionaries[0]=prior;}
    });
}
