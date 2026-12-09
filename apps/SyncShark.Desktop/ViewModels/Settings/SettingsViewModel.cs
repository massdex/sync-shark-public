using System.Reflection;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes the Desktop theme preference without changing host settings.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    /// <summary>Connect the preference editors to their saved values.</summary>
    public SettingsViewModel(ThemeService themes, Func<Task<StatusRead>>? readStatus = null) : this(themes, WpfExternalActions.RunKey, readStatus) { }

    internal SettingsViewModel(ThemeService themes, string runKey, Func<Task<StatusRead>>? readStatus = null)
    {
        // The saved value is the one truth; the status read is its one sender to the host, which it resends until each host instance takes it.
        // A refusal stays on the row: the value is saved but the host is not using it yet.
        FixWindowsNames = new(() => themes.FixWindowsNames, async value => {
            themes.SelectFixWindowsNames(value);
            if (readStatus != null && (await readStatus()).SettingsRefused is {} refused) throw new InvalidOperationException(HostOutcomeText.Display(refused));
        });
        StartWithWindows = new(() => WpfExternalActions.StartsWithWindows(runKey), value => WpfExternalActions.SetStartWithWindows(value, runKey));
        IconStyle = new(() => themes.ReadIconStyle(), themes.SelectIcons);
        Choice = new(() => themes.ReadPreference(), themes.Select);
        OpenInstalledApps = Command<string>(link => { WpfExternalActions.OpenLink(link); ClearError(); });
    }
    /// <summary>The version and source revision stamped into this running Desktop build.</summary>
    public string? Version { get; } = typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    /// <summary>Opens the Windows installed-apps page, without initiating uninstall.</summary>
    public AsyncRelayCommand OpenInstalledApps { get; }
    /// <summary>The supported persistent theme selections, excluding system-enforced high contrast.</summary>
    public IReadOnlyList<ThemeMode> Choices => ThemeService.Choices;
    /// <summary>Labels for each supported activity mark style.</summary>
    public IReadOnlyDictionary<StatusIconStyle,string> IconStyles { get; } = Enum.GetValues<StatusIconStyle>().ToDictionary(s => s, s => Text.DesktopText.Get(s.ToString()));
    /// <summary>Start the Desktop in the tray at Windows sign-in.</summary>
    public SettingPreference<bool> StartWithWindows { get; }
    /// <summary>The saved style of activity marks.</summary>
    public SettingPreference<StatusIconStyle> IconStyle { get; }
    /// <summary>Rename names Windows cannot use in Dropbox automatically, for pairs set to As in Settings.</summary>
    public SettingPreference<bool> FixWindowsNames { get; }
    /// <summary>The saved theme choice edited by the Settings page.</summary>
    public SettingPreference<ThemeMode> Choice { get; }
}
