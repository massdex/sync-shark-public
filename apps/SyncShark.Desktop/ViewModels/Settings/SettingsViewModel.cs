using System.Reflection;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes the Desktop theme preference without changing host settings.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ThemeService themes;
    private readonly AsyncRelayCommand select, selectIcons, selectDensity, selectPresentation, setStartup;
    /// <summary>Connect the preference editor to the shared command boundary.</summary>
    public SettingsViewModel(ThemeService themes)
    {
        this.themes = themes;
        selectPresentation = Command<ActivityPresentation>(value => { themes.SelectPresentation(value); ClearError(); });
        setStartup = Command<bool>(value => { WpfExternalActions.SetStartWithWindows(value); ClearError(); });
        OpenInstalledApps = Command<string>(WpfExternalActions.OpenLink);
        selectDensity = Command<ActivityDensity>(value => { themes.SelectDensity(value); ClearError(); });
        selectIcons = Command<StatusIconStyle>(style => { themes.SelectIcons(style); ClearError(); });
        select = Command<ThemeMode>(mode => { themes.Select(mode); ClearError(); });
    }
    /// <summary>The version and source revision stamped into this running Desktop build.</summary>
    public string? Version { get; } = typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
    /// <summary>Opens the Windows installed-apps page, without initiating uninstall.</summary>
    public AsyncRelayCommand OpenInstalledApps { get; }
    /// <summary>The supported persistent theme selections, excluding system-enforced high contrast.</summary>
    public IReadOnlyList<ThemeMode> Choices => ThemeService.Choices;
    /// <summary>Labels for each supported activity mark style.</summary>
    public IReadOnlyDictionary<StatusIconStyle,string> IconStyles { get; } = Enum.GetValues<StatusIconStyle>().ToDictionary(s => s, s => Text.DesktopText.Get(s.ToString()));
    /// <summary>Whether activity uses compact rather than roomy rows.</summary>
    public bool CompactActivity { get => themes.Density == ActivityDensity.Compact; set { if (value != CompactActivity) selectDensity.Execute(value ? ActivityDensity.Compact : ActivityDensity.Roomy); OnPropertyChanged(); } }
    /// <summary>The compact segment of the existing activity presentation choice.</summary>
    public bool SimpleActivity { get => !DetailedActivity; set { if (value) DetailedActivity = false; } }
    /// <summary>Show additional activity fields without changing row spacing.</summary>
    public bool DetailedActivity { get => themes.Presentation == ActivityPresentation.Detailed; set { if (value != DetailedActivity) selectPresentation.Execute(value ? ActivityPresentation.Detailed : ActivityPresentation.Compact); OnPropertyChanged(); OnPropertyChanged(nameof(SimpleActivity)); } }
    /// <summary>Start the Desktop in the tray at Windows sign-in.</summary>
    public bool StartWithWindows { get => WpfExternalActions.StartsWithWindows(); set { setStartup.Execute(value); OnPropertyChanged(); } }
    /// <summary>The saved style of activity marks.</summary>
    public StatusIconStyle IconStyle { get => themes.IconStyle; set { if (value != IconStyle) selectIcons.Execute(value); OnPropertyChanged(); } }
    /// <summary>The saved theme choice edited by the Settings page.</summary>
    public ThemeMode Choice { get => themes.Preference; set { if (value == Choice) return; select.Execute(value); OnPropertyChanged(); } }
}
