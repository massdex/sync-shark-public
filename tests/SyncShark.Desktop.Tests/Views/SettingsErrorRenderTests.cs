using System.IO;
using System.Windows.Input;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Presentation;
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
    public void Settings_save_rejected(ThemeMode mode) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes => {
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
    }));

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

    // Apply each write when released, not when requested: a parallel older write could win.
    private sealed class DeviceNameHost() : ForwardingHost(new ReleasedCommandHost([]))
    {
        internal readonly List<string> Sent = [];
        internal TaskCompletionSource<ApiResult> Reply = new();
        internal string? Saved;

        public override async Task<ApiResult> Call<T>(string method, T input, CancellationToken ct = default)
        {
            if (method != HostMethods.HostSetSettings || input is not HostSettings { DeviceName: { } name })
                return await Host.Call(method, input, ct);
            Sent.Add(name);
            var result = await Reply.Task;
            if (result.IsOk()) Saved = name;
            return result;
        }
    }

    /// <summary>The row shows the system's name until the device is renamed, and a name that was not saved stays in the box with its reason.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void Device_name_is_shown_saved_and_kept_when_it_is_refused(ThemeMode mode) => wpf.Run(app => XamlSmokeTests.WithThemes(app, mode, themes => {
        var source = new DeviceNameHost();
        var settings = new SettingsViewModel(themes, new RecordingExternalActions(), source);
        void Status(string name, string? chosen = null) => settings.ApplyStatus(new(ApiResult.Success,
            new("host", ApiWire.Version, [], HostInfo.Ready, null, 0, new(Theme: mode, DeviceName: chosen), name), []));
        Status("SYSTEM-1");
        static SettingRow NameRow(UserControl view) => Assert.Single(FindVisualChildren<SettingRow>(view), r => r.Title == ClientText.Get(ClientKey.DeviceName));
        WithView(new SettingsView { DataContext = settings }, view => {
            var row = NameRow(view);
            var box = Assert.IsType<TextBox>(row.Content); var error = (TextBlock)row.Template.FindName("ErrorText", row);
            var scope = FocusManager.GetFocusScope(box);
            var other = ((SettingsView)view).StartupToggle;
            TaskCompletionSource<ApiResult> Type(string text, string? status = null) {
                source.Reply = new();
                FocusManager.SetFocusedElement(scope, box);
                Assert.True(box.IsFocused);
                var sent = source.Sent.Count;
                box.Text = text;
                if (status != null) Status(status, status);
                Assert.Equal(text, box.Text);
                Assert.Equal(sent, source.Sent.Count);
                FocusManager.SetFocusedElement(scope, other);
                Assert.True(other.IsFocused);
                return source.Reply;
            }
            void Shows(string name, string? reason, string picture) {
                view.UpdateLayout(); row.BringIntoView(); view.UpdateLayout();
                FolderChangesRenderTests.PictureFile(view, "Device-name-" + picture, mode.ToString());
                Assert.Equal(name, box.Text); Assert.Equal(reason != null, error.IsVisible);
                if (reason != null) Assert.Equal(reason, error.Text);
            }
            Shows("SYSTEM-1", null, "system");

            // An empty name is refused by the host; the saved name typed again needs no save.
            var required = global::SyncShark.Core.Contracts.TextKey.DeviceNameRequired;
            Type("").SetResult(new(ApiResult.Invalid, Refusal: required));
            Shows("", global::SyncShark.Core.Contracts.Text.Get(required), "empty");
            Type("SYSTEM-1"); Shows("SYSTEM-1", null, "restored"); Assert.Equal(new[] { "" }, source.Sent);

            // A failed save keeps the typed name, also when a status arrives, and the same name can be saved again.
            var cause = global::SyncShark.Core.Contracts.TextKey.SettingsSaveFailed;
            Type("Desk").SetResult(new(ApiResult.Failed, Refusal: cause)); Status("SYSTEM-2");
            Shows("Desk", global::SyncShark.Core.Contracts.Text.Get(cause), "failed");
            Type("Desk").SetResult(ApiResult.Success); Shows("Desk", null, "saved");
            Status("Desk", "Desk"); Status("Laptop", "Laptop"); Shows("Laptop", null, "renamed-elsewhere");

            // A name typed while the last one is being saved is saved too, also when it is the saved name again.
            var first = Type("One"); var second = Type("Two", "External");
            Assert.Equal("One", source.Sent.Last());
            first.SetResult(new(ApiResult.Failed, Refusal: cause)); Shows("Two", null, "newer");
            second.SetResult(ApiResult.Success); Shows("Two", null, "newer-saved");
            first = Type("Three"); Type("Intermediate"); second = Type("Two");
            second.SetResult(ApiResult.Success);
            Assert.Equal("Three", source.Sent.Last());
            first.SetResult(ApiResult.Success); Shows("Two", null, "back");
            Assert.Equal("Two", source.Saved);
            Assert.Equal(new[] { "", "Desk", "Desk", "One", "Two", "Three", "Two" }, source.Sent);

            // A thrown failure is logged, but cannot label or submit text still being typed.
            first = Type("Four");
            FocusManager.SetFocusedElement(scope, box);
            box.Text = "Five";
            Assert.Single(FailureLog.Of(() => first.SetException(new IOException(FailureLog.Own))));
            Assert.Equal("Four", source.Sent.Last());
            Shows("Five", null, "editing");
            source.Reply = new();
            FocusManager.SetFocusedElement(scope, other);
            source.Reply.SetResult(ApiResult.Success);
            Assert.Equal("Five", source.Saved);
            Assert.Equal("Five", source.Sent.Last());
        });
        WithView(new SettingsView { DataContext = settings }, view => {
            Assert.Equal("Five", Assert.IsType<TextBox>(NameRow(view).Content).Text);
        });
    }));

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
