using System.IO;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Tests.ViewModels;
using Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Connections;
using Massdex.SyncShark.Desktop.Views.Settings;
using Massdex.SyncShark.Desktop.Views.Files;
using Massdex.SyncShark.Desktop.ViewModels.Files;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    /// <summary>A rejected toggle keeps its prior value and shows an explicit action in both themes.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void Settings_save_rejected(ThemeMode mode) => wpf.Run(app => {
        var directory = Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        try {
            using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt")); themes.Select(mode);
            var source = new DriveSettingsTests.Source();
            var cause = global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed;
            source.SetReply.SetResult(new(ApiResult.Failed, Refusal:cause));
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), source);
            settings.FixWindowsNames.Value = true;
            WithView(new SettingsView { DataContext = settings }, view => {
                Assert.False(settings.FixWindowsNames.Value);
                Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(cause), settings.FixWindowsNames.ErrorMessage);
                FolderChangesRenderTests.PictureFile(view, "Settings-save", mode.ToString());
                var retry = Assert.Single(XamlSmokeTests.FindVisualChildren<Button>(view), b => b.IsVisible && Equals(b.Content, ClientText.Get(ClientKey.TryAgain)));
                source.SetReply = new(); source.SetReply.SetResult(ApiResult.Success);
                retry.Command.Execute(null);
                Assert.True(settings.FixWindowsNames.Value); Assert.False(settings.CanTryAgain); Assert.False(settings.FixWindowsNames.HasError);
                source.SetReply = new(); source.SetReply.SetResult(new(ApiResult.Unknown));
                settings.FixWindowsNames.Value = false;
                Assert.False(settings.CanTryAgain); Assert.True(settings.FixWindowsNames.Value);
            });
        } finally { app.Resources.MergedDictionaries[0] = palette; directory.Delete(true); }
    });

    /// <summary>A choice that cannot be saved keeps its value, says our words and leaves its one cause in the log.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void Settings_save_that_fails_is_logged_once(bool ours) => wpf.Run(app => {
        var directory = Directory.CreateTempSubdirectory();
        try {
            using var themes = new ThemeService(app, Path.Combine(directory.FullName, "theme.txt"));
            var (shown, logged) = FailureLog.Expected(ours);
            var host = new FailureWordingTests.BrokenHost(Host()) { Fail = method => { if (method == HostMethods.HostSetSettings) FailureLog.Fail(ours); } };
            var row = new SettingsViewModel(themes, new RecordingExternalActions(), host).BinDays;
            var kept = row.Value;
            Assert.Equal((ours ? nameof(IOException) : nameof(FormatException)) + ": " + logged, Assert.Single(FailureLog.Of(() => row.Value = kept + 1)).Text);
            Assert.Equal(shown, row.ErrorMessage);
            Assert.Equal(kept, row.Value);
        } finally { directory.Delete(true); }
    });

    /// <summary>An unreadable icon choice shows the applied marks until it is repaired.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void Unreadable_icon_choice_shows_the_applied_marks_until_repaired(ThemeMode mode) => wpf.Run(app => {
        var directory = Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        var key = nameof(StatusIconStyle); var previous = app.Resources[key];
        try {
            var path = Path.Combine(directory.FullName, "theme.txt");
            using var held = File.Open(Path.Combine(directory.FullName, "status-icons.txt"), FileMode.Create, FileAccess.Write, FileShare.None);
            using var themes = new ThemeService(app, path); themes.Select(mode);
            var source = new DriveSettingsTests.Source(); source.SetReply.SetResult(ApiResult.Success);
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), source);
            settings.ApplyStatus(new(ApiResult.Success, new("host", ApiWire.Version, [], HostInfo.Ready, null, 0, new(Theme: mode)), []));
            var page = new SettingsView { DataContext = settings };
            WithView(page, view => {
                var choice = ((StackPanel)page.FinPreview.Parent).Children.OfType<ComboBox>().Single();
                FolderChangesRenderTests.PictureFile(view, "Icon-read-failure", mode.ToString());
                Assert.True(settings.IconStyle.HasError); Assert.Equal(themes.IconStyle, choice.SelectedValue);
                held.Dispose(); choice.SelectedValue = StatusIconStyle.Symbol;
                Assert.False(settings.IconStyle.HasError); Assert.Equal(StatusIconStyle.Symbol, themes.IconStyle);
                Assert.Equal(themes.IconStyle, settings.IconStyle.Value);
            });
        } finally { app.Resources.MergedDictionaries[0] = palette; if(previous == null) app.Resources.Remove(key); else app.Resources[key] = previous; directory.Delete(true); }
    });

    /// <summary>An account reload fault is explained, and the rows stay until a retry.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void Account_reload_explains_a_fault_and_keeps_rows_until_retry(ThemeMode mode) => wpf.Run(mode.ToString(), app => {
        var host = new DriveSettingsTests.Source(); host.Facts["a"] = new("a", "First account");
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        accounts.LoadAccounts().GetAwaiter().GetResult(); var rows = accounts.Rows;
        host.Hold = new(); host.Hold.SetException(new InvalidOperationException("Account list unavailable"));
        accounts.LoadAccounts().GetAwaiter().GetResult();
        void Picture(UserControl page, string name) => WithView(page, view => {
            Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), text => text.IsVisible && text.Text == FailureLog.Shown);
            FolderChangesRenderTests.PictureFile(view, name, mode.ToString());
        });
        Picture(new ConnectionsView { DataContext = accounts }, "Account-read-failure");
        var files = new FilesViewModel(host, accounts, new RecordingExternalActions(), () => {}, () => {});
        files.SetVisible(true);
        try { Picture(new FilesView { DataContext = files }, "All-accounts-read-failure"); }
        finally { files.SetVisible(false); }
        Assert.Equal(FailureLog.Shown, accounts.ReadFailure); Assert.Same(rows, accounts.Rows); Assert.False(accounts.Reading);
        host.Facts.Clear(); accounts.RefreshAccount.Execute(null);
        Assert.Null(accounts.ReadFailure); Assert.Empty(accounts.Rows); Assert.Equal(3, host.AccountReads.Count);
    });
}
