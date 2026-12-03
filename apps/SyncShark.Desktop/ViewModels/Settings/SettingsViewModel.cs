using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes the Desktop theme preference without changing host settings.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ThemeService themes;
    private readonly AsyncRelayCommand select;
    /// <summary>Connect the preference editor to the shared command boundary.</summary>
    public SettingsViewModel(ThemeService themes)
    {
        this.themes = themes;
        select = Command<ThemeMode>(mode => { themes.Select(mode); ClearError(); });
    }
    /// <summary>The supported persistent theme selections, excluding system-enforced high contrast.</summary>
    public IReadOnlyList<ThemeMode> Choices => ThemeService.Choices;
    /// <summary>The saved theme choice edited by the Settings page.</summary>
    public ThemeMode Choice { get => themes.Preference; set { if (value == Choice) return; select.Execute(value); OnPropertyChanged(); } }
}
