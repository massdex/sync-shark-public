using System.Reflection;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes the Desktop theme preference without changing host settings.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    /// <summary>Connect the preference editors to their saved values.</summary>
    public SettingsViewModel(ThemeService themes, Host.IStructuredHost? host = null) : this(themes, WpfExternalActions.RunKey, host) { }

    internal SettingsViewModel(ThemeService themes, string runKey, Host.IStructuredHost? host = null)
    {
        // The host holds it in memory: saved only once the host has taken it, so Settings shows what the host does; each connect resends it.
        // shortcut: if the host applies the value but its reply is lost, Settings keeps the old value and the host the new one until the next toggle or host restart; route Settings through the connect send if that race shows up in normal use.
        FixWindowsNames = new(() => themes.FixWindowsNames, async value => {
            if (host != null && await host.Call("host.setSettings", new HostSettings(value)) is { } reply && !reply.IsOk()) throw new InvalidOperationException(HostOutcomeText.Display(reply));
            themes.SelectFixWindowsNames(value);
        });
        StartWithWindows = new(() => WpfExternalActions.StartsWithWindows(runKey), value => WpfExternalActions.SetStartWithWindows(value, runKey));
        IconStyle = new(() => themes.IconStyle, themes.SelectIcons);
        Choice = new(() => themes.Preference, themes.Select);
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
