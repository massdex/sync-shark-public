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
    private readonly string preferencePath;
    /// <summary>The saved user choice before system theme and high-contrast overrides.</summary>
    public ThemeMode Preference { get; private set; }
    private ThemeMode? _applied;
    private bool _started;
    internal event Action? AppearanceChanged;

    /// <summary>Creates the service for one application.</summary>
    public ThemeService(Application application, string? preferenceFile = null)
    {
        _application = application;
        preferencePath = preferenceFile ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstanceName.Product, "theme.txt");
        Preference = LoadChoice(preferencePath, ThemeMode.System, IsChoice);
        _application.Resources[nameof(StatusIconStyle)] = LoadChoice(IconStylePath, StatusIconStyle.Combined, Enum.IsDefined);
    }

    /// <summary>The theme last applied.</summary>
    public ThemeMode Current => _applied ?? ThemeMode.Light;

    /// <summary>Applies the current Windows theme and starts following changes.</summary>
    public void Start()
    {
        Apply();
        if (_started)
        {
            return;
        }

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

    private static T LoadChoice<T>(string path, T fallback, Func<T,bool> allowed) where T : struct, Enum
    {
        try { if (File.Exists(path) && Enum.TryParse<T>(File.ReadAllText(path), out var saved) && allowed(saved)) return saved; }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return fallback;
    }

    internal static IReadOnlyList<ThemeMode> Choices { get; } = Array.AsReadOnly(new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark, ThemeMode.Amoled });
    internal static bool IsChoice(ThemeMode mode) => Choices.Contains(mode);

    /// <summary>Persists the requested theme and reapplies the effective palette.</summary>
    public void Select(ThemeMode choice)
    {
        if (!IsChoice(choice)) throw new ArgumentOutOfRangeException(nameof(choice));
        SaveChoice(preferencePath, choice.ToString());
        Preference = choice;
        Apply();
    }

    private string FixWindowsNamesPath => Path.Combine(Path.GetDirectoryName(preferencePath) ?? "", "fix-windows-names.txt");
    /// <summary>The app setting "Rename in Dropbox automatically when Windows cannot use a name"; off unless saved on.</summary>
    public bool FixWindowsNames
    {
        get { try { return File.Exists(FixWindowsNamesPath) && bool.TryParse(File.ReadAllText(FixWindowsNamesPath), out var on) && on; } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; } }
    }
    /// <summary>Persists the automatic rename setting.</summary>
    public void SelectFixWindowsNames(bool value) => SaveChoice(FixWindowsNamesPath, value.ToString());

    private string IconStylePath => Path.Combine(Path.GetDirectoryName(preferencePath) ?? "", "status-icons.txt");
    /// <summary>The appearance of internal activity status marks, independent of the theme.</summary>
    public StatusIconStyle IconStyle => (StatusIconStyle)_application.Resources[nameof(StatusIconStyle)];
    /// <summary>Persists the new style and immediately updates visible activity marks.</summary>
    public void SelectIcons(StatusIconStyle choice) => SelectAppearance(IconStylePath, choice);

    private void SelectAppearance<T>(string path, T choice) where T : struct, Enum
    {
        if (!Enum.IsDefined(choice)) throw new ArgumentOutOfRangeException(nameof(choice));
        SaveChoice(path, choice.ToString());
        _application.Resources[typeof(T).Name] = choice;
        AppearanceChanged?.Invoke();
    }

    private static void SaveChoice(string path, string value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temporary = path + ".new";
        File.WriteAllText(temporary, value);
        File.Move(temporary, path, true);
    }

    internal static ThemeMode Resolve(ThemeMode choice, bool highContrast, bool windowsDark) => highContrast ? ThemeMode.HighContrast : choice != ThemeMode.System ? choice : windowsDark ? ThemeMode.Dark : ThemeMode.Light;

    private ThemeMode Detect()
    {
        if (SystemParameters.HighContrast || Preference != ThemeMode.System) return Resolve(Preference, SystemParameters.HighContrast, false);
        using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
        return Resolve(Preference, false, key?.GetValue("AppsUseLightTheme") is int value && value == 0);
    }
}
