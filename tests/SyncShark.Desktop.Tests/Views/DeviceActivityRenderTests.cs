using System.Runtime.InteropServices;
using System.Windows.Interop;
using Massdex.SyncShark.Desktop.ViewModels.Home;
using Massdex.SyncShark.Desktop.ViewModels.Notices;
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
        InWindow(host, (shell, main, activity) => {
            DependencyObject page = main; // The header's choice and the page's own rows.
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
            Assert.False(Says(ClientText.Get(ClientKey.ActivityReading)) || OffersRetry());
            Assert.True(Says("Report.txt") && shell.Runs.Devices.Loading);

            host.Arrive(DeviceHost.Laptop, DateTimeOffset.Now).GetAwaiter().GetResult();
            Picture("5-rows");
            Assert.True(!Says("Latest downloaded activity: ") && !Says(DeviceHost.LaptopId) && Says("Report.txt"));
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
            Assert.True(Says("Update Sync Shark on this device to view the other device's history."));

            Assert.False(Says("Report.txt"));
            host.End(new(ApiResult.Unavailable, Refusal: TextKey.DeviceHistoryOffline));
            Picture("10-offline");
            Assert.True(Says("This history is not available offline.") && OffersRetry());
        });
    });

    /// <summary>Every page has the one choice and no line under its title; the pages of another device show its report and offer no action on it.</summary>
    [Theory, InlineData("Light", 1280), InlineData("Light", 900), InlineData("Dark", 1280), InlineData("Dark", 900)]
    public void Every_page_has_the_one_choice_and_shows_another_device_for_looking_only(string theme, int width) => wpf.Run(theme, app =>
    {
        var dir = System.IO.Directory.CreateTempSubdirectory();
        using var themes = new ThemeService(app, System.IO.Path.Combine(dir.FullName, "theme.txt"));
        var host = new DeviceHost();
        InWindow(host, (shell, main, _) => {
            main.Width = width;
            var devices = shell.Runs.Devices;
            void Answer() => host.Arrive(DeviceHost.Laptop, DateTimeOffset.Now, DeviceHost.Reported(new DeviceNotice("Folder/One.txt", nameof(TextKey.FailNameForbidden))) with { Total = 62 }).GetAwaiter().GetResult();
            void Pages(string state) {
                foreach (var page in shell.Navigation.ToArray()) {
                    shell.SelectedNavigation = page;
                    if (devices.Loading) Answer(); // The host tells each follow at once what is here.
                    XamlSmokeTests.Settle(main);
                    var picker = Assert.Single(XamlSmokeTests.FindVisualChildren<ComboBox>(main), c => c.IsVisible && System.Windows.Automation.AutomationProperties.GetName(c) == ClientText.Get(ClientKey.DeviceChoice));
                    Assert.Equal(devices.Selected, picker.SelectedValue);
                    Assert.Equal(devices.Tip ?? ClientText.Get(ClientKey.DeviceChoice), picker.ToolTip);
                    var top = XamlSmokeTests.FindVisualChildren<Massdex.SyncShark.Desktop.Views.Shared.PageHeader>(main).Single(h => h.IsVisible);
                    Assert.True(string.IsNullOrEmpty(top.Subtitle));
                    var dot = (System.Windows.Shapes.Ellipse)top.FindName("DeviceDot");
                    Assert.Equal(devices.Away, dot.IsVisible);
                    Assert.Same(XamlSmokeTests.FindVisualChildren<System.Windows.Shapes.Ellipse>(top.Filters).Single().Style, dot.Style);
                    FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, $"Header-{state}-{page.ViewModel.GetType().Name}-{width}", theme);
                    if (!devices.Away) continue;
                    Assert.Single(XamlSmokeTests.FindVisualChildren<Button>(main), b => b.IsVisible && b.Command == devices.Refresh);
                    if (page.ViewModel is not (HomeViewModel or PairsViewModel or NoticesViewModel)) continue;
                    var view = XamlSmokeTests.FindVisualChildren<UserControl>(main).First(v => v.DataContext == page.ViewModel && v is not Massdex.SyncShark.Desktop.Views.Shared.PageHeader);
                    var header = XamlSmokeTests.FindVisualChildren<Massdex.SyncShark.Desktop.Views.Shared.PageHeader>(view).Single();
                    var home = page.ViewModel as HomeViewModel;
                    // What is left are links within the app and Copy path; the actions of the title row are gone.
                    var links = home == null ? [] : home.Recent.Cast<RunLineRowViewModel>().Select(r => (object)r.CopyPathCommand!).Concat([home.NoticesPage, home.RunsPage, home.OpenCount]).ToArray();
                    Assert.All(XamlSmokeTests.FindVisualChildren<Button>(view).Where(b => b.IsVisible && b.Command != null).Except(XamlSmokeTests.FindVisualChildren<Button>(header)), b => Assert.Contains(b.Command, links));
                    Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<CheckBox>(view), b => b.IsVisible);
                    bool Says(string text) => XamlSmokeTests.FindVisualChildren<TextBlock>(view).Any(t => t.IsVisible && t.Text.Contains(text));
                    Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<Button>(header).Where(b => b.IsVisible).Select(b => b.Command), c => c != null && c != devices.Refresh);
                    Assert.True(page.ViewModel is PairsViewModel ? Says("Laptop pair") && Says("Papers") && Says("Notices") : Says("One.txt") && Says("First 1 of 62") && (home == null || Says("Report.txt")));
                    if (page.ViewModel is PairsViewModel pairs) {
                        var list = XamlSmokeTests.FindVisualChildren<ListBox>(view).First();
                        list.SelectedIndex = 0; // What a click and the arrow keys do.
                        XamlSmokeTests.Settle(main);
                        Assert.Equal((null, null), (pairs.Selected, list.SelectedItem));
                        Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<Massdex.SyncShark.Desktop.Views.FolderPairs.PairEditor>(view), e => e.IsVisible);
                    }
                    Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<TextBlock>(view), t => t.IsVisible && TestHost.CreateHost().Commands.Pairs.Any(p => t.Text.Contains(p.Definition.Name)));
                }
            }
            Pages("here");
            devices.IsOpen = true;
            devices.IsOpen = false;
            devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            host.ReportedAt = DateTimeOffset.Now;
            Answer();
            Pages("laptop");
        }, themes);
    });

    /// <summary>While nothing of the picked device is here, each page that follows it is its header over the one page loader, with the reason and the seconds left when Dropbox is busy;
    /// what is held shows at once and stays; an error is no loading and offers Retry, also beside what is held.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Another_device_loads_in_the_body_of_each_page(string theme) => wpf.Run(theme, app =>
    {
        var dir = System.IO.Directory.CreateTempSubdirectory();
        using var themes = new ThemeService(app, System.IO.Path.Combine(dir.FullName, "theme.txt"));
        var host = new DeviceHost { NothingHere = true };
        var busy = ClientText.Format(ClientKey.DeviceWait, DeviceHost.Laptop.Name);
        InWindow(host, (shell, main, _) => {
            var devices = shell.Runs.Devices;
            var pages = shell.Navigation.Where(n => n.ViewModel is HomeViewModel or PairsViewModel or NoticesViewModel or RunsViewModel).ToArray();
            void Each(string state, Action<UserControl, string[], ContentControl[]> check)
            {
                foreach (var page in pages) {
                    shell.SelectedNavigation = page;
                    XamlSmokeTests.Settle(main);
                    FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, $"Pending-{state}-{page.ViewModel.GetType().Name}", theme);
                }
                foreach (var page in pages) {
                    shell.SelectedNavigation = page;
                    XamlSmokeTests.Settle(main);
                    var view = XamlSmokeTests.FindVisualChildren<UserControl>(main).First(v => v.IsVisible && v.DataContext == page.ViewModel && v is not Massdex.SyncShark.Desktop.Views.Shared.PageHeader);
                    var loaders = XamlSmokeTests.FindVisualChildren<ContentControl>(view).Where(c => c.IsVisible && ReferenceEquals(c.Template, main.FindResource("PageLoading"))).ToArray();
                    var words = XamlSmokeTests.FindVisualChildren<TextBlock>(view).Where(t => t.IsVisible && t.Text.Length != 0 && t.Name != "Heading" && !loaders.Any(l => l.IsAncestorOf(t))).Select(t => t.Text).ToArray();
                    Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<Control>(view), c => c.IsVisible && ReferenceEquals(c.Template, main.FindResource("LoadingRows")));
                    check(view, words, loaders);
                }
            }
            bool Retries(UserControl view) => XamlSmokeTests.FindVisualChildren<Button>(view).Any(b => b.IsVisible && b.IsEnabled && Equals(b.Content, ClientText.Get(ClientKey.Retry)));
            void Loads(string state, string? reason, bool timed = false) => Each(state, (_, words, loaders) => {
                Assert.Empty(words);
                var told = (string?)Assert.Single(loaders).Content;
                Assert.Equal(reason, told?.Split(" Retrying in ")[0]);
                Assert.Equal(timed, told?.Contains("Retrying in ") == true);
            });
            bool Held(UserControl view, string[] words) => words.Any(w => view is RunsView ? w.Contains("Report.txt") : w.Contains("One.txt") || w.Contains("Papers") || w.Contains("Laptop pair"));
            void Holds(string state, string? tip) => Each(state, (view, words, loaders) => {
                Assert.Empty(loaders);
                Assert.True(Held(view, words));
                Assert.Equal(tip != null, devices.Tip!.Contains(busy));
                Assert.False(Retries(view));
            });
            void Fails(string state, TextKey problem, bool held) => Each(state, (view, words, loaders) => {
                Assert.Empty(loaders);
                Assert.Equal(held, Held(view, words));
                Assert.Contains(global::SyncShark.Core.Contracts.Text.Get(problem), words);
                Assert.True(Retries(view));
                Assert.DoesNotContain(words, w => w.StartsWith("No match", StringComparison.Ordinal));
            });
            void Pick() { devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId); }

            devices.IsOpen = true;
            devices.IsOpen = false;
            Pick();
            Loads("1-loading", null);
            host.Tell(true, retryAt: DateTimeOffset.UtcNow.AddMinutes(5)).GetAwaiter().GetResult();
            Loads("2-busy", busy, timed: true);
            host.Busy = true;
            host.Tell(true).GetAwaiter().GetResult();
            Loads("2-busy-unknown", busy);
            host.Busy = false;
            host.Tell(true).GetAwaiter().GetResult();
            Loads("3-loading-again", null);
            host.End(new(ApiResult.Failed, Refusal: TextKey.DeviceHistoryOffline));
            Fails("4-error", TextKey.DeviceHistoryOffline, held: false);

            devices.Refresh.Execute(null);
            Loads("5-retry", null);
            host.Arrive(DeviceHost.Laptop).GetAwaiter().GetResult();
            Each("empty", (view, words, loaders) => {
                Assert.Empty(loaders);
                Assert.False(Retries(view));
                Assert.NotEmpty(words);
            });
            host.ReadFailure = new(ApiResult.Unavailable);
            host.Arrive(DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryOffline }, null, DeviceHost.Reported()).GetAwaiter().GetResult();
            Each("own-error", (view, words, loaders) => {
                Assert.Empty(loaders);
                Assert.True(Retries(view));
                if (view.DataContext is HomeViewModel or RunsViewModel) Assert.Contains(ClientText.Get(ClientKey.ActivityUnreadable), words);
                Assert.DoesNotContain(words, w => w.StartsWith("No match", StringComparison.Ordinal));
            });
            host.ReadFailure = null;
            host.History++;
            devices.Refresh.Execute(null);
            var report = DeviceHost.Reported(new DeviceNotice("Folder/One.txt", nameof(TextKey.FailNameForbidden)));
            host.NothingHere = false;
            host.Tell(true, null, DateTimeOffset.Now, null, report).GetAwaiter().GetResult();
            Holds("6-held", null);
            host.Tell(true, null, DateTimeOffset.Now, DateTimeOffset.UtcNow.AddMinutes(5), report).GetAwaiter().GetResult();
            Holds("7-held-busy", busy);
            host.Tell(true, null, DateTimeOffset.Now, null, report).GetAwaiter().GetResult();
            host.Tell(null, DeviceHost.Laptop with { Problem = TextKey.OutcomeBusy }, DateTimeOffset.Now, null, report).GetAwaiter().GetResult();
            Fails("8-held-error", TextKey.OutcomeBusy, held: true);

            devices.Refresh.Execute(null);
            host.Arrive(DeviceHost.Newer, null, null).GetAwaiter().GetResult();
            Fails("9-newer", TextKey.DeviceFormatNewer, held: false);
        }, themes);
    });

    /// <summary>A picked device with a report and no logs in the period shows known zero counts once its list completes.</summary>
    [Theory, InlineData("Light"), InlineData("Dark")]
    public void Idle_device_shows_an_empty_period_on_both_pages(string theme) => wpf.Run(theme, _ =>
    {
        var host = new DeviceHost { NothingHere = true };
        InWindow(host, (shell, main, _) => {
            var entry = shell.Navigation.Single(n => n.ViewModel is HomeViewModel);
            shell.SelectedNavigation = entry;
            var home = (HomeViewModel)entry.ViewModel;
            var devices = shell.Runs.Devices;
            devices.IsOpen = true;
            devices.IsOpen = false;
            devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
            var report = DeviceHost.Reported();
            host.ReadFailure = new(ApiResult.Partial, new Page<global::SyncShark.Cli.Shared.Api.RunInfo>([], null), Refusal: TextKey.DeviceHistoryOffline);
            host.Tell(true, DeviceHost.Laptop with { Problem = TextKey.DeviceHistoryOffline }, null, null, report).GetAwaiter().GetResult();
            XamlSmokeTests.Settle(main);
            Assert.All(home.Counts, count => Assert.Null(count.Count));
            host.ReadFailure = null;
            host.Tell(false, null, null, null, report).GetAwaiter().GetResult();
            XamlSmokeTests.Settle(main);
            FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, "Idle-Home", theme);
            shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == shell.Runs);
            XamlSmokeTests.Settle(main);
            FolderChangesRenderTests.PictureFile((FrameworkElement)main.Content, "Idle-Activity", theme);
            Assert.Equal(ClientText.Get(ClientKey.DeviceNoMatch), shell.Runs.EmptyText);
            Assert.Null(home.PartialStatus);
            Assert.All(home.Counts, count => Assert.Equal(0, count.Count));
            Assert.Equal(shell.Runs.EmptyText, home.EmptyText);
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

    private static void InWindow(DeviceHost host, Action<ShellViewModel, MainWindow, RunsView> check, ThemeService? themes = null)
    {
        var reader = new TestHostProxy(TestHost.CreateHost());
        reader.ListLogsHook = (q, ct) => q.Device == null ? reader.Inner.ListLogsAsync(q, ct) : Task.FromResult(host.ReadFailure ?? new ApiResult(ApiResult.Ok, new Page<global::SyncShark.Cli.Shared.Api.RunInfo>(host.NothingHere ? [] : [new("laptop-log", default, false)], null)));
        reader.ReadPageHook = (q, ct) => q.Device == null ? reader.Inner.ReadLines(q, ct, _ => Task.FromResult(true)) : Task.FromResult(host.Lines);
        using var shell = new ShellViewModel(reader, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host, themes);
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
