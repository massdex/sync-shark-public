using System.Reflection;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes the Desktop preferences and the host's app setting for names Windows cannot use.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    /// <summary>Connect the preference editors to their saved values.</summary>
    public SettingsViewModel(ThemeService themes, IExternalActions external, IStructuredHost? host = null, Connections.ConnectionsViewModel? accounts = null) : this(themes, external, WpfExternalActions.RunKey, host, accounts: accounts) { }

    internal SettingsViewModel(ThemeService themes, IExternalActions external, string runKey, IStructuredHost? host = null, ReleaseUpdates? updates = null, Connections.ConnectionsViewModel? accounts = null)
    {
        // The host saves the app setting: the row shows the value of the last status read and saves through host.setSettings; a refusal stays on the row.
        Drives = new(host, accounts);
        FixWindowsNames = new(() => fixWindowsNames, async value => {
            if (host == null) return;
            var reply = await host.Call(HostMethods.HostSetSettings, new HostSettings(FixWindowsNames: value));
            if (!reply.IsOk()) throw new InvalidOperationException(HostOutcomeText.Display(reply));
            fixWindowsNames = value;
        });
        StartWithWindows = new(() => WpfExternalActions.StartsWithWindows(runKey), value => WpfExternalActions.SetStartWithWindows(value, runKey));
        IconStyle = new(themes.ReadIconStyle, themes.SelectIcons, () => themes.IconStyle);
        Choice = new(themes.ReadPreference, themes.Select, () => themes.Preference);
        updates ??= ReleaseUpdates.Default;
        CheckForUpdates = Command(async () => {
            BeginUpdate("UpdateChecking"); offer = null;
            try {
                var latest = await updates.CheckAsync(RuntimeInformation.OSArchitecture);
                var installed = ReleaseUpdates.Stable(Version?.Split('+')[0]);
                if (latest.Version > installed) offer = latest;
                updateText = offer != null ? DesktopText.Format("UpdateAvailable",offer.Version) + Environment.NewLine + offer.Notes : DesktopText.Get(latest.Version == installed ? "UpdateCurrent" : "UpdateOlder");
            } catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { updateText = DesktopText.Get("UpdateOffline"); }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or FormatException) { updateText = DesktopText.Get("UpdateInvalid"); }
            catch { updateText = null; throw; }
            finally { EndUpdate(); }
        }, () => !updateBusy);
        UpdateNow = Command(async () => {
            if (offer == null) return;
            BeginUpdate("UpdateDownloading");
            try { await updates.DownloadAndLaunchAsync(offer); updateText = DesktopText.Get("UpdateLaunched"); }
            catch { updateText = DesktopText.Get("UpdateFailed"); throw; }
            finally { EndUpdate(); }
        }, () => !updateBusy && offer != null);
        OpenInstalledApps = Command<string>(link => { external.OpenLink(link); ClearError(); });
    }
    private ReleaseUpdate? offer;
    private bool updateBusy;
    private string? updateText;
    public bool UpdateBusy => updateBusy;
    public bool HasOffer => offer != null;
    public string? UpdateText => updateText;
    public AsyncRelayCommand CheckForUpdates { get; }
    public AsyncRelayCommand UpdateNow { get; }
    private void BeginUpdate(string key) { ClearError(); updateBusy = true; updateText = DesktopText.Get(key); NotifyUpdate(); }
    private void EndUpdate() { updateBusy = false; NotifyUpdate(); }
    private void NotifyUpdate() {
        OnPropertyChanged(nameof(UpdateBusy)); OnPropertyChanged(nameof(HasOffer)); OnPropertyChanged(nameof(UpdateText));
        CheckForUpdates.RaiseCanExecuteChanged(); UpdateNow.RaiseCanExecuteChanged();
    }
    /// <summary>Settings and commands for mounting connected account drives.</summary>
    public DriveSettings Drives {get;}
    private bool fixWindowsNames;
    /// <summary>Shows the app settings of a status read; a host with no store yet reports none, and the row keeps its value.</summary>
    internal void ApplyStatus(StatusRead status)
    {
        if (status.Host?.Settings is not { } settings) return;
        fixWindowsNames = settings.FixWindowsNames; FixWindowsNames.Reload();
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
