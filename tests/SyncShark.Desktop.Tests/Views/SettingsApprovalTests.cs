using System.IO;
using Massdex.SyncShark.Desktop.Tests.Layout;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
using Massdex.SyncShark.Desktop.Views.Settings;
using SyncShark.Cli.Shared;

namespace Massdex.SyncShark.Desktop.Tests.Views;

/// <summary>The Settings row of the administrator approval, against a stand-in for the installed setup module.</summary>
[Collection(nameof(WpfCollection))]
public sealed class SettingsApprovalTests(WpfTestApp wpf)
{
    // Notes each call and answers as the installed module does; it never asks Windows for anything.
    private static AdministratorApproval Module(DirectoryInfo folder, string answer)
    {
        File.WriteAllText(Path.Combine(folder.FullName, AdministratorApproval.Module),
            $"function {AdministratorApproval.Function}([switch]$Request) {{ Add-Content \"$PSScriptRoot/calls\" $Request; {answer} }}");
        return new(folder.FullName);
    }

    private static string[] Calls(DirectoryInfo folder) => File.ReadAllLines(Path.Combine(folder.FullName, "calls"));

    // The outcomes one action leaves in the app log.
    private static async Task<string[]> Logged(Func<Task> action)
    {
        using var log = new FailureLog();
        await action();
        return [.. log.Lines().Select(line => line.Split('\t')[5])];
    }

    /// <summary>Looking never asks and logs nothing; a refusal keeps the option, a granted approval removes it, and a failure is said on the row. Each click leaves its one result in the log.</summary>
    [Fact]
    public async Task Only_a_click_asks_and_the_option_stays_while_something_is_missing()
    {
        // An apostrophe and a space in the folder must not end the command.
        var folder = Directory.CreateTempSubdirectory("user's folder ");
        try
        {
            var missing = new ApprovalOption(Module(folder, "$true"));
            Assert.Empty(await Logged(() => missing.Action.ExecuteAsync()));
            Assert.True(missing.Missing); Assert.Equal(["False"], Calls(folder));
            Assert.Equal([ApiResult.Missing], await Logged(() => missing.Action.ExecuteAsync("again")));
            Assert.True(missing.Missing); Assert.False(missing.HasError); Assert.Equal(["False", "True"], Calls(folder));
            Module(folder, "throw 'internal cause'");
            Assert.Equal([nameof(InvalidOperationException)], await Logged(() => missing.Action.ExecuteAsync("again")));
            Assert.True(missing.Missing);
            Assert.Equal(global::SyncShark.Core.Contracts.Text.Get(global::SyncShark.Core.Contracts.TextKey.RequestFailed), missing.ErrorMessage);
            Module(folder, "-not $Request");
            Assert.Equal([ApiResult.Ok], await Logged(() => missing.Action.ExecuteAsync("again")));
            Assert.False(missing.Missing); Assert.False(missing.HasError);
        }
        finally { folder.Delete(true); }
    }

    /// <summary>The names the Desktop calls are those of the module setup installs.</summary>
    [Fact]
    public void The_installed_module_has_the_called_function()
    {
        var repository = Path.Combine(SourceTextFenceTests.DesktopSource(), "..", "..");
        Assert.Contains($"\"tools/{AdministratorApproval.Module}\"", File.ReadAllText(Path.Combine(repository, "core", "SyncShark.Cli", "Shared", "InstallerNames.cs")));
        Assert.Contains($"Export-ModuleMember -Function {AdministratorApproval.Function},", File.ReadAllText(Path.Combine(repository, "Installer", AdministratorApproval.Module)));
    }

    /// <summary>General shows the row only while something is missing or the first look failed, then with the failure on it, and its button asks again.</summary>
    [Theory, InlineData(ThemeMode.Light, false), InlineData(ThemeMode.Dark, false), InlineData(ThemeMode.Light, true)]
    public void General_shows_the_row_only_while_something_is_missing_or_unknown(ThemeMode mode, bool fails) => wpf.Run(app =>
    {
        var folder = Directory.CreateTempSubdirectory(); var palette = app.Resources.MergedDictionaries[0];
        try
        {
            using var themes = new ThemeService(app, Path.Combine(folder.FullName, "theme.txt")); themes.Select(mode);
            var settings = new SettingsViewModel(themes, new RecordingExternalActions(), "SyncShark", approval: Module(folder, fails ? "if (-not $Request) { throw 'internal cause' }; $false" : "-not $Request"));
            var view = new SettingsView { DataContext = settings };
            var window = new Window { Content = view, Width = 900, Height = 900, ShowActivated = false, ShowInTaskbar = false };
            Button[] Offered() { window.UpdateLayout(); return XamlSmokeTests.FindVisualChildren<Button>(view).Where(button => button.IsVisible && button.Command == settings.Approval.Action).ToArray(); }
            // The first turn lets the pending Loaded event start the look. The module has the time it needs, as in the test above:
            // a slow machine starts Windows PowerShell late, and the folder cannot go while it runs there.
            void Wait()
            {
                do view.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                while (settings.Approval.Action.IsExecuting);
            }
            try
            {
                window.Show(); window.UpdateLayout();
                Assert.Empty(Offered());
                if (!fails) FolderChangesRenderTests.PictureFile(view, "Settings-approval-none", mode.ToString());
                Wait();
                var button = Assert.Single(Offered());
                Assert.Equal(ClientText.Get(ClientKey.TryAgain), button.Content);
                Assert.Equal(!fails, settings.Approval.Missing);
                if (fails) Assert.Contains(XamlSmokeTests.FindVisualChildren<TextBlock>(view), text => text.IsVisible && text.Text == FailureLog.Shown);
                else FolderChangesRenderTests.PictureFile(view, "Settings-approval-missing", mode.ToString());
                button.Command.Execute(button.CommandParameter); Wait();
                Assert.Empty(Offered()); Assert.Equal(["False", "True"], Calls(folder));
            }
            finally { window.Close(); }
        }
        finally { app.Resources.MergedDictionaries[0] = palette; folder.Delete(true); }
    });
}
