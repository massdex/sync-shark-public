using System.IO;
using System.Windows.Controls;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;
using Massdex.SyncShark.Desktop.ViewModels.Connections;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Connections;
using Massdex.SyncShark.Desktop.Views.Settings;
using Massdex.SyncShark.Desktop.Views.Files;
using Massdex.SyncShark.Desktop.ViewModels.Files;
using ThemeMode = Massdex.SyncShark.Desktop.Services.ThemeMode;

namespace Massdex.SyncShark.Desktop.Tests.Views;

public sealed partial class ReviewRegressionTests
{
    /// <summary>An unreadable icon choice shows the applied marks until it is repaired.</summary>
    [Theory, InlineData(ThemeMode.Light), InlineData(ThemeMode.Dark)]
    public void Unreadable_icon_choice_shows_the_applied_marks_until_repaired(ThemeMode mode) => wpf.Run(app => {
        var directory = Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        var key = nameof(StatusIconStyle); var previous = app.Resources[key];
        try {
            var path = Path.Combine(directory.FullName, "theme.txt");
            using var held = File.Open(PreferencePaths.Beside(path).IconStyle, FileMode.Create, FileAccess.Write, FileShare.None);
            using var themes = new ThemeService(app, path); themes.Select(mode);
            var settings = new SettingsViewModel(themes, new RecordingExternalActions()); var page = new SettingsView { DataContext = settings };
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
    public void Account_reload_explains_a_fault_and_keeps_rows_until_retry(ThemeMode mode) => wpf.Run(app => {
        var host = new DriveSettingsTests.Source(); host.Facts["a"] = new("a", "First account");
        var accounts = new ConnectionsViewModel(host, new RecordingExternalActions());
        accounts.LoadAccounts().GetAwaiter().GetResult(); var rows = accounts.Rows;
        host.Hold = new(); host.Hold.SetException(new InvalidOperationException("Account list unavailable"));
        var palettes = app.Resources.MergedDictionaries; var previous = palettes[0];
        try {
            palettes[0] = new() { Source = new Uri($"/{typeof(ConnectionsView).Assembly.GetName().Name};component/Themes/{mode}Theme.xaml", UriKind.Relative) };
            accounts.LoadAccounts().GetAwaiter().GetResult();
            void Picture(UserControl page, string name) => WithView(page, view => {
                Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), text => text.IsVisible && text.Text == "Account list unavailable");
                FolderChangesRenderTests.PictureFile(view, name, mode.ToString());
            });
            Picture(new ConnectionsView { DataContext = accounts }, "Account-read-failure");
            var files = new FilesViewModel(host, accounts, new RecordingExternalActions(), () => {}, () => {});
            files.SetVisible(true);
            try { Picture(new FilesView { DataContext = files }, "All-accounts-read-failure"); }
            finally { files.SetVisible(false); }
            Assert.Equal("Account list unavailable", accounts.ReadFailure); Assert.Same(rows, accounts.Rows); Assert.False(accounts.Reading);
            host.Facts.Clear(); accounts.RefreshAccount.Execute(null);
            Assert.Null(accounts.ReadFailure); Assert.Empty(accounts.Rows); Assert.Equal(3, host.AccountReads.Count);
        } finally { palettes[0] = previous; }
    });
}
