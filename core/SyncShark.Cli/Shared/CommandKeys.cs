namespace SyncShark.Cli.Shared;

/// <summary>Stable keys in the embedded CLI catalog.</summary>
public static class CommandKeys
{
    public const string PairsList = nameof(PairsList);
    public const string PairsAdd = nameof(PairsAdd);
    public const string PairsRemove = nameof(PairsRemove);
    public const string DrivesList = nameof(DrivesList);
    public const string DrivesEnable = nameof(DrivesEnable);
    public const string DrivesDisable = nameof(DrivesDisable);
    public const string FailedSaveNotices = nameof(FailedSaveNotices);
    public const string FilesMove = nameof(FilesMove);
    public const string FilesDelete = nameof(FilesDelete);
    public const string FilesLink = nameof(FilesLink);
    /// <summary>List the embedded Dropbox catalog.</summary>
    public const string DropboxRoutes = nameof(DropboxRoutes);
    /// <summary>Call one Dropbox route.</summary>
    public const string DropboxApi = nameof(DropboxApi);
    public const string FilesDownload = nameof(FilesDownload);
    public const string FilesUpload = nameof(FilesUpload);
    public const string FilesRestore = nameof(FilesRestore);
    public const string FoldersCreate = nameof(FoldersCreate);
    /// <summary>Create a child of a selected PC folder.</summary>
    public const string FoldersCreateLocal = nameof(FoldersCreateLocal);
    public const string PairsRename = nameof(PairsRename);
    public const string PairsExplorerIcon = nameof(PairsExplorerIcon);
    public const string PairsNewFiles = nameof(PairsNewFiles);
    public const string PairsFixNames = nameof(PairsFixNames);
    /// <summary>Select an application theme.</summary>
    public const string SettingsTheme = nameof(SettingsTheme);
    /// <summary>Select the activity mark style.</summary>
    public const string SettingsStatusIcons = nameof(SettingsStatusIcons);
    /// <summary>Set the recovery retention period.</summary>
    public const string SettingsBinDays = nameof(SettingsBinDays);
    /// <summary>Set the largest size of the recovery bin.</summary>
    public const string SettingsBinLimit = nameof(SettingsBinLimit);
    /// <summary>List or replace the ignore rules inherited by every pair.</summary>
    public const string SettingsIgnores = nameof(SettingsIgnores);
    /// <summary>Name this device.</summary>
    public const string SettingsDeviceName = nameof(SettingsDeviceName);
    /// <summary>Set the start of sync and of the tray icon at sign-in.</summary>
    public const string SettingsStartWithWindows = nameof(SettingsStartWithWindows);
    /// <summary>Save a copy of the settings.</summary>
    public const string SettingsSave = nameof(SettingsSave);
    /// <summary>Restore a saved copy of the settings.</summary>
    public const string SettingsRestore = nameof(SettingsRestore);
    public const string SettingsFixNames = nameof(SettingsFixNames);
    public const string MakeOnlineOnly = nameof(MakeOnlineOnly);
    public const string KeepOnThisPc = nameof(KeepOnThisPc);
    public const string OnlineOnlyList = nameof(OnlineOnlyList);
    public const string PairsExclude = nameof(PairsExclude);
    public const string PairsInclude = nameof(PairsInclude);
    public const string PairsExclusions = nameof(PairsExclusions);
    public const string IgnoresList = nameof(IgnoresList);
    public const string IgnoresSet = nameof(IgnoresSet);
    public const string HostWatch = nameof(HostWatch);
    public const string HostStart = nameof(HostStart);
    /// <summary>Preview or confirm emptying the private bin.</summary>
    public const string BinEmpty = nameof(BinEmpty);
    public const string HostStop = nameof(HostStop);
    public const string Status = nameof(Status);
    public const string Pause = nameof(Pause);
    public const string Resume = nameof(Resume);
    public const string CancelRepair = nameof(CancelRepair);
    public const string Repair = nameof(Repair);
    public const string Notices = nameof(Notices);
    public const string IgnoredNotices = nameof(IgnoredNotices);
    /// <summary>Hide all notices for the named item.</summary>
    public const string MuteNotice = nameof(MuteNotice);
    public const string RestoreNotice = nameof(RestoreNotice);
    public const string DeleteNotice = nameof(DeleteNotice);
    public const string ChooseDevice = nameof(ChooseDevice), ChooseDropbox = nameof(ChooseDropbox);
    public const string UseThisVersion = nameof(UseThisVersion);
    public const string NoticesRename = nameof(NoticesRename);
    public const string NoticesRenameAll = nameof(NoticesRenameAll);
    public const string NoticesExclude = nameof(NoticesExclude);
    public const string NoticesKeepDropboxAll = nameof(NoticesKeepDropboxAll);
    /// <summary>Check for a release locally or start its verified setup after confirmation.</summary>
    public const string Update = nameof(Update);
    /// <summary>Read a selected window from the running host.</summary>
    public const string Activity = nameof(Activity);
    /// <summary>List the other devices of the connected accounts.</summary>
    public const string DevicesList = nameof(DevicesList);
    public const string Logs = nameof(Logs);
    /// <summary>Save the retained logs to one file without contacting the host.</summary>
    public const string DiagnosticsExport = nameof(DiagnosticsExport);
    /// <summary>Ask again for the administrator approval of setup.</summary>
    public const string SetupApprove = nameof(SetupApprove);
    /// <summary>List every connected account.</summary>
    public const string AccountsList = nameof(AccountsList);
    public const string AccountsConnect = nameof(AccountsConnect);
    public const string AccountsDisconnect = nameof(AccountsDisconnect);
    public const string PairsAccount = nameof(PairsAccount);
    public const string PairsRoot = nameof(PairsRoot);
    public const string Retry = nameof(Retry);
    public const string Ignore = nameof(Ignore);
    public const string RetryAll = nameof(RetryAll);
    public const string IgnoreAll = nameof(IgnoreAll);
    public const string RestoreAll = nameof(RestoreAll);
}
