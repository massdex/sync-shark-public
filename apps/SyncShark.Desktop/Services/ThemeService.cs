using System.Windows;
using Microsoft.Win32;

namespace Massdex.SyncShark.Desktop.Services;

/// <summary>
/// Follows the Windows light or dark setting and high contrast live (design section 1), swapping only the
/// theme dictionary so the control-family styles stay in place.
/// </summary>
public sealed class ThemeService : IDisposable
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly Application _application;
    private string? legacyTheme;
    /// <summary>The saved user choice before system theme and high-contrast overrides.</summary>
    public ThemeMode Preference { get; private set; }
    private ThemeMode? _applied;
    private bool _started;
    internal event Action? AppearanceChanged;

    /// <summary>Creates the service for one application.</summary>
    public ThemeService(Application application, string? preferenceFile = null)
    {
        _application = application;
        legacyTheme = preferenceFile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstanceName.Product, "theme.txt");
        _application.Resources[nameof(StatusIconStyle)] = StatusIconStyle.Combined;
    }

    /// <summary>The theme last applied.</summary>
    public ThemeMode Current => _applied ?? ThemeMode.Light;

    /// <summary>Applies the saved appearance before the first host status and follows Windows changes.</summary>
    public void Start(string localAppData)
    {
        if (_started) return;
        try {
            var saved = global::SyncShark.Core.Store.LaunchAppearance.Read(localAppData);
            Preference = saved.Theme;
            SelectIcons(saved.Icons);
        } catch (InvalidDataException error) {
            global::SyncShark.Cli.Shared.LogFiles.Result(nameof(ThemeService), error.GetType().Name);
        }
        Apply();
        _started = true;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
    }

    /// <summary>Stops following Windows theme changes.</summary>
    public void Dispose()
    {
        if (!_started)
        {
            return;
        }

        _started = false;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
        {
            ApplyOnDispatcher();
        }
    }

    private void OnSystemParametersChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (string.Equals(e.PropertyName, nameof(SystemParameters.HighContrast), StringComparison.Ordinal))
        {
            ApplyOnDispatcher();
        }
    }

    private void ApplyOnDispatcher() => WpfUiDispatcher.Invoke(_application.Dispatcher, Apply);

    private void Apply()
    {
        var mode = Detect();
        if (_applied == mode)
        {
            return;
        }

        _applied = mode;
        var dictionary = new ResourceDictionary
        {
            Source = new Uri("/" + typeof(ThemeService).Assembly.GetName().Name + ";component/Themes/" + mode + "Theme.xaml", UriKind.Relative),
        };
        var merged = _application.Resources.MergedDictionaries;
        var existing = merged.FirstOrDefault(item =>
            item.Source?.OriginalString.IndexOf("Theme.xaml", StringComparison.OrdinalIgnoreCase) >= 0);
        if (existing is not null)
        {
            var index = merged.IndexOf(existing);
            merged.RemoveAt(index);
            merged.Insert(index, dictionary);
        }
        else merged.Insert(0, dictionary);
        AppearanceChanged?.Invoke();
    }

    // Consult the old files only on the first attached status, and only for missing settings.
    internal void ImportChoices(global::SyncShark.Core.Contracts.AppSettings settings,
        ViewModels.Settings.SettingPreference<ThemeMode> theme, ViewModels.Settings.SettingPreference<StatusIconStyle> icons)
    {
        if (legacyTheme is not { } path) return;
        legacyTheme = null;
        if (settings.Theme == null) Import(path, theme, ClientKey.ThemeChoice);
        if (settings.StatusIcons == null) Import(Path.Combine(Path.GetDirectoryName(path) ?? "", "status-icons.txt"), icons, ClientKey.StatusIconStyle);
    }

    private static void Import<T>(string path, ViewModels.Settings.SettingPreference<T> row, ClientKey key) where T : struct, Enum
    {
        try {
            if (global::SyncShark.Core.Contracts.EnumNames.TryExact<T>(File.ReadAllText(path).Trim(), out var saved)) row.Import(saved);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            row.ErrorMessage = ClientText.PreferenceUnreadable(ClientText.Get(key), error.Message);
        }
    }

    internal static IReadOnlyList<ThemeMode> Choices { get; } = Array.AsReadOnly(new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark, ThemeMode.Amoled, ThemeMode.HighContrast });

    /// <summary>Apply a choice confirmed by the host, respecting Windows high contrast.</summary>
    public void Select(ThemeMode choice)
    {
        if (!Enum.IsDefined(choice)) throw new ArgumentOutOfRangeException(nameof(choice));
        Preference = choice;
        Apply();
    }

    /// <summary>The appearance of internal activity status marks, independent of the theme.</summary>
    public StatusIconStyle IconStyle => (StatusIconStyle)_application.Resources[nameof(StatusIconStyle)];
    /// <summary>Apply the host's style to visible activity marks.</summary>
    public void SelectIcons(StatusIconStyle choice)
    {
        if (!Enum.IsDefined(choice)) throw new ArgumentOutOfRangeException(nameof(choice));
        if (IconStyle == choice) return;
        _application.Resources[nameof(StatusIconStyle)] = choice;
        AppearanceChanged?.Invoke();
    }

    internal static ThemeMode Resolve(ThemeMode choice, bool highContrast, bool windowsDark) => highContrast ? ThemeMode.HighContrast : choice != ThemeMode.System ? choice : windowsDark ? ThemeMode.Dark : ThemeMode.Light;

    private ThemeMode Detect()
    {
        if (SystemParameters.HighContrast || Preference != ThemeMode.System) return Resolve(Preference, SystemParameters.HighContrast, false);
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return Resolve(Preference, false, key?.GetValue("AppsUseLightTheme") is int value && value == 0);
    }
}
