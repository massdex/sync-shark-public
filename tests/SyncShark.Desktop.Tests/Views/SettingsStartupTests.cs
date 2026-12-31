using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using Massdex.SyncShark.Desktop.Tests.ViewModels.FolderPairs;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;
using PrivateBinSize = SyncShark.Core.Contracts.PrivateBinSize;
using Microsoft.Win32;

namespace Massdex.SyncShark.Desktop.Tests.Views;

[Collection(nameof(WpfCollection))]
public sealed class SettingsStartupTests(WpfTestApp wpf)
{
    private static readonly EmptyBin Preview = new(true, Folder: RecoveryBin.Folder), Recount = new(true, true, RecoveryBin.Folder), Emptying = new(false, Folder: RecoveryBin.Folder, Shown: RecoveryBin.Folder);
    private const string Second = @"E:\SyncShark-Recovery-S-1-5-21-1-2-3-1001";
    private const string Volume = @"\\?\Volume{00000000-0000-0000-0000-000000000001}\SyncShark-Recovery-S-1-5-21-1-2-3-1001";

    /// <summary>The text says the days that are set, also right after they are changed, and the folder of the bin; nothing in the group says "private".</summary>
    [Fact]
    public void The_bin_tells_its_days_and_its_folder() => WithBin(ThemeMode.Light, bin =>
    {
        string Text(int days) => $"Local version history kept for {days} days. Local path: {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Massdex", "SyncShark", "Recovery")}";
        bin.Status(30);
        Assert.Contains(Text(30), bin.Texts);
        Assert.Contains("Recovery Bin", bin.Texts);
        Assert.DoesNotContain(bin.Texts, text => text.Contains("private", StringComparison.OrdinalIgnoreCase));
        bin.Settings.BinDays.Value = 7;
        Assert.Contains(Text(7), bin.Texts);
    });

    /// <summary>The field shows the number in force. A typed number and an emptied field are saved at once and without a question, and a change made elsewhere arrives.</summary>
    [Fact]
    public void The_largest_size_is_typed_and_an_empty_field_means_no_limit() => WithBin(ThemeMode.Light, bin =>
    {
        void Shows(string text)
        {
            Assert.Equal(text, bin.Limit.Text);
            Assert.Equal(text.Length == 0, bin.Texts.Contains("No limit"));
        }
        Assert.Contains("Maximum size", bin.Texts);
        Assert.Contains("GB", bin.Texts);
        Shows("100");
        bin.Status(limit: 250);
        Shows("250");
        Assert.Empty(bin.Host.Saved);
        bin.Type("40");
        Shows("40");
        Assert.Equal(new HostSettings(RecycleBinMaxGigabytes: 40), Assert.Single(bin.Host.Saved));
        bin.Type("");
        Shows("");
        Assert.Equal(new HostSettings(RecycleBinMaxGigabytes: 0), bin.Host.Saved.Last());
        bin.Status(limit: 60);
        Shows("60");
        bin.Status(limit: 0);
        Shows("");
        bin.Status();
        Shows("100");
        Assert.Equal(2, bin.Host.Saved.Count);
        Assert.Empty(bin.Dialogs.Confirmations);
    });

    /// <summary>While the size is being saved the field takes no edit; the answer, a refusal or an error frees it again for the next number.</summary>
    [Theory, InlineData("answer", ThemeMode.Light), InlineData("refusal", ThemeMode.Light), InlineData("error", ThemeMode.Light),
        InlineData("answer", ThemeMode.Dark), InlineData("refusal", ThemeMode.Dark), InlineData("error", ThemeMode.Dark)]
    public void A_number_typed_while_the_size_is_saved_is_not_lost(string outcome, ThemeMode mode) => WithBin(mode, bin =>
    {
        bin.Host.HoldSave();
        bin.Type("40");
        Assert.False(bin.Settings.BinLimit.Enabled);
        Assert.False(bin.Limit.IsEnabled);
        Assert.Equal(new HostSettings(RecycleBinMaxGigabytes: 40), Assert.Single(bin.Host.Saved));
        if (outcome == "answer")
        {
            bin.Button("Save Backup").BringIntoView();
            bin.Turn();
            FolderChangesRenderTests.PictureFile(bin.View, "Bin-saving", mode.ToString());
        }
        if (outcome == "refusal")
            bin.Host.SaveAnswer = new(ApiResult.Failed, Reason: ClientText.Get(ClientKey.SyncSharkDidNotComplete));
        if (outcome == "error")
            bin.Host.SaveError = new InvalidOperationException("Save failed.");
        bin.Host.ReleaseSave();
        bin.Turn();
        Assert.True(bin.Settings.BinLimit.Enabled);
        Assert.True(bin.Limit.IsEnabled);
        Assert.Equal(outcome == "answer" ? "40" : "100", bin.Settings.BinLimit.Value);
        bin.Host.SaveAnswer = null;
        bin.Host.SaveError = null;
        bin.Type("60");
        Assert.Equal(2, bin.Host.Saved.Count);
        Assert.Equal(new HostSettings(RecycleBinMaxGigabytes: 60), bin.Host.Saved.Last());
        Assert.Equal("60", bin.Limit.Text);
    });

    /// <summary>The days field follows the same rule: it cannot be edited while its own save runs.</summary>
    [Fact]
    public void The_days_field_cannot_be_edited_while_its_save_runs() => WithBin(ThemeMode.Light, bin =>
    {
        var days = bin.Field("Keep files for");
        bin.Status(30);
        bin.Host.HoldSave();
        bin.Type("7", days);
        Assert.False(bin.Settings.BinDays.Enabled);
        Assert.False(days.IsEnabled);
        Assert.Equal(new HostSettings(RecycleBinTrimDays: 7), Assert.Single(bin.Host.Saved));
        bin.Host.ReleaseSave();
        bin.Turn();
        Assert.True(bin.Settings.BinDays.Enabled);
        Assert.True(days.IsEnabled);
        Assert.Equal("7", days.Text);
    });

    /// <summary>Focus into the largest size field and out again without typing saves nothing, after a status brought another limit (also while the field holds the focus) and after a wrong number was refused; the field still shows the saved value.</summary>
    [Fact]
    public void Leaving_the_largest_size_field_without_typing_saves_nothing() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Focus(bin.Limit);
        bin.Status(limit: 250);
        Assert.Equal("250", bin.Limit.Text);
        bin.Leave();
        Assert.Empty(bin.Host.Saved);
        Assert.Equal("250", bin.Limit.Text);
        bin.Status(limit: 400);
        bin.Focus(bin.Limit);
        bin.Leave();
        Assert.Empty(bin.Host.Saved);
        Assert.Equal("400", bin.Limit.Text);
        bin.Type("0");
        Assert.Equal("400", bin.Limit.Text);
        bin.Focus(bin.Limit);
        bin.Leave();
        Assert.Empty(bin.Host.Saved);
        Assert.Equal("400", bin.Limit.Text);
    });

    /// <summary>Digits typed into a text field of the group are not sent until the field is left.</summary>
    [Theory, InlineData("Maximum size"), InlineData("Keep files for")]
    public void Typing_without_leaving_the_field_sends_nothing(string name) => WithBin(ThemeMode.Light, bin =>
    {
        var field = bin.Field(name);
        bin.Focus(field);
        field.Text = "4";
        bin.Turn();
        Assert.Empty(bin.Host.Saved);
        field.Text = "40";
        bin.Turn();
        Assert.Empty(bin.Host.Saved);
    });

    /// <summary>What is no whole number of at least 1 is refused below the field, which goes back to the saved value.</summary>
    [Theory, InlineData("0"), InlineData("+5"), InlineData("-5"), InlineData("1.5"), InlineData("many"), InlineData("2147483648")]
    public void A_wrong_largest_size_is_refused_with_its_reason(string typed) => WithBin(ThemeMode.Light, bin =>
    {
        const string reason = "Enter a whole number of gigabytes, at least 1, or leave the field empty for no limit.";
        bin.Status(limit: 250);
        bin.Type(typed);
        Assert.Equal("250", bin.Limit.Text);
        Assert.Contains(reason, bin.Texts);
        Assert.Empty(bin.Host.Saved);
        bin.Type("40");
        Assert.Equal("40", bin.Limit.Text);
        Assert.DoesNotContain(reason, bin.Texts);
    });

    /// <summary>The size stands there without a press, and each status brings the present one.</summary>
    [Fact]
    public void The_bin_shows_its_size_and_follows_each_status() => WithBin(ThemeMode.Light, bin =>
    {
        Assert.Contains("47.3 GB", bin.Texts);
        Assert.False(bin.Loads);
        Assert.Equal([Preview], bin.Host.Asked);
        bin.Host.Bytes = 2_000_000_000;
        bin.Status();
        Assert.Contains("2 GB", bin.Texts);
        Assert.Equal([Preview, Preview], bin.Host.Asked);
    });

    /// <summary>Before the first count has ended the loader stands there and Empty Bin can be used; statuses meanwhile ask once more, not once each.</summary>
    [Fact]
    public void Before_the_first_count_the_bin_loads_and_can_be_emptied() => WithBin(ThemeMode.Light, bin =>
    {
        Assert.True(bin.Loads);
        Assert.True(bin.Press("Empty Bin").IsEnabled);
        Assert.Single(bin.Dialogs.Confirmations);
        for (var i = 0; i < 3; i++) bin.Status();
        Assert.Equal([Preview], bin.Host.Asked);
        bin.Host.Release();
        bin.Turn();
        Assert.Equal([Preview, Preview], bin.Host.Asked);
        Assert.False(bin.Loads);
        Assert.Contains("47.3 GB", bin.Texts);
    }, host =>
    {
        host.Hold();
    }, confirm: false);

    /// <summary>The refresh sign asks for a new count and leaves one line in the log; the old number and the loader stand there until it has ended.</summary>
    [Fact]
    public void A_refresh_keeps_the_old_number_beside_the_loader() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Hold();
        bin.Host.Bytes = 1_000_000_000;
        FailureLog.Presses(() => { bin.Press("Refresh"); }, nameof(EmptyBin.Recount)).GetAwaiter().GetResult();
        Assert.Equal([Preview, Recount], bin.Host.Asked);
        Assert.Contains("47.3 GB", bin.Texts);
        Assert.True(bin.Loads);
        bin.Host.Release();
        bin.Turn();
        Assert.Contains("1 GB", bin.Texts);
        Assert.False(bin.Loads);
    });

    /// <summary>A refresh pressed while a status is being answered is counted after it, also when that answer fails, and its number is the last. The loader and the line in the log come at the press.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_refresh_during_a_status_is_counted_after_it(bool fails) => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Hold();
        bin.Status();
        bin.Host.Unread = fails ? new(ApiResult.Failed, Reason: "Bin cannot be measured") : null;
        FailureLog.Presses(() => { bin.Press("Refresh"); }, nameof(EmptyBin.Recount)).GetAwaiter().GetResult();
        Assert.True(bin.Loads);
        Assert.Equal([Preview, Preview], bin.Host.Asked);
        bin.Host.Next();
        bin.Turn();
        Assert.Equal([Preview, Preview, Recount], bin.Host.Asked);
        Assert.True(bin.Loads);
        bin.Host.Unread = null;
        bin.Host.Bytes = 1_000_000_000;
        bin.Host.Release();
        bin.Turn();
        Assert.False(bin.Loads);
        Assert.Contains("1 GB", bin.Texts);
        Assert.Null(bin.Settings.Bins.Rows[0].ErrorMessage);
    });

    /// <summary>A status during a refresh asks only after the count, so its answer is the newer one; after a count that failed it does not ask, and the failure stays told.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void A_status_during_a_refresh_waits_for_the_count(bool fails) => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Hold();
        bin.Press("Refresh");
        for (var i = 0; i < 3; i++) bin.Status();
        Assert.Equal([Preview, Recount], bin.Host.Asked);
        bin.Host.Unread = fails ? new(ApiResult.Failed, Reason: "Bin cannot be measured") : null;
        bin.Host.Bytes = 1_000_000_000;
        bin.Host.Next();
        bin.Turn();
        Assert.False(bin.Loads);
        bin.Host.Unread = null;
        bin.Host.Bytes = 2_000_000_000;
        bin.Host.Release();
        bin.Turn();
        Assert.Equal(fails ? [Preview, Recount] : [Preview, Recount, Preview], bin.Host.Asked);
        Assert.Contains(fails ? "47.3 GB" : "2 GB", bin.Texts);
        Assert.Equal(fails ? "Bin cannot be measured" : null, bin.Settings.Bins.Rows[0].ErrorMessage);
    });

    /// <summary>When the service went away during a read, the first status of the service that is back brings the size, and nothing says any more that the result is unknown.</summary>
    [Theory, InlineData(ApiResult.Unknown), InlineData(ApiResult.Unavailable), InlineData(ApiResult.NotRunning)]
    public void The_size_comes_back_with_the_service(string lost) => WithBin(ThemeMode.Light, bin =>
    {
        var told = HostOutcomeText.Display(new(lost));
        bin.Host.Unread = new(lost);
        bin.Status();
        Assert.Contains(told, bin.Texts);
        bin.Host.Unread = null;
        bin.Host.Bytes = 2_000_000_000;
        bin.Status();
        Assert.Contains("2 GB", bin.Texts);
        Assert.DoesNotContain(told, bin.Texts);
    });

    /// <summary>An emptying answered while the service was not there is told while no size can be read and gone with the first size; it is not sent again.</summary>
    [Theory, InlineData(ApiResult.NotRunning), InlineData(ApiResult.Unavailable), InlineData(ApiResult.Unknown)]
    public void An_emptying_while_the_service_was_not_there_is_told_until_the_size_is_back(string lost) => WithBin(ThemeMode.Light, bin =>
    {
        var told = HostOutcomeText.Display(new(lost));
        bin.Host.Refusal = new(lost);
        bin.Press("Empty Bin");
        Assert.Contains(told, bin.Settings.Bins.Rows[0].ErrorMessage);
        Assert.DoesNotContain("47.3 GB", bin.Texts);
        bin.Host.Unread = null;
        bin.Status();
        Assert.Contains("47.3 GB", bin.Texts);
        Assert.Null(bin.Settings.Bins.Rows[0].ErrorMessage);
        Assert.Single(bin.Host.Asked, Emptying);
    }, host =>
    {
        host.Unread = new(lost);
    });

    /// <summary>An emptying whose answer was lost is not sent again; its unknown result is told until a size has been read.</summary>
    [Fact]
    public void An_emptying_with_a_lost_answer_is_told_until_the_size_is_back() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Refusal = new(ApiResult.Unknown);
        bin.Host.Unread = new(ApiResult.Unavailable);
        bin.Press("Empty Bin");
        Assert.StartsWith(ClientText.Get(ClientKey.ResultUnknown), bin.Settings.Bins.Rows[0].ErrorMessage);
        bin.Host.Unread = null;
        bin.Status();
        Assert.Null(bin.Settings.Bins.Rows[0].ErrorMessage);
        Assert.Contains("47.3 GB", bin.Texts);
        Assert.Single(bin.Host.Asked, Emptying);
    });

    /// <summary>Once the emptying is answered, both buttons can be used, although the new size is still being read; a status meanwhile does not grey them.</summary>
    [Fact]
    public void After_an_emptying_the_buttons_are_free_before_the_new_size() => WithBin(ThemeMode.Light, bin =>
    {
        void Free()
        {
            Assert.True(bin.Button("Empty Bin").IsEnabled);
            Assert.True(bin.Button("Refresh").IsEnabled);
            Assert.False(bin.Loads);
        }
        bin.Host.Hold();
        bin.Press("Empty Bin");
        Assert.False(bin.Button("Empty Bin").IsEnabled);
        Assert.False(bin.Button("Refresh").IsEnabled);
        bin.Host.Next();
        bin.Turn();
        Assert.Equal([Preview, Emptying, Preview], bin.Host.Asked);
        Free();
        bin.Status();
        Free();
        bin.Host.Release();
        bin.Turn();
        Free();
        Assert.Contains("0 B", bin.Texts);
    });

    /// <summary>The new size is read after an emptying although a status could not read it while the emptying ran.</summary>
    [Fact]
    public void An_emptying_reads_the_size_after_a_failed_status() => WithBin(ThemeMode.Light, bin =>
    {
        var emptying = bin.Host.Hold();
        bin.Press("Empty Bin");
        bin.Host.Hold();
        bin.Status();
        bin.Host.Unread = new(ApiResult.Failed, Reason: "Bin cannot be measured");
        bin.Host.Release();
        bin.Turn();
        Assert.Contains("Bin cannot be measured", bin.Texts);
        bin.Host.Unread = null;
        emptying.SetResult();
        bin.Turn();
        Assert.Contains("0 B", bin.Texts);
        Assert.Null(bin.Settings.Bins.Rows[0].ErrorMessage);
    });

    /// <summary>The question comes without a count before it. Only a confirmed one empties, once, and then the new size is read; a cancelled one leaves no line in the log.</summary>
    [Fact]
    public void Emptying_asks_at_once_and_only_a_yes_empties() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Asked.Clear();
        FailureLog.Presses(() => { bin.Press("Empty Bin"); }).GetAwaiter().GetResult();
        var question = Assert.Single(bin.Dialogs.Confirmations);
        Assert.True(question.IsDestructive);
        Assert.Equal(ClientText.Get(ClientKey.EmptyBinWarning) + Environment.NewLine + RecoveryBin.Folder, question.Message);
        Assert.Empty(bin.Host.Asked);
        bin.Dialogs.ConfirmResult = true;
        bin.Press("Empty Bin");
        Assert.Equal([Emptying, Preview], bin.Host.Asked);
        Assert.Contains("0 B", bin.Texts);
        Assert.Null(bin.Settings.Bins.Rows[0].ErrorMessage);
    }, confirm: false);

    /// <summary>What could not be deleted is told until the next emptying, also after a status and a refresh; when the size cannot be read either, both are, and a refresh takes away only that.</summary>
    [Fact]
    public void A_refused_emptying_is_told() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Refusal = new(ApiResult.Failed, Reason: "Bin is in use");
        bin.Press("Empty Bin");
        bin.Status();
        Assert.Contains("Bin is in use", bin.Texts);
        bin.Host.Unread = new(ApiResult.Failed, Reason: "Bin cannot be measured");
        bin.Press("Empty Bin");
        Assert.Contains("Bin is in use" + Environment.NewLine + "Bin cannot be measured", bin.Texts);
        bin.Host.Unread = null;
        bin.Press("Refresh");
        Assert.Equal("Bin is in use", bin.Settings.Bins.Rows[0].ErrorMessage);
        bin.Host.Refusal = null;
        bin.Press("Empty Bin");
        Assert.Null(bin.Settings.Bins.Rows[0].ErrorMessage);
    });

    /// <summary>A failed count is told and not asked for again at each status, only by the refresh sign or when the group is shown anew.</summary>
    [Fact]
    public void A_failed_count_is_not_repeated_by_a_status() => WithBin(ThemeMode.Light, bin =>
    {
        Assert.Contains("Bin cannot be measured", bin.Texts);
        Assert.False(bin.Loads);
        for (var i = 0; i < 3; i++) bin.Status();
        Assert.Equal([Preview], bin.Host.Asked);
        bin.Press("Refresh");
        Assert.Equal([Preview, Recount], bin.Host.Asked);
        bin.Host.Unread = null;
        bin.Tab(1);
        bin.Tab(0);
        Assert.Equal([Preview, Recount, Preview], bin.Host.Asked);
        Assert.DoesNotContain("Bin cannot be measured", bin.Texts);
        Assert.Contains("47.3 GB", bin.Texts);
    }, host =>
    {
        host.Unread = new(ApiResult.Failed, Reason: "Bin cannot be measured");
    });

    /// <summary>Leaving the page does not end an emptying. Meanwhile no status asks, and coming back shows that it still runs.</summary>
    [Fact]
    public void An_emptying_goes_on_while_the_page_is_left() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Host.Hold();
        bin.Press("Empty Bin");
        Assert.True(bin.Loads);
        Assert.Contains("47.3 GB", bin.Texts);
        bin.Tab(1);
        bin.Host.Asked.Clear();
        bin.Status();
        Assert.Empty(bin.Host.Asked);
        bin.Tab(0);
        Assert.True(bin.Loads);
        bin.Host.Release();
        bin.Turn();
        Assert.False(bin.Loads);
        Assert.Contains("0 B", bin.Texts);
    });

    /// <summary>In the window of the app another page ends the asking, and Settings takes it up again.</summary>
    [Fact]
    public void Another_page_of_the_window_ends_the_asking() => wpf.Run(app => XamlSmokeTests.WithThemes(app, ThemeMode.Light, themes =>
    {
        var host = new BinHost();
        var fake = TestHost.CreateHost();
        using var shell = new ShellViewModel(fake, new SynchronousDispatcher(), new RecordingDialogService(), new RecordingExternalActions(), host, themes);
        var settings = shell.Navigation.Single(page => page.ViewModel is SettingsViewModel);
        shell.SelectedNavigation = settings;
        var window = new MainWindow { DataContext = shell, ShowActivated = false, ShowInTaskbar = false };
        void Turn() => window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
        try
        {
            window.Show();
            Turn();
            Assert.NotEmpty(host.Asked);
            shell.SelectedNavigation = shell.Navigation[0];
            Turn();
            Assert.NotSame(settings.ViewModel, shell.CurrentViewModel);
            host.Asked.Clear();
            shell.Settings!.ApplyStatus(Known(ThemeMode.Light));
            Assert.Empty(host.Asked);
            shell.SelectedNavigation = settings;
            Turn();
            Assert.NotEmpty(host.Asked);
        }
        finally
        {
            window.DataContext = null;
            window.Close();
        }
    }));

    /// <summary>The folder button opens the bin's folder and nothing else.</summary>
    [Fact]
    public void The_folder_button_opens_the_bin() => WithBin(ThemeMode.Light, bin =>
    {
        bin.Press("Open in Explorer");
        Assert.Equal([RecoveryBin.Folder], bin.External.OpenedLocalFolders);
        Assert.Empty(bin.External.OpenedLinks);
    });

    /// <summary>The keyboard goes through the group from top to bottom and from left to right.</summary>
    [Fact]
    public void The_keyboard_follows_the_order_of_the_group() => WithBin(ThemeMode.Light, bin =>
    {
        var stops = XamlSmokeTests.FindVisualChildren<Control>(bin.View).Where(control => control is Button or TextBox && control.IsVisible && control.IsTabStop).ToArray();
        Assert.All(stops, stop => Assert.Equal(int.MaxValue, stop.TabIndex));
        var names = stops.Select(System.Windows.Automation.AutomationProperties.GetName).ToList();
        Assert.Equal(["Open in Explorer", "Keep files for", "Maximum size", "Refresh", "Empty Bin"], names.Skip(names.IndexOf("Open in Explorer")).Take(5));
    });

    /// <summary>A picture shows a made-up user in the place of the one who runs the tests; the page itself keeps its text and goes on following its data.</summary>
    [Fact]
    public void A_picture_shows_no_real_user() => WithBin(ThemeMode.Light, bin =>
    {
        var directory = Directory.CreateTempSubdirectory();
        byte[] Picture()
        {
            WpfPng.Save(bin.View, (int)bin.View.ActualWidth, (int)bin.View.ActualHeight, directory.FullName, "bin.png");
            return File.ReadAllBytes(Path.Combine(directory.FullName, "bin.png"));
        }
        try
        {
            bin.Button("Save Backup").BringIntoView();
            bin.Turn();
            var saved = Picture();
            Assert.Contains(bin.Settings.BinHint, bin.Texts);
            bin.Settings.BinDays.Value = 7;
            bin.Turn();
            Assert.Contains(bin.Settings.BinHint, bin.Texts);
            bin.Settings.BinDays.Value = 30;
            bin.Turn();
            var hint = XamlSmokeTests.FindVisualChildren<TextBlock>(bin.View).Single(text => text.Text == bin.Settings.BinHint);
            hint.Text = ClientText.Format(ClientKey.BinLocation, 30, @"%USERPROFILE%\AppData\Local\Massdex\SyncShark\Recovery");
            bin.Turn();
            Assert.Equal(Picture(), saved);
        }
        finally { directory.Delete(true); }
    });

    /// <summary>Renders each state at the usual width and at both widths of the smallest window, and checks that every control of the group, the number and the loader lie inside the page.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void The_bin_fits_the_page_in_every_state(ThemeMode mode)
    {
        foreach (var width in new[] { 1044, 442, 304 }) WithBin(mode, bin =>
        {
            void Picture(string state, bool number, bool loader)
            {
                bin.Turn();
                bin.Button("Save Backup").BringIntoView();
                bin.Turn();
                FolderChangesRenderTests.PictureFile(bin.View, $"Bin-{state}-{width}", mode.ToString());
                foreach (var name in new[] { "Open in Explorer", "Refresh", "Empty Bin" }) bin.Inside(bin.Button(name));
                bin.Inside(bin.Limit);
                Assert.Equal(bin.Field("Keep files for").TranslatePoint(new(), bin.View).X, bin.Limit.TranslatePoint(new(), bin.View).X);
                var numbers = XamlSmokeTests.FindVisualChildren<TextBlock>(bin.View).Where(text => text.IsVisible && text.Text == "47.3 GB").ToArray();
                Assert.Equal(number ? 1 : 0, numbers.Length);
                Assert.All(numbers, bin.Inside);
                var loaders = XamlSmokeTests.FindVisualChildren<Control>(bin.View).Where(control => control.IsVisible && control.Template == bin.View.FindResource("LoadingRows")).ToArray();
                Assert.Equal(loader ? 1 : 0, loaders.Length);
                Assert.All(loaders, bin.Inside);
                var (left, right) = (bin.Button("Refresh"), bin.Button("Empty Bin"));
                Assert.True(left.TranslatePoint(new(left.ActualWidth, 0), bin.View).X <= right.TranslatePoint(new(), bin.View).X);
            }
            Picture("loading", number: false, loader: true);
            bin.Host.Release();
            Picture("usual", number: true, loader: false);
            bin.Type("0");
            Picture("limit-refused", number: true, loader: false);
            bin.Type("");
            Picture("no-limit", number: true, loader: false);
            bin.Host.Hold();
            bin.Press("Refresh");
            Picture("refresh", number: true, loader: true);
            bin.Host.Release();
            bin.Turn();
            bin.Host.Hold();
            bin.Host.Refusal = new(ApiResult.Failed, Reason: ClientText.Get(ClientKey.SyncSharkDidNotComplete));
            bin.Press("Empty Bin");
            Picture("emptying", number: true, loader: true);
            bin.Host.Release();
            Picture("refused", number: true, loader: false);
        }, host =>
        {
            host.Hold();
        }, width: width);
    }

    /// <summary>With a second bin the text loses its path, the size counts for all bins, and each bin has a row with its folder, its size and its own buttons. Without it the group is again as before.</summary>
    [Fact]
    public void A_second_bin_brings_a_row_for_each() => WithBin(ThemeMode.Light, bin =>
    {
        void One()
        {
            Assert.Equal([RecoveryBin.Folder], bin.Settings.Bins.Rows.Select(row => row.Place));
            Assert.Contains(ClientText.Format(ClientKey.BinLocation, 30, RecoveryBin.Folder), bin.Texts);
            Assert.DoesNotContain(RecoveryBin.Folder, bin.Texts);
            Assert.NotNull(bin.Limit);
            foreach (var name in Buttons) Assert.True(bin.Button(ClientText.Get(name)).IsEnabled);
        }
        bin.Status(30);
        One();
        bin.Host.Bins[Second] = 2_000_000_000;
        bin.Status(30);
        Assert.Equal([RecoveryBin.Folder, Second], bin.Settings.Bins.Rows.Select(row => row.Place));
        Assert.Contains(ClientText.Format(ClientKey.BinsKept, 30), bin.Texts);
        Assert.Contains(ClientText.Get(ClientKey.MaximumSizeOfBins), bin.Texts);
        Assert.NotNull(bin.Field(ClientText.Get(ClientKey.MaximumSizeOfBins)));
        foreach (var text in new[] { RecoveryBin.Folder, "47.3 GB", Second, "2 GB" }) Assert.Single(bin.Texts, text);
        foreach (var name in Buttons)
        {
            Assert.DoesNotContain(XamlSmokeTests.FindVisualChildren<Button>(bin.View), button => button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(button) == ClientText.Get(name));
            Assert.True(bin.Button(Named(name, RecoveryBin.Folder)).IsEnabled);
            Assert.True(bin.Button(Named(name, Second)).IsEnabled);
        }
        bin.Host.Bins.Remove(Second);
        bin.Status(30);
        One();
    });

    /// <summary>Emptying, counting, a failure and the folder button of one row reach its bin alone; the other row can be used meanwhile.</summary>
    [Fact]
    public void Each_row_acts_on_its_own_bin() => WithBin(ThemeMode.Light, bin =>
    {
        var (first, second) = (bin.Settings.Bins.Rows[0], bin.Settings.Bins.Rows[1]);
        void Free(string folder, bool free)
        {
            Assert.Equal(free, bin.Button(Named(ClientKey.EmptyBinNow, folder)).IsEnabled);
            Assert.Equal(free, bin.Button(Named(ClientKey.Refresh, folder)).IsEnabled);
        }
        bin.Press(Named(ClientKey.OpenLocalFolder, Second));
        Assert.Equal([Second], bin.External.OpenedLocalFolders);
        bin.Host.Asked.Clear();
        var emptying = bin.Host.Hold();
        bin.Press(Named(ClientKey.EmptyBinNow, Second));
        Assert.Equal(ClientText.Get(ClientKey.EmptyBinWarning) + Environment.NewLine + Second, Assert.Single(bin.Dialogs.Confirmations).Message);
        Assert.Equal([Emptying with { Folder = Second, Shown = Second }], bin.Host.Asked);
        Free(Second, false);
        Free(RecoveryBin.Folder, true);
        Assert.False(first.Loading);
        Assert.True(second.Loading);
        emptying.SetResult();
        bin.Turn();
        Free(Second, true);
        Assert.Equal(("47.3 GB", "0 B"), (first.Size, second.Size));
        Assert.Equal(47_300_000_000, bin.Host.Bins[RecoveryBin.Folder]);

        bin.Host.Asked.Clear();
        bin.Host.Bins[Second] = 1_000_000_000;
        var counting = bin.Host.Hold();
        bin.Press(Named(ClientKey.Refresh, Second));
        Assert.Equal([Recount with { Folder = Second }], bin.Host.Asked);
        Free(RecoveryBin.Folder, true);
        Assert.Equal((false, true), (first.Loading, second.Loading));
        counting.SetResult();
        bin.Turn();
        Assert.Equal("1 GB", second.Size);

        bin.Host.Unread = new(ApiResult.Failed, Reason: "Bin cannot be measured");
        bin.Press(Named(ClientKey.Refresh, Second));
        bin.Host.Unread = null;
        Assert.Equal((null, "Bin cannot be measured"), (first.ErrorMessage, second.ErrorMessage));
        bin.Host.Refusal = new(ApiResult.Failed, Reason: "Bin is in use");
        bin.Press(Named(ClientKey.EmptyBinNow, RecoveryBin.Folder));
        Assert.Equal(("Bin is in use", "Bin cannot be measured"), (first.ErrorMessage, second.ErrorMessage));
        Assert.Equal(("47.3 GB", "1 GB"), (first.Size, second.Size));
    }, host => host.Bins[Second] = 2_000_000_000);

    /// <summary>The row, its folder button and the question say the folder that the user finds; every request carries the name of the bin.</summary>
    [Fact]
    public void A_row_shows_its_folder_and_asks_by_the_name_of_its_bin() => WithBin(ThemeMode.Light, bin =>
    {
        Assert.Contains(Second, bin.Texts);
        Assert.DoesNotContain(bin.Texts, text => text.Contains(Volume, StringComparison.Ordinal));
        bin.Press(Named(ClientKey.OpenLocalFolder, Second));
        Assert.Equal([Second], bin.External.OpenedLocalFolders);
        bin.Host.Asked.Clear();
        bin.Press(Named(ClientKey.Refresh, Second));
        bin.Press(Named(ClientKey.EmptyBinNow, Second));
        Assert.Equal(ClientText.Get(ClientKey.EmptyBinWarning) + Environment.NewLine + Second, Assert.Single(bin.Dialogs.Confirmations).Message);
        Assert.Equal(new[] { Recount with { Folder = Volume }, Emptying with { Folder = Volume, Shown = Second }, Preview with { Folder = Volume } }, bin.Host.Asked);
        Assert.Contains("0 B", bin.Texts);
    }, SecondDrive);

    /// <summary>When another drive has taken the letter, the old row empties nothing of it, and the answer brings that drive its own row.</summary>
    [Fact]
    public void A_drive_that_took_the_letter_is_not_emptied_by_the_old_row() => WithBin(ThemeMode.Light, bin =>
    {
        const string Other = @"\\?\Volume{00000000-0000-0000-0000-000000000002}\SyncShark-Recovery-S-1-5-21-1-2-3-1001";
        var old = bin.Settings.Bins.Rows[1];
        bin.Host.Bins.Remove(Volume);
        bin.Host.Bins[Other] = 3_000_000_000;
        bin.Host.Shown[Other] = Second;
        bin.Press(Named(ClientKey.EmptyBinNow, Second));
        Assert.Equal(3_000_000_000, bin.Host.Bins[Other]);
        Assert.NotSame(old, bin.Settings.Bins.Rows[1]);
        Assert.Equal((2, Second, "3 GB", null), (bin.Settings.Bins.Rows.Count, bin.Settings.Bins.Rows[1].Place, bin.Settings.Bins.Rows[1].Size, bin.Settings.Bins.Rows[1].ErrorMessage));
    }, SecondDrive);

    /// <summary>A drive that comes under another letter is shown there.</summary>
    [Fact]
    public void A_drive_under_a_new_letter_is_shown_there() => WithBin(ThemeMode.Light, bin =>
    {
        var moved = "G" + Second[1..];
        bin.Host.Shown[Volume] = moved;
        bin.Status();
        Assert.Equal([RecoveryBin.Folder, moved], bin.Settings.Bins.Rows.Select(row => row.Place));
        Assert.Contains("2 GB", bin.Texts);
    }, SecondDrive);

    private static void SecondDrive(BinHost host)
    {
        host.Bins[Volume] = 2_000_000_000;
        host.Shown[Volume] = Second;
    }

    /// <summary>At a status each row asks once for its own number and takes no other one from the answer. A row that counts does not ask again, and one whose count failed keeps its number and its message, also while the other row loses the service and gets it back.</summary>
    [Fact]
    public void Each_row_asks_once_for_itself_at_a_status() => WithBin(ThemeMode.Light, bin =>
    {
        var (home, other) = (bin.Settings.Bins.Rows[0], bin.Settings.Bins.Rows[1]);
        void Follows(string[] asked, long first, long second, string sizes)
        {
            bin.Host.Bins[RecoveryBin.Folder] = first;
            bin.Host.Bins[Second] = second;
            bin.Host.Asked.Clear();
            bin.Status();
            Assert.Equal(asked.Select(folder => Preview with { Folder = folder }), bin.Host.Asked);
            Assert.Equal(sizes, string.Join(", ", bin.Settings.Bins.Rows.Select(row => row.Size)));
        }
        Follows([RecoveryBin.Folder, Second], 1_000_000_000, 3_000_000_000, "1 GB, 3 GB");
        var counting = bin.Host.Hold();
        bin.Press(Named(ClientKey.Refresh, RecoveryBin.Folder));
        bin.Host.Let();
        Follows([Second], 4_000_000_000, 5_000_000_000, "1 GB, 5 GB");
        bin.Host.Unread = new(ApiResult.Failed, Reason: "Bin cannot be measured");
        bin.Host.UnreadBin = RecoveryBin.Folder;
        counting.SetResult();
        bin.Turn();
        Follows([Second], 6_000_000_000, 7_000_000_000, "1 GB, 7 GB");
        bin.Host.Unread = new(ApiResult.Unavailable);
        bin.Host.UnreadBin = Second;
        bin.Status();
        Assert.Equal(("Bin cannot be measured", HostOutcomeText.Display(new(ApiResult.Unavailable))), (home.ErrorMessage, other.ErrorMessage));
        bin.Host.Unread = null;
        Follows([Second], 8_000_000_000, 9_000_000_000, "1 GB, 9 GB");
        Assert.Equal(("Bin cannot be measured", null), (home.ErrorMessage, other.ErrorMessage));
    }, host => host.Bins[Second] = 2_000_000_000);

    /// <summary>When one row or both met a lost service, one status after the service answers again shows the new size in every row and no message.</summary>
    [Fact]
    public void One_status_brings_the_size_back_to_both_rows()
    {
        void Back(bool both) => WithBin(ThemeMode.Light, bin =>
        {
            var (first, second) = (bin.Settings.Bins.Rows[0], bin.Settings.Bins.Rows[1]);
            var told = HostOutcomeText.Display(new(ApiResult.Unavailable));
            bin.Host.Unread = new(ApiResult.Unavailable);
            bin.Host.UnreadBin = both ? null : RecoveryBin.Folder;
            bin.Status();
            Assert.Equal((told, both ? told : null), (first.ErrorMessage, second.ErrorMessage));
            bin.Host.Unread = null;
            bin.Host.Bins[RecoveryBin.Folder] = 1_000_000_000;
            bin.Host.Bins[Second] = 3_000_000_000;
            bin.Status();
            Assert.Equal(("1 GB", "3 GB"), (first.Size, second.Size));
            Assert.Equal((null, null), (first.ErrorMessage, second.ErrorMessage));
        }, host => host.Bins[Second] = 2_000_000_000);
        Back(false);
        Back(true);
    }

    /// <summary>A bin that cannot be counted tells which bins there are, so the others get their rows and numbers.</summary>
    [Fact]
    public void A_failed_count_does_not_hide_the_other_bin() => WithBin(ThemeMode.Light, bin =>
    {
        Assert.Equal([RecoveryBin.Folder, Second], bin.Settings.Bins.Rows.Select(row => row.Place));
        Assert.Equal((null, "2 GB"), (bin.Settings.Bins.Rows[0].Size, bin.Settings.Bins.Rows[1].Size));
        Assert.Equal(("Bin cannot be measured", null), (bin.Settings.Bins.Rows[0].ErrorMessage, bin.Settings.Bins.Rows[1].ErrorMessage));
    }, host =>
    {
        host.Bins[Second] = 2_000_000_000;
        host.Unread = new(ApiResult.Failed, Reason: "Bin cannot be measured");
        host.UnreadBin = RecoveryBin.Folder;
    });

    /// <summary>Where only another drive has a bin, the text, the folder button and the question name that one; where none has, the size is nothing.</summary>
    [Fact]
    public void The_only_bin_is_the_one_that_is_told() => WithBin(ThemeMode.Light, bin =>
    {
        Assert.Contains("0 B", bin.Texts);
        Assert.Contains(RecoveryBin.Folder, bin.Settings.BinHint);
        bin.Host.Bins[Second] = 2_000_000_000;
        bin.Status(30);
        Assert.Contains(ClientText.Format(ClientKey.BinLocation, 30, Second), bin.Texts);
        Assert.Contains("2 GB", bin.Texts);
        bin.Press(ClientText.Get(ClientKey.OpenLocalFolder));
        bin.Press(ClientText.Get(ClientKey.EmptyBinNow));
        Assert.Equal([Second], bin.External.OpenedLocalFolders);
        Assert.EndsWith(Second, Assert.Single(bin.Dialogs.Confirmations).Message);
        Assert.Equal(0, bin.Host.Bins[Second]);
    }, host => host.Bins.Clear());

    /// <summary>Renders two bins, one with a long folder, at the usual width and at both widths of the smallest window: every button stays on the page and a cut folder is told whole by its hint.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void Two_bins_fit_the_page(ThemeMode mode)
    {
        const string Mounted = @"D:\Mounted drives for the archive of this house\Second shelf\SyncShark-Recovery-S-1-5-21-1-2-3-1001";
        foreach (var width in new[] { 1044, 442, 304 }) WithBin(mode, bin =>
        {
            bin.Button(ClientText.Get(ClientKey.SaveBackup)).BringIntoView();
            bin.Turn();
            FolderChangesRenderTests.PictureFile(bin.View, $"Bins-two-{width}", mode.ToString());
            foreach (var folder in new[] { RecoveryBin.Folder, Mounted })
            {
                var text = Assert.Single(XamlSmokeTests.FindVisualChildren<TextBlock>(bin.View), text => text.IsVisible && text.Text == folder);
                Assert.Equal(folder, text.ToolTip);
                bin.Inside(text);
                foreach (var name in Buttons) bin.Inside(bin.Button(Named(name, folder)));
            }
        }, host => host.Bins[Mounted] = 2_000_000_000, width: width);
    }

    private static readonly ClientKey[] Buttons = [ClientKey.OpenLocalFolder, ClientKey.Refresh, ClientKey.EmptyBinNow];

    private static string Named(ClientKey name, string folder) => ClientText.Get(name) + " " + folder;

    private static StatusRead Known(ThemeMode mode, int? days = null, int? limit = null) =>
        new(ApiResult.Success, new("host", ApiWire.Version, [], HostInfo.Ready, null, 0, new(Theme: mode, RecycleBinTrimDays: days, RecycleBinMaxGigabytes: limit)), []);

    private void WithBin(ThemeMode mode, Action<ShownBin> check, Action<BinHost>? prepare = null, bool confirm = true, int width = 1044) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes =>
    {
        var host = new BinHost();
        prepare?.Invoke(host);
        var dialogs = new RecordingDialogService { ConfirmResult = confirm };
        var external = new RecordingExternalActions();
        var settings = new SettingsViewModel(themes, external, @"Software\" + Guid.NewGuid(), host, dialogs: dialogs);
        var view = new SettingsView { DataContext = settings, Width = width, Height = 722 };
        view.Background = (System.Windows.Media.Brush)app.FindResource("Canvas");
        var window = new Window { Content = view, SizeToContent = SizeToContent.WidthAndHeight, WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            var bin = new ShownBin(view, settings, host, dialogs, external, mode);
            bin.Turn();
            check(bin);
        }
        finally { window.Close(); }
    }));

    // The group as the user sees it.
    private sealed record ShownBin(SettingsView View, SettingsViewModel Settings, BinHost Host, RecordingDialogService Dialogs, RecordingExternalActions External, ThemeMode Mode)
    {
        internal string[] Texts => [.. XamlSmokeTests.FindVisualChildren<TextBlock>(View).Where(text => text.IsVisible).Select(text => text.Text)];
        internal bool Loads => Texts.Contains(ClientText.Get(ClientKey.LoadingRows));

        internal void Turn()
        {
            View.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            View.UpdateLayout();
        }

        internal void Status(int? days = null, int? limit = null)
        {
            Settings.ApplyStatus(Known(Mode, days, limit));
            Turn();
        }

        internal void Inside(FrameworkElement part)
        {
            var place = part.TransformToAncestor(View).TransformBounds(new Rect(part.RenderSize));
            Assert.True(place.Width > 0);
            Assert.InRange(place.Left, 0, View.ActualWidth);
            Assert.InRange(place.Right, 0, View.ActualWidth);
        }

        internal TextBox Limit => Field("Maximum size");

        internal TextBox Field(string name) => Assert.Single(XamlSmokeTests.FindVisualChildren<TextBox>(View),
            field => field.IsVisible && System.Windows.Automation.AutomationProperties.GetName(field) == name);

        internal void Focus(TextBox field)
        {
            var scope = System.Windows.Input.FocusManager.GetFocusScope(field);
            System.Windows.Input.FocusManager.SetFocusedElement(scope, field);
        }

        // Types into the field of the largest size, or the given one, and leaves it, which saves.
        internal void Type(string text, TextBox? field = null)
        {
            var box = field ?? Limit;
            Focus(box);
            box.Text = text;
            Leave(box);
        }

        // Leaves the field as it stands, without typing into it.
        internal void Leave(TextBox? field = null)
        {
            var box = field ?? Limit;
            System.Windows.Input.FocusManager.SetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(box), View.StartupToggle);
            Turn();
        }

        internal void Tab(int index)
        {
            Assert.Single(XamlSmokeTests.FindVisualChildren<TabControl>(View)).SelectedIndex = index;
            Turn();
        }

        internal Button Button(string name) => Assert.Single(XamlSmokeTests.FindVisualChildren<Button>(View),
            button => button.IsVisible && System.Windows.Automation.AutomationProperties.GetName(button) == name);

        internal Button Press(string name)
        {
            var button = Button(name);
            Assert.True(button.IsEnabled);
            button.Command.Execute(button.CommandParameter);
            Turn();
            return button;
        }
    }

    // Answers for the bin as the host does: at once, or when released, all together or the next one alone.
    private sealed class BinHost() : ForwardingHost(new([]))
    {
        private TaskCompletionSource? held;
        private TaskCompletionSource? heldSave;
        internal List<EmptyBin> Asked { get; } = [];
        internal List<HostSettings> Saved { get; } = [];
        internal SortedDictionary<string, long?> Bins { get; } = new(StringComparer.Ordinal) { [RecoveryBin.Folder] = 47_300_000_000 };
        internal Dictionary<string, string> Shown { get; } = [];
        internal long Bytes { set => Bins[RecoveryBin.Folder] = value; }
        internal string? UnreadBin;
        internal ApiResult? Refusal, Unread, SaveAnswer;
        internal Exception? SaveError;
        internal TaskCompletionSource Hold() => held = new();
        internal void Let() => held = null;
        internal void HoldSave() => heldSave = new();
        internal void Release() => held?.TrySetResult();
        internal void ReleaseSave()
        {
            heldSave?.TrySetResult();
            heldSave = null;
        }
        internal void Next()
        {
            var next = held;
            Hold();
            next!.SetResult();
        }

        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (input is HostSettings change)
            {
                Saved.Add(change);
                if (heldSave is { } save)
                    await save.Task;
                if (SaveError is { } error)
                    throw error;
                if (SaveAnswer is { } answer)
                    return answer;
            }
            if (input is not EmptyBin bin) return await Host.Call(method, input, ct);
            Asked.Add(bin);
            if (held is { } wait) await wait.Task;
            var bins = Bins.Select(known => new PrivateBinSize(known.Key, known.Value, Shown.GetValueOrDefault(known.Key))).ToArray();
            if (bin.Preview) return Unread != null && (UnreadBin ?? bin.Folder) == bin.Folder ? Unread with { Value = bins } : new(ApiResult.Ok, bins);
            if (Refusal != null) return Refusal;
            if (!Bins.ContainsKey(bin.Folder!)) return new(ApiResult.Absent);
            Bins[bin.Folder!] = 0;
            return new(ApiResult.Ok);
        }
    }

    [Fact]
    public void The_rename_setting_is_read_from_the_host_and_saved_by_it() => wpf.Run(app =>
    {
        var directory = Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
        var host = new Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost([]);
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host);
        HostInfo Info(bool fix) => new("host", ApiWire.Version, [], HostInfo.Ready, null, 0, new(fix));
        // The row shows the host's saved value from the status read.
        settings.ApplyStatus(new(new(ApiResult.Ok), Info(true), []));
        Assert.True(settings.FixWindowsNames.Value);
        // A change is sent to the host; while the host refuses it, the row keeps the host's value and shows why.
        host.StartupRefusal = "This service cannot take app settings.";
        settings.FixWindowsNames.Value = false;
        Assert.True(settings.FixWindowsNames.Value); Assert.True(settings.FixWindowsNames.HasError);
        host.StartupRefusal = null; var sends = host.Sends;
        settings.FixWindowsNames.Value = false;
        Assert.False(settings.FixWindowsNames.Value); Assert.False(settings.FixWindowsNames.HasError); Assert.Equal(sends + 1, host.Sends);
        Assert.False(File.Exists(Path.Combine(directory.FullName, "fix-windows-names.txt")));
        directory.Delete(true); app.Resources.MergedDictionaries[0] = palette;
    });

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Toggle_preserves_host_and_shows_a_collision_only_beside_the_switch(ThemeMode mode) => wpf.Run(app =>
    {
        var runKey = @"Software\" + Guid.NewGuid();
        using var key = Registry.CurrentUser.CreateSubKey(runKey);
        const string host = "\"C:/Product/app/syncshark.exe\" host start";
        const string desktop = "Sync Shark Desktop";
        key.SetValue("Sync Shark", host);
        var directory = Directory.CreateTempSubdirectory();
        var palette = app.Resources.MergedDictionaries[0];
        using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
        themes.Select(mode);
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), runKey);
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Content = view, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            var toggle = view.StartupToggle;
            var click = (IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;
            var row = Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(toggle.Parent);
            var error = (TextBlock)row.Template.FindName("ErrorText", row);
            Assert.True(row.IsAncestorOf(error));
            Assert.False(toggle.IsChecked);
            click.Toggle();
            Assert.Equal("\"" + Path.Combine(AppContext.BaseDirectory, desktop + ".exe") + "\" --tray", key.GetValue(desktop));
            Assert.Equal(host, key.GetValue("Sync Shark"));
            click.Toggle();
            Assert.Null(key.GetValue(desktop));
            key.SetValue(desktop, "other.exe");
            click.Toggle();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
            Assert.False(toggle.IsChecked);
            Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.StartupEntryInUse), error.Text);
            Assert.True(error.IsVisible);
            Assert.Null(settings.ErrorMessage);
            var tabs = Assert.Single(((Grid)view.Content).Children.OfType<TabControl>());
            tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.AccountDrives)));
            window.UpdateLayout();
            Assert.False(error.IsVisible);
            tabs.SelectedItem = tabs.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, ClientText.Get(ClientKey.GeneralTab)));
            window.UpdateLayout();
            Assert.Equal("other.exe", key.GetValue(desktop));
            key.DeleteValue(desktop);
            click.Toggle();
            Assert.True(toggle.IsChecked);
            Assert.Equal(Visibility.Collapsed, error.Visibility);
            Assert.Equal(host, key.GetValue("Sync Shark"));
        }
        finally { window.Close(); Registry.CurrentUser.DeleteSubKey(runKey); directory.Delete(true); app.Resources.MergedDictionaries[0] = palette; }
    });

    private const string SyncEntry = "Sync Shark", TrayEntry = "Sync Shark Desktop";
    private const string SyncSwitch = "SyncStartupToggle", TraySwitch = "StartupToggle";

    /// <summary>The sync switch starts the host itself at sign-in, shows that it does, and takes its entry away again.</summary>
    [Fact]
    public void The_sync_switch_writes_shows_and_removes_its_entry() => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var sync = new Row(view, SyncSwitch);
        Assert.False(sync.IsOn);
        sync.Press();
        Assert.Equal(Program("Sync Shark.exe"), key.GetValue(SyncEntry)); Assert.True(sync.IsOn); Assert.Null(sync.Error);
        sync.Press();
        Assert.Null(key.GetValue(SyncEntry)); Assert.False(sync.IsOn); Assert.Null(sync.Error);
    });

    /// <summary>Turning one switch on or off changes nothing of the other.</summary>
    [Theory, InlineData(SyncSwitch, TraySwitch, TrayEntry), InlineData(TraySwitch, SyncSwitch, SyncEntry)]
    public void Each_switch_leaves_the_entry_of_the_other_alone(string pressed, string other, string otherEntry) => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var (own, kept) = (new Row(view, pressed), new Row(view, other));
        own.Press(); Assert.True(own.IsOn); Assert.Null(key.GetValue(otherEntry)); Assert.False(kept.IsOn);
        own.Press(); kept.Press();
        var command = Assert.IsType<string>(key.GetValue(otherEntry));
        own.Press(); Assert.True(own.IsOn); Assert.Equal(command, key.GetValue(otherEntry));
        own.Press(); Assert.False(own.IsOn); Assert.Equal(command, key.GetValue(otherEntry)); Assert.True(kept.IsOn);
    });

    /// <summary>The commands that older versions left start sync too: they count as on, become the command of today when turned on, and go when turned off.</summary>
    [Theory, InlineData("Sync Shark.exe", " --notify-ready"), InlineData("syncshark.exe", " host start")]
    public void An_older_sync_entry_counts_as_on_is_renewed_and_goes_when_turned_off(string program, string arguments) => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var older = Program(program) + arguments;
        var sync = new Row(view, SyncSwitch);
        // A refused press leaves the switch off, so the next one turns on over the older entry that has taken the place of the foreign one.
        key.SetValue(SyncEntry, "other.exe"); sync.Press(); Assert.NotNull(sync.Error);
        key.SetValue(SyncEntry, older); sync.Press();
        Assert.Equal(Program("Sync Shark.exe"), key.GetValue(SyncEntry)); Assert.True(sync.IsOn); Assert.Null(sync.Error);
        sync.Press();
        Assert.Null(key.GetValue(SyncEntry)); Assert.False(sync.IsOn);
    });

    /// <summary>An old tray entry without the tray argument opens the window at sign-in, so turning the switch on writes the command of today over it.</summary>
    [Fact]
    public void An_older_tray_entry_starts_in_the_tray_once_turned_on() => WithStartup(ThemeMode.Light, (key, view) =>
    {
        var tray = new Row(view, TraySwitch);
        key.SetValue(TrayEntry, "other.exe"); tray.Press(); Assert.NotNull(tray.Error);
        key.SetValue(TrayEntry, Program("Sync Shark Desktop.exe")); tray.Press();
        Assert.Equal(Program("Sync Shark Desktop.exe") + " --tray", key.GetValue(TrayEntry)); Assert.True(tray.IsOn); Assert.Null(tray.Error);
        Assert.Null(key.GetValue(SyncEntry));
    });

    /// <summary>Another program's command under the name is kept, and only the switch it stopped says so.</summary>
    [Theory, InlineData(SyncSwitch, SyncEntry, ThemeMode.Light), InlineData(TraySwitch, TrayEntry, ThemeMode.Light),
        InlineData(SyncSwitch, SyncEntry, ThemeMode.Dark), InlineData(TraySwitch, TrayEntry, ThemeMode.Dark)]
    public void A_foreign_command_is_refused_beside_its_switch(string refused, string entry, ThemeMode mode) => WithStartup(mode, (key, view) =>
    {
        key.SetValue(entry, "other.exe");
        var row = new Row(view, refused);
        row.Press();
        FolderChangesRenderTests.PictureFile(view, "Startup-refused-" + refused, mode.ToString());
        Assert.False(row.IsOn); Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.StartupEntryInUse), row.Error);
        Assert.Equal("other.exe", key.GetValue(entry));
    });

    /// <summary>A switch that failed shows nothing beside the other, and the other's success does not clear it.</summary>
    [Theory, InlineData(SyncSwitch, SyncEntry, TraySwitch), InlineData(TraySwitch, TrayEntry, SyncSwitch)]
    public void The_failure_of_one_switch_shows_nothing_beside_the_other(string failing, string entry, string other) => WithStartup(ThemeMode.Light, (key, view) =>
    {
        key.SetValue(entry, "other.exe");
        var (failed, working) = (new Row(view, failing), new Row(view, other));
        failed.Press();
        Assert.NotNull(failed.Error); Assert.Null(working.Error);
        working.Press();
        Assert.True(working.IsOn); Assert.Null(working.Error); Assert.NotNull(failed.Error);
    });

    /// <summary>Both switches of the group lie inside the page, wide and at the narrowest the window allows beside its menu.</summary>
    [Theory, InlineData(ThemeMode.Light, false), InlineData(ThemeMode.Dark, false), InlineData(ThemeMode.Light, true), InlineData(ThemeMode.Dark, true)]
    public void The_start_with_Windows_group_fits_the_page(ThemeMode mode, bool narrow) => WithStartup(mode, (_, view) =>
    {
        if (narrow)
        {
            var window = Window.GetWindow(view);
            var page = (double)view.FindResource("ShellMinWidth") - ((GridLength)view.FindResource("ExpandedRailColumn")).Value;
            window.Width = page + window.ActualWidth - view.ActualWidth; window.UpdateLayout();
        }
        var tray = new Row(view, TraySwitch);
        tray.Press(); Assert.True(tray.IsOn);
        Assert.IsType<CheckBox>(view.FindName(TraySwitch)).BringIntoView(); view.UpdateLayout();
        FolderChangesRenderTests.PictureFile(view, "Startup-" + (narrow ? "narrow" : "wide"), mode.ToString());
        foreach (var name in new[] { SyncSwitch, TraySwitch })
        {
            var toggle = Assert.IsType<CheckBox>(view.FindName(name));
            var place = toggle.TransformToAncestor(view).TransformBounds(new Rect(toggle.RenderSize));
            Assert.InRange(place.Left, 0, view.ActualWidth); Assert.InRange(place.Right, 0, view.ActualWidth);
        }
    });

    private static string Program(string file) => "\"" + Path.Combine(AppContext.BaseDirectory, file) + "\"";

    // The General tab over a registry key of its own, never the one Windows reads.
    private void WithStartup(ThemeMode mode, Action<RegistryKey, SettingsView> check) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes =>
    {
        var runKey = @"Software\" + Guid.NewGuid();
        using var key = Registry.CurrentUser.CreateSubKey(runKey);
        try
        {
            var page = new SettingsView { DataContext = new SettingsViewModel(themes, new RecordingExternalActions(), runKey) };
            ReviewRegressionTests.WithView(page, _ => check(key, page));
        }
        finally { Registry.CurrentUser.DeleteSubKey(runKey); }
    }));

    // One switch as the user sees it: its state, and the reason shown in its own row.
    private sealed class Row(SettingsView view, string name)
    {
        private readonly CheckBox toggle = Assert.IsType<CheckBox>(view.FindName(name));
        internal bool IsOn => toggle.IsChecked == true;
        internal string? Error
        {
            get
            {
                view.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); view.UpdateLayout();
                var row = Assert.IsType<Massdex.SyncShark.Desktop.Presentation.SettingRow>(toggle.Parent);
                var text = (TextBlock)row.Template.FindName("ErrorText", row);
                return text.IsVisible ? text.Text : null;
            }
        }
        internal void Press()
        {
            ((IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!).Toggle();
            view.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind); view.UpdateLayout();
        }
    }

    [Fact]
    public void Preference_failures_do_not_clear_or_replace_another_rows_error() => wpf.Run(app =>
    {
        var directory = Directory.CreateTempSubdirectory();
        var palette = app.Resources.MergedDictionaries[0];
        try
        {
            var host = new Massdex.SyncShark.Desktop.Host.Fake.ReleasedCommandHost([]) { StartupRefusal = "Save refused" };
            using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), host);
            settings.Choice.Value = ThemeMode.Dark;
            Assert.True(settings.Choice.HasError);
            Assert.False(settings.IconStyle.HasError);
            settings.IconStyle.Value = StatusIconStyle.Symbol;
            Assert.True(settings.IconStyle.HasError);
            Assert.Null(settings.ErrorMessage);
            host.StartupRefusal = null;
            settings.Choice.Value = ThemeMode.Dark;
            Assert.False(settings.Choice.HasError);
            Assert.True(settings.IconStyle.HasError);
        }
        finally { directory.Delete(true); app.Resources.MergedDictionaries[0] = palette; }
    });
}
