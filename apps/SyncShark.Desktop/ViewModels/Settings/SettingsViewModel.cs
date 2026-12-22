using SyncShark.Cli.Shared;
using EngineText = SyncShark.Core.Contracts.Text;
using Massdex.SyncShark.Desktop.Text;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes Desktop preferences and the host's settings for Windows names, theme, status icons and recycle bin retention.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ThemeService themes;
    private readonly global::SyncShark.Core.Contracts.EngineSettings defaults = global::SyncShark.Core.Contracts.SettingsParser.Load();
    private int binDays;

    /// <summary>Connect the preference editors to their saved values.</summary>
    public SettingsViewModel(ThemeService themes, IExternalActions external, IStructuredHost? host = null, Connections.ConnectionsViewModel? accounts = null, IDialogService? dialogs = null) : this(themes, external, WpfExternalActions.RunKey, host, accounts: accounts, dialogs: dialogs) { }

    internal SettingsViewModel(ThemeService themes, IExternalActions external, string runKey, IStructuredHost? host = null, ReleaseUpdates? updates = null, Connections.ConnectionsViewModel? accounts = null, IDialogService? dialogs = null)
    {
        this.themes = themes;
        binDays = defaults.RecycleBinTrimDays;
        Task<ApiResult> Save(HostSettings change) => host?.Call(HostMethods.HostSetSettings, change)
            ?? throw new InvalidOperationException(ClientText.Get(ClientKey.ConnectionNotRunningTitle));
        static void RequireSaved(ApiResult reply)
        {
            if (!reply.IsOk()) throw new InvalidOperationException(HostOutcomeText.Display(reply));
        }
        Drives = new(host, accounts);
        BinAction = new(action => host == null ? Task.CompletedTask : RunBinAction(host, dialogs, action),
            _ => host != null, error => BinError = error.Message);
        FixWindowsNames = new(() => fixWindowsNames, async value => {
            CanTryAgain = false;
            var reply = await Save(new(FixWindowsNames: value));
            CanTryAgain = HostOutcomeText.SaveFailed(reply) && value != fixWindowsNames;
            RequireSaved(reply);
            fixWindowsNames = value;
        });
        TryAgain = Command(() => { if (CanTryAgain) FixWindowsNames.Value = !fixWindowsNames; });
        StartWithWindows = new(nameof(StartWithWindows), () => WpfExternalActions.StartsWithWindows(runKey), value => WpfExternalActions.SetStartWithWindows(value, runKey));
        IconStyle = new(() => themes.IconStyle, async value => { RequireSaved(await Save(new(StatusIcons: value))); themes.SelectIcons(value); });
        Choice = new(() => themes.Preference, async value => { RequireSaved(await Save(new(Theme: value))); themes.Select(value); });
        BinDays = new(() => binDays, async value => {
            if (value < 1) throw new ArgumentException(ClientText.Get(ClientKey.BinDaysInvalid));
            RequireSaved(await Save(new(RecycleBinTrimDays: value)));
            binDays = value;
            OnPropertyChanged(nameof(BinHint));
        });
        ExportDiagnostics = Command(ExportLogs);
        updates ??= ReleaseUpdates.Default;
        // Keep the button parameter null: foreground events pass EventArgs so failed automatic checks stay silent.
        CheckForUpdates = Bind(parameter => CheckForUpdatesAsync(updates, parameter is EventArgs), _ => !updateBusy);
        UpdateNow = Command(() => UpdateNowAsync(updates), () => !updateBusy && offer != null);
        OpenInstalledApps = Command<string>(link => { external.OpenLink(link); ClearError(); });
    }

    private async Task RunBinAction(IStructuredHost host, IDialogService? dialogs, object? action)
    {
        BinError = null;
        var method = HostMethods.Named(CommandKeys.BinEmpty);
        await MeasureBin(host, method);
        if (action == null || dialogs?.Confirm(new(ClientText.Get(ClientKey.EmptyBinNow), ClientText.Get(ClientKey.EmptyBinWarning),
            ClientText.Get(ClientKey.EmptyBinNow), ClientText.Get(ClientKey.CancelSafe), true)) != true) return;
        try {
            var reply = await host.Call(method, new EmptyBin(false));
            if (!reply.IsOk()) BinError = HostOutcomeText.Display(reply);
        } finally { await MeasureBin(host, method); }
    }

    private async Task MeasureBin(IStructuredHost host, string method)
    {
        var result = await host.Call(method, new EmptyBin(true));
        BinSize = result.IsOk() && ApiExchange.Optional<long?>(result) is {} bytes
            ? ClientText.Format(ClientKey.BinBytes, bytes) : null;
        OnPropertyChanged(nameof(BinSize));
        if (BinSize == null) throw new InvalidOperationException(result.IsOk() ? ClientText.Get(ClientKey.SyncSharkDidNotComplete) : HostOutcomeText.Display(result));
    }

    private async Task UpdateNowAsync(ReleaseUpdates updates)
    {
        if (offer == null) return;
        BeginUpdate("UpdateDownloading");
        try {
            await updates.DownloadAndLaunchAsync(offer);
            updateText = DesktopText.Format(nameof(ClientKey.UpdateLaunchedFormat), EngineText.Get(TextKey.UpdateLaunched));
        }
        catch (Exception ex) { updateText = DesktopText.Get("UpdateFailed") + ex.Data[TextKey.UpdateCleanup]; throw; }
        finally { EndUpdate(); }
    }

    private async Task CheckForUpdatesAsync(ReleaseUpdates updates, bool automatic)
    {
        if (automatic) {
            updateBusy = true;
            UpdateNow.RaiseCanExecuteChanged();
        } else {
            BeginUpdate("UpdateChecking");
            offer = null;
        }
        try {
            (offer, updateText) = await updates.PreviewAsync();
            LogFiles.Result(nameof(CheckForUpdates), ApiResult.Success.Status);
        } catch (Exception ex) when (ex is not OutOfMemoryException) {
            LogFiles.Result(nameof(CheckForUpdates), ex.GetType().Name);
            if (automatic) return;
            updateText = ReleaseUpdates.CheckFailure(ex);
            if (updateText == null) throw;
        } finally { EndUpdate(); }
    }

    private async Task ExportLogs()
    {
        DiagnosticsText = null; OnPropertyChanged(nameof(DiagnosticsText));
        try {
            var path = Path.Combine(ReleaseUpdates.KnownFolder(LogFiles.Downloads), LogFiles.ExportName);
            var folder = global::SyncShark.Core.Contracts.ResourceNames.LogDirectory(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            await Task.Run(() => LogFiles.ExportAsync(folder,path,global::SyncShark.Core.Contracts.SettingsParser.Load().LogReadBufferBytes,CancellationToken.None));
            LogFiles.Result(nameof(ExportDiagnostics),ApiResult.Success.Status);
            DiagnosticsText = ClientText.Format(ClientKey.DiagnosticsSaved,path);
        } catch (Exception error) when (error is not OutOfMemoryException) {
            LogFiles.Result(nameof(ExportDiagnostics),error.GetType().Name);
            DiagnosticsText = ClientText.Format(ClientKey.DiagnosticsFailed,error.Message);
        }
        OnPropertyChanged(nameof(DiagnosticsText));
    }

    /// <summary>Previews retained bytes or asks before emptying the private bin.</summary>
    public AsyncRelayCommand BinAction { get; }
    private string? binError;
    /// <summary>Failure specific to the bin action, not other Settings tabs.</summary>
    public string? BinError { get => binError; private set => SetProperty(ref binError, value); }
    /// <summary>Last measured logical size of retained files.</summary>
    public string? BinSize { get; private set; }
    /// <summary>Days to retain removed and replaced files at startup.</summary>
    public SettingPreference<int> BinDays { get; }
    /// <summary>Where to copy files out before startup expires them.</summary>
    public string BinHint => ClientText.Format(ClientKey.BinLocation, binDays);

    /// <summary>Copies retained logs to a fresh text file in Downloads without contacting the host.</summary>
    public AsyncRelayCommand ExportDiagnostics { get; }
    /// <summary>The saved location or the reason the export failed.</summary>
    public string? DiagnosticsText { get; private set; }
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
    /// <summary>Reapply the declined choice to the current setting only.</summary>
    public AsyncRelayCommand TryAgain { get; }
    private bool canTryAgain;
    /// <summary>Only a definite refusal can offer another attempt.</summary>
    public bool CanTryAgain { get => canTryAgain; private set => SetProperty(ref canTryAgain, value); }
    private bool fixWindowsNames;
    /// <summary>Shows the app settings of a status read; a host with no store yet reports none, and the row keeps its value.</summary>
    internal void ApplyStatus(StatusRead status)
    {
        if (status.Host?.Settings is not { } settings) return;
        var theme = settings.Theme ?? ThemeMode.System;
        var icons = settings.StatusIcons ?? StatusIconStyle.Combined;
        if (themes.Preference != theme) { themes.Select(theme); Choice.Reload(); }
        if (themes.IconStyle != icons) { themes.SelectIcons(icons); IconStyle.Reload(); }
        themes.ImportChoices(settings, Choice, IconStyle);
        if (SetProperty(ref binDays, settings.TrimDays(defaults), nameof(BinHint))) BinDays.Reload();
        if (fixWindowsNames != settings.FixWindowsNames) CanTryAgain = false;
        fixWindowsNames = settings.FixWindowsNames; FixWindowsNames.Reload();
    }
    /// <summary>The version and source revision stamped into this running Desktop build.</summary>
    public string? Version { get; } = ReleaseUpdates.InstalledVersion;
    /// <summary>Opens the Windows installed-apps page, without initiating uninstall.</summary>
    public AsyncRelayCommand OpenInstalledApps { get; }
    /// <summary>The supported theme selections.</summary>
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
