using System.IO;
using Massdex.SyncShark.Desktop.Tests.ViewModels.Settings;
using Massdex.SyncShark.Desktop.ViewModels.Settings;
namespace Massdex.SyncShark.Desktop.Tests.Services;
[Collection(nameof(WpfCollection))]
public sealed class ThemeServiceTests(WpfTestApp wpf)
{
    private static StatusRead Status(ThemeMode? theme = null, StatusIconStyle? icons = null, int? days = null) =>
        new(ApiResult.Success, new("host", ApiWire.Version, [], HostInfo.Ready, null, 0, new(Theme: theme, StatusIcons: icons, RecycleBinTrimDays: days)), []);

    // Give each check its own preference folder and restore the shared application's appearance.
    private void RunWithPreferences(Action<App, string> check) => wpf.Run(app =>
    {
        var directory = Directory.CreateTempSubdirectory();
        var palette = app.Resources.MergedDictionaries[0];
        var key = nameof(StatusIconStyle); var original = app.Resources[key];
        try {
            check(app, directory.FullName);
        } finally { app.Resources.MergedDictionaries[0] = palette; if (original == null) app.Resources.Remove(key); else app.Resources[key] = original; directory.Delete(true); }
    });

    /// <summary>Check legacy import, host writes, and restoring a host snapshot with stale files still present.</summary>
    [Fact]
    public void Host_choices_survive_restart_and_override_old_files() => RunWithPreferences((app, directory) =>
    {
        var path = Path.Combine(directory,"theme.txt");
        File.WriteAllText(path, nameof(ThemeMode.Amoled));
        File.WriteAllText(Path.Combine(directory,"status-icons.txt"), nameof(StatusIconStyle.Symbol));
        var host = new DriveSettingsTests.Source(); host.SetReply.SetResult(ApiResult.Success);
        using var first = new ThemeService(app,path);
        var vm = new SettingsViewModel(first, new RecordingExternalActions(), host);
        Assert.Equal(ThemeMode.System, first.Preference); Assert.Empty(host.SettingsChanges);
        vm.ApplyStatus(Status());
        Assert.Equal(ThemeMode.Amoled, first.Preference); Assert.Equal(StatusIconStyle.Symbol, app.Resources[nameof(StatusIconStyle)]);
        Assert.Equal(new HostSettings(Theme: ThemeMode.Amoled), host.SettingsChanges[0]);
        Assert.Equal(new HostSettings(StatusIcons: StatusIconStyle.Symbol), host.SettingsChanges[1]);
        vm.Choice.Value = ThemeMode.Dark;
        foreach (var style in Enum.GetValues<StatusIconStyle>()) {
            vm.IconStyle.Value = style;
            Assert.Equal(style, app.Resources[nameof(StatusIconStyle)]); Assert.Equal(ThemeMode.Dark, first.Preference);
            Assert.Equal(new HostSettings(StatusIcons: style), host.SettingsChanges.Last());
        }
        vm.BinDays.Value = 0; Assert.True(vm.BinDays.HasError);
        vm.BinDays.Value = 7; Assert.False(vm.BinDays.HasError);
        Assert.Equal(new HostSettings(RecycleBinTrimDays: 7), host.SettingsChanges.Last());
        Assert.Equal(new HostSettings(Theme: ThemeMode.Dark), host.SettingsChanges[2]);
        Assert.Equal(7, host.SettingsChanges.Count);
        vm.ApplyStatus(Status());
        Assert.Equal(7, host.SettingsChanges.Count);
        using var restarted = new ThemeService(app,path);
        var loaded = new SettingsViewModel(restarted, new RecordingExternalActions(), host);
        loaded.ApplyStatus(Status(ThemeMode.Dark, StatusIconStyle.Combined, 7));
        Assert.Equal(ThemeMode.Dark, restarted.Preference); Assert.Equal(StatusIconStyle.Combined, restarted.IconStyle);
        Assert.Equal(7, loaded.BinDays.Value); Assert.Equal(ClientText.Format(ClientKey.BinLocation, 7, RecoveryBin.Folder), loaded.BinHint);
        Assert.Equal(7, host.SettingsChanges.Count); Assert.Equal(nameof(ThemeMode.Amoled), File.ReadAllText(path));
    });

    /// <summary>Launch reads only the saved appearance, falling back without repairing an absent or invalid file.</summary>
    [Fact]
    public void Launch_reads_the_saved_appearance_before_host_status() => RunWithPreferences((app, directory) =>
    {
        var database = global::SyncShark.Core.Contracts.ResourceNames.DatabasePath(directory);
        var path = Path.Combine(Path.GetDirectoryName(database)!, global::SyncShark.Core.Contracts.ResourceNames.SettingsFile);
        void Launch(ThemeMode theme, StatusIconStyle icons) {
            using var service = new ThemeService(app, Path.Combine(directory, "theme.txt"));
            service.Start(directory);
            Assert.Equal(theme, service.Preference);
            Assert.Equal(icons, service.IconStyle);
            Assert.False(File.Exists(database));
        }
        Launch(ThemeMode.System, StatusIconStyle.Combined);
        Assert.False(File.Exists(path));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        const string saved = """{"version":1,"fixWindowsNames":false,"pairs":{},"theme":"Dark","statusIcons":"Symbol"}""";
        File.WriteAllText(path, saved);
        Launch(ThemeMode.Dark, StatusIconStyle.Symbol);
        Assert.Equal(saved, File.ReadAllText(path));
        File.WriteAllText(path, "{");
        Launch(ThemeMode.System, StatusIconStyle.Combined);
        Assert.Equal("{", File.ReadAllText(path));
    });

    [Fact]
    public void Absent_preference_files_use_the_defaults() => RunWithPreferences((app, directory) =>
    {
        var path = Path.Combine(directory,"theme.txt");
        using var themes = new ThemeService(app,path);
        Assert.Equal(ThemeMode.System, themes.Preference);
        Assert.Equal(StatusIconStyle.Combined, themes.IconStyle);
    });

    /// <summary>Another Windows contrast theme keeps the mode but changes its colours, so that dictionary is loaded again.</summary>
    [Fact]
    public void Only_high_contrast_reloads_its_colours_when_the_mode_stays() => RunWithPreferences((app, directory) =>
    {
        using var themes = new ThemeService(app, Path.Combine(directory, "theme.txt"));
        bool Reloaded(ThemeMode mode)
        {
            themes.Select(mode);
            var first = app.Resources.MergedDictionaries[0];
            themes.Select(mode);
            return !ReferenceEquals(first, app.Resources.MergedDictionaries[0]);
        }
        Assert.True(Reloaded(ThemeMode.HighContrast));
        // With Windows high contrast on, Dark is shown as high contrast too.
        var dark = Reloaded(ThemeMode.Dark);
        Assert.Equal(themes.Current == ThemeMode.HighContrast, dark);
    });

    [Fact]
    public void An_unreadable_theme_file_starts_with_defaults_and_reports_on_the_settings_row() => RunWithPreferences((app, directory) =>
    {
        var path = Path.Combine(directory,"theme.txt");
        using var held = new FileStream(path,FileMode.Create,FileAccess.ReadWrite,FileShare.None);
        using var themes = new ThemeService(app,path);
        Assert.Equal(ThemeMode.System, themes.Preference);
        var vm = new SettingsViewModel(themes, new RecordingExternalActions(), new DriveSettingsTests.Source());
        var row = vm.Choice;
        Assert.False(row.HasError);
        vm.ApplyStatus(Status());
        Assert.True(row.HasError);
        var prefix = ClientText.Format(ClientKey.PreferenceUnreadable, ClientText.Get(ClientKey.ThemeChoice), "").TrimEnd();
        Assert.StartsWith(prefix, row.ErrorMessage!);
        Assert.False(string.IsNullOrWhiteSpace(row.ErrorMessage![prefix.Length..]));
    });

    [Theory]
    [InlineData(ThemeMode.System)] [InlineData(ThemeMode.Light)] [InlineData(ThemeMode.Dark)] [InlineData(ThemeMode.Amoled)]
    public void High_contrast_overrides_every_saved_choice(ThemeMode mode)
        => Assert.Equal(ThemeMode.HighContrast,ThemeService.Resolve(mode,true,true));
    [Fact] public void System_follows_Windows_but_explicit_choices_do_not()
    {
        Assert.Equal(ThemeMode.Dark,ThemeService.Resolve(ThemeMode.System,false,true));
        Assert.Equal(ThemeMode.Light,ThemeService.Resolve(ThemeMode.System,false,false));
        Assert.Equal(ThemeMode.Amoled,ThemeService.Resolve(ThemeMode.Amoled,false,false));
    }
}
