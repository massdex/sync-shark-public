using SyncShark.Cli.Shared;
using Massdex.SyncShark.Desktop.Services;
using Massdex.SyncShark.Desktop.Presentation;
using Massdex.SyncShark.Desktop.Host;

namespace Massdex.SyncShark.Desktop.ViewModels.Settings;

/// <summary>Exposes Desktop preferences and the host's settings for Windows names, the rules for all pairs, the device name, theme, status icons and the recovery bin's retention and largest size.</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly ThemeService themes;
    private readonly global::SyncShark.Core.Contracts.EngineSettings defaults;
    private int binDays, binLimit;
    private readonly IgnoreEditor rules;
    private readonly AsyncRelayCommand saveDeviceName;
    private string? deviceName, unsavedDeviceName, submittedDeviceName;

    /// <summary>Connect the preference editors to their saved values.</summary>
    internal SettingsViewModel(ThemeService themes, IExternalActions external, IStructuredHost? host = null, Connections.ConnectionsViewModel? accounts = null, IDialogService? dialogs = null, global::SyncShark.Core.Contracts.EngineSettings? settings = null, ReleaseUpdates? updates = null, Func<Task<bool>>? resolveDrafts = null) : this(themes, external, WindowsStartup.RunKey, host, updates: updates, accounts: accounts, dialogs: dialogs, settings: settings, resolveDrafts: resolveDrafts) { }

    // One job in over 40 lines: it creates the page's parts and connects each setting to the place where it is saved; taken apart, the shared save calls and start values would only be passed around.
    internal SettingsViewModel(ThemeService themes, IExternalActions external, string runKey, IStructuredHost? host = null, ReleaseUpdates? updates = null, Connections.ConnectionsViewModel? accounts = null, IDialogService? dialogs = null, global::SyncShark.Core.Contracts.EngineSettings? settings = null, AdministratorApproval? approval = null, Func<Task<bool>>? resolveDrafts = null)
    {
        this.themes = themes;
        defaults = settings ?? global::SyncShark.Core.Contracts.SettingsParser.Load();
        binDays = defaults.RecycleBinTrimDays;
        binLimit = defaults.RecycleBinMaxGigabytes;
        Task<ApiResult> Save(HostSettings change) => host?.Call(HostMethods.HostSetSettings, change)
            ?? throw new InvalidOperationException(ClientText.Get(ClientKey.ConnectionNotRunningTitle));
        async Task<string?> Saved(HostSettings change, Action apply)
        {
            var reply = await Save(change);
            if (!reply.IsOk()) return HostOutcomeText.Display(reply);
            apply();
            return null;
        }
        rules = new(dialogs!, Save);
        rules.SaveList!.CanExecuteChanged += (_, _) => OnPropertyChanged(nameof(RulesEditable));
        Drives = new(host, accounts, dialogs);
        Bins = new(host, dialogs, external);
        Bins.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(BinHint));
            OnPropertyChanged(nameof(BinLimitTitle));
        };
        Backup = new(host, dialogs);
        Approval = new(approval ?? AdministratorApproval.Installed);
        FixWindowsNames = new(() => fixWindowsNames, async value => {
            CanTryAgain = false;
            var reply = await Save(new(FixWindowsNames: value));
            CanTryAgain = HostOutcomeText.SaveFailed(reply) && value != fixWindowsNames;
            if (!reply.IsOk()) return HostOutcomeText.Display(reply);
            fixWindowsNames = value;
            return null;
        });
        TryAgain = Command(() => { if (CanTryAgain) FixWindowsNames.Value = !fixWindowsNames; });
        SyncAtSignIn = new(nameof(SyncAtSignIn), () => WindowsStartup.Sync.IsOn(runKey), value => WindowsStartup.Sync.Set(value, runKey));
        TrayAtSignIn = new(nameof(TrayAtSignIn), () => WindowsStartup.Tray.IsOn(runKey), value => WindowsStartup.Tray.Set(value, runKey));
        IconStyle = new(() => themes.IconStyle, value => Saved(new(StatusIcons: value), () => themes.SelectIcons(value)));
        Choice = new(() => themes.Preference, value => Saved(new(Theme: value), () => themes.Select(value)));
        BinDays = new(() => binDays, value => {
            if (value < 1) throw new ArgumentException(ClientText.Get(ClientKey.BinDaysInvalid));
            return Saved(new(RecycleBinTrimDays: value), () => { binDays = value; OnPropertyChanged(nameof(BinHint)); });
        });
        BinLimit = new(() => binLimit == 0 ? string.Empty : $"{binLimit}", value => {
            var limit = string.IsNullOrWhiteSpace(value) ? 0 : CliSyntax.WholeNumber(value.Trim()) ?? throw new ArgumentException(ClientText.Get(ClientKey.BinLimitInvalid));
            return Saved(new(RecycleBinMaxGigabytes: limit), () => binLimit = limit);
        });
        saveDeviceName = Command(() => SaveDeviceName(Saved));
        ExportDiagnostics = Command(ExportLogs);
        Updates = new(updates ?? ReleaseUpdates.Default) { ResolveDrafts = resolveDrafts };
        OpenInstalledApps = Command<string>(link => { external.OpenLink(link); ClearError(); });
    }

    // Only a focus change submits a draft. Further typing can run ahead of the last submitted name.
    internal void CommitDeviceName()
    {
        if (unsavedDeviceName is not { } name) return;
        if (!saveDeviceName.IsExecuting && name == deviceName) { unsavedDeviceName = DeviceNameError = null; return; }
        submittedDeviceName = name;
        saveDeviceName.Execute(null);
    }

    private async Task SaveDeviceName(Func<HostSettings, Action, Task<string?>> save)
    {
        while (submittedDeviceName is { } name)
        {
            string? error;
            try { error = await save(new(DeviceName: name), () => deviceName = name); }
            catch (Exception ex) { error = LogFiles.Report(nameof(DeviceName), ex); }
            if (submittedDeviceName != name) continue;
            submittedDeviceName = null;
            if (unsavedDeviceName != name) return;
            if (error == null) unsavedDeviceName = null;
            DeviceNameError = error;
        }
    }

    private async Task ExportLogs()
    {
        DiagnosticsText = null; OnPropertyChanged(nameof(DiagnosticsText));
        try {
            var path = await Task.Run(() => LogRetention.ExportToAsync(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                ReleaseUpdates.KnownFolder(LogRetention.Downloads),defaults.LogReadBufferBytes,CancellationToken.None));
            LogFiles.Result(nameof(ExportDiagnostics),ApiResult.Success.Status);
            DiagnosticsText = ClientText.Format(ClientKey.DiagnosticsSaved,path);
        } catch (Exception error) when (error is not OutOfMemoryException) {
            DiagnosticsText = ClientText.Format(ClientKey.DiagnosticsFailed,LogFiles.Report(nameof(ExportDiagnostics),error));
        }
        OnPropertyChanged(nameof(DiagnosticsText));
    }

    /// <summary>The ignore rules for all pairs; null until the host has sent its list.</summary>
    public IgnoreEditor? Rules { get; private set; }
    /// <summary>False while a Save of the rules for all pairs is on its way: the list is read-only, so no edit made meanwhile is lost.</summary>
    public bool RulesEditable => rules.SaveList is not { IsExecuting: true };
    /// <summary>The Settings tab shown: General at first, then the tab chosen last; Ignore Rules is right after General.</summary>
    public int SelectedTab { get; set; }
    /// <summary>Whether the host has sent the list that gives the Ignore Rules tab its place.</summary>
    public bool HasRules => Rules is not null;
    /// <summary>The size, folder and Empty action of each recovery bin.</summary>
    public RecoveryBins Bins { get; }
    /// <summary>Saving and restoring a copy of the pairs and settings.</summary>
    public SettingsCopy Backup { get; }
    /// <summary>The administrator approval, while something of it is missing.</summary>
    public ApprovalOption Approval { get; }
    /// <summary>The release check and installation of the About tab.</summary>
    public AppUpdates Updates { get; }
    /// <summary>The check the app also runs when it comes to the foreground.</summary>
    public AsyncRelayCommand CheckForUpdates => Updates.Check;
    /// <summary>Days to retain removed and replaced files at startup.</summary>
    public SettingPreference<int> BinDays { get; }
    /// <summary>The largest size of the recovery bin in gigabytes as it is typed; empty means no limit.</summary>
    public SettingPreference<string> BinLimit { get; }
    /// <summary>How long the recovery bin keeps files, and where it is; of several bins each row says that.</summary>
    public string BinHint => Bins.Several ? ClientText.Format(ClientKey.BinsKept, binDays) : ClientText.Format(ClientKey.BinLocation, binDays, Bins.Rows[0].Place);
    /// <summary>What the largest size counts for: the bin, or all bins together.</summary>
    public string BinLimitTitle => ClientText.Get(Bins.Several ? ClientKey.MaximumSizeOfBins : ClientKey.MaximumSize);

    /// <summary>The typed name takes precedence over host status until it is saved.</summary>
    public string? DeviceName
    {
        get => unsavedDeviceName ?? deviceName;
        set { unsavedDeviceName = value; DeviceNameError = null; }
    }
    private string? deviceNameError;
    /// <summary>Why the typed name was not saved, or null.</summary>
    public string? DeviceNameError { get => deviceNameError; private set => SetProperty(ref deviceNameError, value); }

    /// <summary>Copies retained logs to a fresh text file in Downloads without contacting the host.</summary>
    public AsyncRelayCommand ExportDiagnostics { get; }
    /// <summary>The saved location or the reason the export failed.</summary>
    public string? DiagnosticsText { get; private set; }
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
        themes.OldFiles.Import(settings, Choice, IconStyle);
        if (SetProperty(ref binDays, settings.TrimDays(defaults), nameof(BinHint))) BinDays.Reload();
        if (SetProperty(ref binLimit, settings.BinGigabytes(defaults), nameof(BinLimit))) BinLimit.Reload();
        SetProperty(ref deviceName, status.Host.DeviceName, nameof(DeviceName));
        if (!rules.ListEdited) rules.LoadRules(settings.Ignores);
        Rules = rules;
        OnPropertyChanged(nameof(Rules));
        OnPropertyChanged(nameof(HasRules));
        if (fixWindowsNames != settings.FixWindowsNames) CanTryAgain = false;
        fixWindowsNames = settings.FixWindowsNames; FixWindowsNames.Reload();
        Bins.Follow();
    }
    /// <summary>The version and source revision stamped into this running Desktop build.</summary>
    public string? Version { get; } = ReleaseUpdates.InstalledVersion;
    /// <summary>Opens the Windows installed-apps page, without initiating uninstall.</summary>
    public AsyncRelayCommand OpenInstalledApps { get; }
    /// <summary>Labels for each supported theme.</summary>
    public IReadOnlyDictionary<ThemeMode,string> Choices { get; } = ThemeService.Choices.ToDictionary(t => t, t => ClientText.Get(t.ToString()));
    /// <summary>Labels for each supported activity mark style.</summary>
    public IReadOnlyDictionary<StatusIconStyle,string> IconStyles { get; } = Enum.GetValues<StatusIconStyle>().ToDictionary(s => s, s => ClientText.Get(s.ToString()));
    /// <summary>Start sync at Windows sign-in, with or without the tray icon.</summary>
    public SettingPreference<bool> SyncAtSignIn { get; }
    /// <summary>Start the Desktop in the tray at Windows sign-in.</summary>
    public SettingPreference<bool> TrayAtSignIn { get; }
    /// <summary>The saved style of activity marks.</summary>
    public SettingPreference<StatusIconStyle> IconStyle { get; }
    /// <summary>Rename names Windows cannot use in Dropbox automatically, for pairs set to As in Settings.</summary>
    public SettingPreference<bool> FixWindowsNames { get; }
    /// <summary>The saved theme choice edited by the Settings page.</summary>
    public SettingPreference<ThemeMode> Choice { get; }
}
