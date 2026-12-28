using System.Runtime.InteropServices;
using System.Windows.Interop;
using Massdex.SyncShark.Desktop.Views.Runs;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Activity page of another device, in the real window.</summary>
[Collection(nameof(WpfCollection))]
public sealed class DeviceActivityRenderTests(WpfTestApp wpf)
{
    /// <summary>Checks what each state shows, and saves its picture when asked.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Another_devices_page_says_what_it_shows(string theme) => wpf.Run(theme, _ =>
    {
        var host = new DeviceHost();
        InWindow(host, (shell, main, page) => {
            Button Repair() => XamlSmokeTests.FindVisualChildren<Button>(page).Single(b => b.Command == shell.Runs.SyncNowCommand);
            Button Refresh() => XamlSmokeTests.FindVisualChildren<Button>(page).Single(b => b.Command == shell.Runs.Devices.Refresh);
            bool Says(string text) => XamlSmokeTests.FindVisualChildren<TextBlock>(page).Any(t => t.IsVisible && t.Text.Contains(text));
            bool OffersRetry() => XamlSmokeTests.FindVisualChildren<Button>(page).Any(b => b.IsVisible && b.Command == shell.Runs.Retry);
            void Picture(string name)
            {
                XamlSmokeTests.Settle(main);
                FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, "Device-" + name, theme);
            }

            Picture("1-this-pc");
            Assert.True(Repair().IsVisible);
            Assert.False(Refresh().IsVisible);
            Assert.False(OffersRetry());

            var picker = XamlSmokeTests.FindVisualChildren<ComboBox>(page).Single(c => System.Windows.Automation.AutomationProperties.GetName(c) == ClientText.Get(ClientKey.DeviceChoice));
            picker.IsDropDownOpen = true;
            XamlSmokeTests.Settle(main);
            Assert.Equal(["This PC", "Laptop (" + AccountName.Label(shell.Accounts.Names, DeviceHost.Account) + ")"],
                picker.Items.Cast<KeyValuePair<(string, string), string>>().Select(o => o.Value));
            var popup = (FrameworkElement)((System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup", picker)).Child;
            FolderChangesRenderTests.PictureFile(popup, "Device-2-choice-open", theme);
            var pending = new TaskCompletionSource<ApiResult>();
            host.PendingList = pending.Task;
            picker.IsDropDownOpen = false;
            picker.IsDropDownOpen = true;
            XamlSmokeTests.Settle(main);
            Assert.Contains(XamlSmokeTests.FindVisualChildren<Control>(popup), c => c.IsVisible && ReferenceEquals(c.Template, main.FindResource("LoadingRows")));
            pending.SetResult(new(ApiResult.Unavailable, Refusal: TextKey.DeviceHistoryOffline));
            XamlSmokeTests.Settle(main);
            Assert.Contains(XamlSmokeTests.FindVisualChildren<Button>(popup), b => b.IsVisible && b.Command == shell.Runs.Devices.ListAgain);
            FolderChangesRenderTests.PictureFile(popup, "Device-3-choice-offline", theme);

            picker.SelectedIndex = 1;
            picker.IsDropDownOpen = false;
            Picture("4-loading-with-rows");
            Assert.Equal(DeviceHost.Account, shell.SelectedAccountId);
            Assert.False(Repair().IsVisible);
            Assert.True(Refresh().IsVisible);
            Assert.True(Says(ClientText.Get(ClientKey.ActivityReading)) && OffersRetry());

            host.Arrive(DeviceHost.Laptop, DateTimeOffset.Now).GetAwaiter().GetResult();
            Picture("5-rows");
            Assert.True(Says("Latest downloaded activity: ") && Says(DeviceHost.LaptopId) && Says("Report.txt"));
            Assert.False(OffersRetry());
            Assert.Equal((DeviceHost.Account, DeviceHost.LaptopId), picker.SelectedValue);

            shell.Runs.Search = "nothing has this name";
            Picture("6-no-match");
            Assert.True(Says("No match in downloaded activity"));

            shell.Runs.Devices.Refresh.Execute(null);
            Picture("7-loading");
            Assert.Contains(XamlSmokeTests.FindVisualChildren<ContentControl>(page), c => c.IsVisible && ReferenceEquals(c.Template, main.FindResource("PageLoading")));
            Assert.False(Says("No match"));

            shell.Runs.Search = string.Empty;
            host.Arrive(DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryIncomplete }, DateTimeOffset.Now).GetAwaiter().GetResult();
            Picture("8-missing-piece");
            Assert.True(Says("Part of this device's history") && OffersRetry());
            Assert.True(Says("Report.txt"));
            Assert.False(Says("No match"));

            host.Arrive(DeviceHost.Newer).GetAwaiter().GetResult();
            Picture("9-newer-format");
            Assert.True(Says("Laptop") && Says("Update Sync Shark on this device to see it."));

            Assert.False(Says("Report.txt") || Says("Latest downloaded activity:"));
            host.End(new(ApiResult.Unavailable, Refusal: TextKey.DeviceHistoryOffline));
            Picture("10-offline");
            Assert.True(Says("This history is not available offline.") && OffersRetry());
        });
    });

    /// <summary>The display going off ends the following; its return follows again and asks nothing.</summary>
    [Fact]
    public void The_display_going_off_ends_the_following() => wpf.Run(_ =>
    {
        var host = new DeviceHost();
        InWindow(host, (shell, main, _) => {
            shell.Runs.Devices.IsOpen = true;
            shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            host.Arrive(DeviceHost.Laptop).GetAwaiter().GetResult();
            Display(main, on: false);
            Assert.True(host.Following.IsCancellationRequested);
            Display(main, on: true);
            Assert.False(host.Following.IsCancellationRequested);
            Assert.False(host.Follows[^1].Ask);
        });
    });

    private static void InWindow(DeviceHost host, Action<ShellViewModel, MainWindow, RunsView> check)
    {
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host);
        shell.LoadAsync().GetAwaiter().GetResult();
        var main = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        try {
            main.Show();
            shell.Runs.Devices.SetScreen(true); // Windows may have said that the display of the test machine is off.
            shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
            XamlSmokeTests.Settle(main);
            check(shell, main, XamlSmokeTests.FindVisualChildren<RunsView>(main).Single());
        } finally { main.Hide(); main.DataContext = null; main.Close(); }
    }

    // The message Windows sends for the session's display: a POWERBROADCAST_SETTING of GUID, length and value.
    private static void Display(Window window, bool on)
    {
        var data = Marshal.AllocHGlobal(24);
        try {
            Marshal.StructureToPtr(new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5"), data, false);
            Marshal.WriteInt32(data, 16, sizeof(int));
            Marshal.WriteInt32(data, 20, on ? 1 : 0);
            SendMessage(new WindowInteropHelper(window).Handle, 0x0218, 0x8013, data);
        } finally { Marshal.FreeHGlobal(data); }
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern nint SendMessage(nint window, int message, nint kind, nint data);
}
