using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Dialogs;
using Massdex.SyncShark.Desktop.Views.Settings;
using SyncShark.Core.Contracts;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Backup row saves where the user chose, lists before it restores, and asks once for each missing folder.</summary>
[Collection(nameof(WpfCollection))]
public sealed class SettingsBackupTests(WpfTestApp wpf)
{
    private const string Chosen = @"C:\Copies\settings.json", Folder = @"C:\Chosen";

    /// <summary>The restore list tells which account and places each entry belongs to.</summary>
    [Fact]
    public void A_listed_drive_and_pair_name_their_account_and_places()
    {
        Assert.Equal("Account A X: Drive title", ClientText.BackupLine("Account A", new DrivePreference('X', "Drive title")));
        Assert.Equal(@"A: C:\A <-> Account A /A", ClientText.BackupLine("Account A", new PairDef("a", "A", @"C:\A", "/A", "dropbox", "account", new([], []), null, null)));
    }

    // Two pairs share a name, so only the whole line tells them apart.
    private static readonly RestoreRow[] Listed = [new(ApiResult.Ok, "Theme: Dark"), new(ApiResult.Ok, @"A: C:\A <-> Account A /A", "a"),
        new(ApiResult.Ok, @"Same: D:\One <-> Account A /One", "b"), new(ApiResult.Ok, @"Same: D:\Two <-> Account B /Two", "c")];

    // A list that can change, as the one read from a reply can.
    private static readonly RestoreList Copy = new(Listed, new(Theme: ThemeMode.Dark), new List<PairDef> { TestHost.Pair("a", "A", @"C:\A", "/A", "account").Definition,
        TestHost.Pair("b", "Same", @"D:\One", "/One", "account").Definition, TestHost.Pair("c", "Same", @"D:\Two", "/Two", "other").Definition });

    // Finds two of three folders missing; the dialog has a folder for the first only.
    private sealed class Source(RecordingDialogService dialogs) : IStructuredHost
    {
        internal readonly List<BackupRestore> Restores = [];
        /// <summary>The pairs of each confirmed list, as they were when it was sent.</summary>
        internal readonly List<string> Confirmed = [];
        internal readonly List<BackupSave> Saves = [];
        internal ApiResult? Refusal, Answer;
        internal Task Held = Task.CompletedTask;
        internal int Calls;
        public string? UnavailableReason => null;
        public event Action? Changed { add { } remove { } }
        public IReadOnlyCollection<PairInfo> Pairs => [];
        public async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default) { Calls++; await Held; return Refusal ?? Reply(method, input); }
        private ApiResult Reply(string method, object? input)
        {
            if (input is BackupSave save && method == HostMethods.For<BackupSave>()) { Saves.Add(save); return new(ApiResult.Ok, save.Path); }
            if (input is not BackupRestore restore || method != HostMethods.For<BackupRestore>()) return new(ApiResult.Unsupported);
            Restores.Add(restore);
            if (restore.Preview) return new(ApiResult.Ok, Copy);
            Confirmed.Add(string.Join("; ", restore.Listed!.Pairs.Select(pair => $"{pair.Id} {pair.LocalRoot} {pair.RemoteRoot} {pair.ConnectionId}")));
            if (restore.Pair is { } id) { dialogs.FolderToPick = null; return Answer ?? new(ApiResult.Ok, new Page<RestoreRow>([new(ApiResult.Ok, "Same: Pair added", id, "Same")], null)); }
            return new(ApiResult.Partial, new Page<RestoreRow>([new(ApiResult.Conflict, "A: Already paired", "a", "A"),
                new(ApiResult.Missing, "Same: missing", "b", "Same"), new(ApiResult.Missing, "Same: missing", "c", "Same")], null));
        }
    }

    private void WithSettings(ThemeMode mode, Action<SettingsViewModel, Source, RecordingDialogService> check) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes =>
    {
        var dialogs = new RecordingDialogService(); var host = new Source(dialogs);
        check(new SettingsViewModel(themes, new RecordingExternalActions(), host, dialogs: dialogs), host, dialogs);
    }));

    /// <summary>Settings keeps its questions while it is in front, so a restore's folder chooser opens there also while another device is picked; over a page that shows that device it stays closed, and its row says what a skipped folder says.</summary>
    [Theory, InlineData(false, true), InlineData(true, false)]
    public void A_folder_is_asked_for_on_Settings_and_never_over_another_devices_page(bool leaves, bool asks) => wpf.Run(app => XamlSmokeTests.WithThemes(app, ThemeMode.Light, themes =>
    {
        var dialogs = new RecordingDialogService { FileToPick = Chosen, FolderToPick = Folder };
        var host = new DeviceHost();
        var restored = new List<(string? Pair, string? Local)>();
        using var shell = new ShellViewModel(TestHost.CreateHost(), new SynchronousDispatcher(), dialogs, new RecordingExternalActions(), host, themes);
        shell.LoadAsync().GetAwaiter().GetResult();
        void Go(object page) => shell.SelectedNavigation = shell.Navigation.Single(n => n.ViewModel == page);
        host.Answer = (method, input) => {
            if (input is not BackupRestore restore) return null;
            if (method != HostMethods.For<BackupRestore>()) return new(ApiResult.Unsupported);
            if (restore.Preview) return new(ApiResult.Ok, Copy);
            if (restore.Pair is { } id) {
                restored.Add((id, restore.Local));
                return new(ApiResult.Ok, new Page<RestoreRow>([new(ApiResult.Ok, "Same: Pair added", id, "Same")], null));
            }
            if (leaves) Go(shell.Navigation[0].ViewModel); // The user leaves while the answer is on its way.
            return new(ApiResult.Partial, new Page<RestoreRow>([new(ApiResult.Missing, "Same: missing", "b", "Same")], null));
        };
        shell.Runs.Devices.IsOpen = true;
        shell.Runs.Devices.Selected = (DeviceHost.Account, DeviceHost.LaptopId);
        Go(shell.Settings!);
        shell.Settings!.Backup.Restore.Execute(null);
        Assert.True(shell.Runs.Devices.Away);
        Assert.Single(dialogs.Confirmations);
        Assert.Equal(asks ? [Listed[2].Text] : [], dialogs.FolderTitles);
        Assert.Equal(asks ? [("b", Folder)] : [], restored);
        Assert.Equal(asks ? "Same: Pair added" : "Same: Skipped", shell.Settings.Backup.Result);
    }));

    /// <summary>The chosen folder gets the settings file, and the row says where.</summary>
    [Fact]
    public void Save_uses_the_chosen_folder_and_shows_the_written_path_or_the_failure() => WithSettings(ThemeMode.Light, (settings, host, dialogs) =>
    {
        settings.Backup.Save.Execute(null);
        Assert.Empty(host.Saves); Assert.Null(settings.Backup.Result);
        dialogs.FolderToPick = Folder; settings.Backup.Save.Execute(null);
        Assert.Equal(Path.Combine(Folder, "settings.json"), Assert.Single(host.Saves).Path);
        Assert.Equal("Backup saved to " + host.Saves[0].Path, settings.Backup.Result); Assert.Null(settings.Backup.ErrorMessage);
        host.Refusal = new(ApiResult.Failed, Reason: "Disk full"); settings.Backup.Save.Execute(null);
        Assert.Null(settings.Backup.Result); Assert.Equal("Disk full", settings.Backup.ErrorMessage);
    });

    /// <summary>While a save or a restore runs the other cannot start; its button comes back when the running one ends, also after a failure.</summary>
    [Theory, InlineData(false, false), InlineData(false, true), InlineData(true, false), InlineData(true, true)]
    public async Task Only_one_save_or_restore_runs_at_a_time(bool restoring, bool fails)
    {
        var dialogs = new RecordingDialogService { FolderToPick = Folder, FileToPick = Chosen }; var held = new TaskCompletionSource();
        var host = new Source(dialogs) { Held = held.Task, Refusal = fails ? new(ApiResult.Failed, Reason: "Disk full") : null };
        var backup = new SettingsCopy(host, dialogs);
        var (running, other) = restoring ? (backup.Restore, backup.Save) : (backup.Save, backup.Restore);
        bool? offered = null; other.CanExecuteChanged += (_, _) => offered = other.CanExecute(null);
        var run = running.ExecuteAsync();
        Assert.False(offered);
        await other.ExecuteAsync();
        Assert.Equal(1, host.Calls);
        held.SetResult(); await run;
        Assert.True(offered);
        Assert.Equal(fails ? "Disk full" : null, backup.ErrorMessage);
    }

    /// <summary>Nothing is restored before the list is confirmed.</summary>
    [Fact]
    public void Cancelling_the_file_or_the_list_restores_nothing() => WithSettings(ThemeMode.Light, (settings, host, dialogs) =>
    {
        settings.Backup.Restore.Execute(null); Assert.Empty(host.Restores);
        (dialogs.FileToPick, dialogs.ConfirmResult) = (Chosen, false); settings.Backup.Restore.Execute(null);
        Assert.Equal(new BackupRestore(Chosen, Preview: true), Assert.Single(host.Restores));
        var asked = Assert.Single(dialogs.Confirmations);
        Assert.Equal(("Restore", string.Join(Environment.NewLine, Listed.Select(row => row.Text)), "Restore", "Cancel"), (asked.Title, asked.Message, asked.ConfirmText, asked.CancelText)); Assert.Null(settings.Backup.Result);
    });

    /// <summary>What was listed is sent back and the file is not named again, each folder is asked for by its pair's own line, and an answer that fails is that pair's result only.</summary>
    [Fact]
    public void Each_missing_folder_is_asked_for_and_a_cancelled_one_is_skipped() => WithSettings(ThemeMode.Light, (settings, host, dialogs) =>
    {
        (dialogs.FileToPick, dialogs.FolderToPick) = (Chosen, Folder); settings.Backup.Restore.Execute(null);
        Assert.Equal(new BackupRestore[] { new(Chosen, Preview: true), new(Listed: Copy), new(Listed: Copy, Pair: "b", Local: Folder) }, host.Restores);
        Assert.Equal(Enumerable.Repeat(@"a C:\A /A account; b D:\One /One account; c D:\Two /Two other", 2), host.Confirmed);
        Assert.Equal(string.Join(Environment.NewLine, "A: Already paired", "Same: Pair added", "Same: Skipped"), settings.Backup.Result); Assert.Null(settings.Backup.ErrorMessage);
        Assert.Equal(new[] { Listed[2].Text, Listed[3].Text }, dialogs.FolderTitles);
        dialogs.FolderToPick = Folder; host.Answer = new(ApiResult.Stale, Reason: "Changed"); settings.Backup.Restore.Execute(null);
        Assert.Equal(string.Join(Environment.NewLine, "A: Already paired", "Same: Changed", "Same: Skipped"), settings.Backup.Result); Assert.Null(settings.Backup.ErrorMessage);
        host.Refusal = new(ApiResult.Refused, Reason: "Damaged"); settings.Backup.Restore.Execute(null);
        Assert.Null(settings.Backup.Result); Assert.Equal("Damaged", settings.Backup.ErrorMessage);
    });

    /// <summary>Renders the row after a save, after a restore and after a failure; no other row's hint is announced.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void The_backup_row_shows_its_buttons_and_every_outcome(ThemeMode mode) => WithSettings(mode, (settings, host, dialogs) =>
    {
        var view = new SettingsView { DataContext = settings };
        var window = new Window { Content = view, Width = 900, Height = 900, ShowActivated = false, ShowInTaskbar = false };
        void Shows(string name, string text)
        {
            window.UpdateLayout();
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), block => block.IsVisible && block.Text == text);
            FolderChangesRenderTests.PictureFile(view, name, mode.ToString());
        }
        try
        {
            window.Show(); window.UpdateLayout();
            var buttons = XamlSmokeTests.FindVisualChildren<Button>(view).Where(b => b.Command == settings.Backup.Save || b.Command == settings.Backup.Restore).ToArray();
            Assert.Equal(["Save Backup", "Restore"], buttons.Select(b => (string)b.Content)); Assert.All(buttons, b => Assert.True(b.IsVisible && b.IsEnabled));
            FolderChangesRenderTests.PictureFile(view, "Settings-backup", mode.ToString());
            var announced = Assert.Single(XamlSmokeTests.FindVisualChildren<TextBlock>(view), block => block.Name == "HintText" && AutomationProperties.GetLiveSetting(block) == AutomationLiveSetting.Polite);
            dialogs.FolderToPick = Folder; settings.Backup.Save.Execute(null); Shows("Settings-backup-saved", settings.Backup.Result!); Assert.Equal(settings.Backup.Result, announced.Text);
            dialogs.FileToPick = Chosen; settings.Backup.Restore.Execute(null); Shows("Settings-backup-restored", settings.Backup.Result!);
            host.Refusal = new(ApiResult.Refused, Reason: "Damaged"); settings.Backup.Restore.Execute(null); Shows("Settings-backup-failed", "Damaged");
        }
        finally { window.Close(); }
    });

    /// <summary>A long list scrolls while the buttons stay on the screen; a short message needs no scrolling.</summary>
    [Theory, InlineData(ThemeMode.Light, 100), InlineData(ThemeMode.Dark, 100), InlineData(ThemeMode.Light, 1), InlineData(ThemeMode.Dark, 1)]
    public void A_long_confirmation_keeps_its_buttons_on_screen(ThemeMode mode, int lines) => WithSettings(mode, (_, _, _) =>
    {
        var message = string.Join(Environment.NewLine, Enumerable.Range(1, lines).Select(i => $@"Pair {i}: C:\Pairs\{i} <-> Account A /Pairs/{i}"));
        var window = new ConfirmWindow(new("Restore", message, "Restore", "Cancel", false)) { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            var content = (FrameworkElement)window.Content; var button = window.Footer.ConfirmButton;
            Assert.True(window.ActualHeight <= SystemParameters.WorkArea.Height);
            Assert.True(button.ActualHeight > 0 && button.TranslatePoint(new(0, button.ActualHeight), content).Y <= content.ActualHeight);
            Assert.Equal(lines > 1, Assert.Single(XamlSmokeTests.FindVisualChildren<ScrollViewer>(window)).ScrollableHeight > 0);
            FolderChangesRenderTests.PictureFile(content, "Confirm-restore-" + lines, mode.ToString());
        }
        finally { window.Close(); }
    });
}
