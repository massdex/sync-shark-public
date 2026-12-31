namespace SyncShark.Host.Presentation;

/// <summary>Keys of the shared client wording table, including aliases for the engine’s device words.</summary>
public enum ClientKey
{
    UnknownCount, FilesTab, FilesGrid, FilesList, FilesFile, FilesFolder,
    FilesSize, FilesModified, FilesLocation, FilesOnline, FilesConnect,
    FilesSearch, FilesResults, FilesBack, FilesForward, FilesBackTo, FilesForwardTo,
    FilesCurrent, FilesSortBy, FilesDirection, FilesSortUp, FilesSortDown, FilesProvider,
    FilesSpace, FilesSpaceFormat, FilesAscending, FilesDescending, FilesReading, FilesSearching,
    FilesSoFar, FilesEmpty, FilesNoResults, FilesPartialSearch, FilesPartial, FilesFailure,
    HomeOneFile, HomeFileCount, HomeOneFolder, HomeFolderCount, HomeOneItem, HomeCreateCount, HomeFraction,
    HomeLine, HomeOperation, HomeProcessBatch, HomeProcessPlan,
    HomeReadAction, HomeCompareAction, HomeFinishAction, HomeCreateAction, HomeFreeAction,
    HomeWaitAction, HomeRenameFile, HomeJoined, HomeJournal, HomeObservations, HomeProcessed,
    HomeFirstSync, HomeReadingFiles, HomeFilesRead, HomeReadingList, HomeListRead, HomeFoundSoFar, HomeFound,
    HomeStepRead, HomeStepPage, HomeStepCompare, HomeCompareBoth, HomeRunning, HomeSeconds, HomeMinutes, HomeHours,
    FilesSelected, FilesMore, FilesAncestors, HomeStarting, HomeCheckRemote, HomeReadLocal,
    HomeReadBoth, HomeCompare, HomeReadFile, HomeReadFileFile, HomeUpload,
    HomeUploadFile, HomeDownload, HomeDownloadFile, HomeFinishUpload, HomeFinishUploadFile, HomeCreateFolder,
    HomeCreateFolderFile, HomeMove, HomeMoveFile, HomeDelete,
    HomeDeleteFile, HomeFreeSpace, HomeFreeSpaceFile, HomePlaceOnline, HomePlaceOnlineFile,
    HomePlanProgress, HomeDetailPair,
    HomeRemotePage, HomeRecord,
    HomeWaitForRemote, HomeWaitForObservations, HomeWaitForDropbox, HomeWaitForRetry, HomeIdle, HomeWatching,
    HomeBothSides,
    HomeRetryingIn, HomeWaitToSend, HomeWaitToRead, HomeChangeList,
    HomeLiveUnavailable, DayCount,
    AboutTab, NoticeRetryAll, NoticeIgnoreAll, IgnoreOneNotice, NoticeUnhideAll, NoticeNextPage,
    NoticeGroupFailed, NoticeItemCount, NoticeKeepDropboxOnly, NoticeKeptDropboxOnly, NoticeChanged, NoticeOnDevice,
    NoticeSelectFewer, NoticePreviewLine, NoticeExcludeCount, NoticeKeepDropboxOnlyCount, NoticeKeepNotSyncedCount, NoticeStateDone,
    PartCharacter, PartEndsWithDot, PartEndsWithSpace, PartReservedName, RenameTitle, RenameExplain,
    RenameNewName, RenameEmpty, RenameSlash, RenameShowClashes, RenameClashCount, RenameCount,
    RenameDoneCount, RenameDone, RenameChanged, RenameRefused, RenameTooMany, RenameBusy,
    RenameUnconfirmed, RenameClash, RenameUnusable, SwapCharacter, FixWindowsNames, FixWindowsNamesHint,
    PairFixWindowsNames, FixNamesAsApp, FixNamesOn, FixNamesOff, SwapReplace, SwapHint,
    SwapRefused, AccountStorage, AccountPairCount, AccountPlan, ActivityFilters, SizeB,
    SizeValue, SizeKB, SizeMB, SizeGB, SizeTB, SizePB,
    SizeEB, EffectCreateRemoteFolder, EffectCreateLocalFolder, NoticeUnreadable, NoticeRefreshFailed, EffectUpload,
    EffectDownload, EffectDeleteLocal, EffectDeleteRemote, PreviousPath, EffectMoveLocal, EffectMoveRemote,
    EffectRenameCaseRemote, EffectRenameCaseLocal, EffectPlaceOnline, EffectRelease, EffectKeep, FailedFetch, FailedReconcilePin,
    ActivityItemFailed, ActivityListingWait, ActivitySessionWait, WaitApply,
    ActivityWaitTitle, ActivityFailureTitle, WaitingForDiskSpace,
    NoticeSearch, NoticeUnhide, Pairs, AllAccounts, HomeChanges, HomeCounting,
    HomePartial, HomeUploads, HomeDownloads, HomeDeletions, HomeMoves, HomePausePair,
    HomeResumePair, HomeLastFullRepair, AllPairs, PauseAll, ResumeAll,
    ActivityLatest, ActivityFollowing, ActivitySnapshot, ActivityReading, ActivityUnreadable,
    ActivityNoMatch, ActivityKind, FilterFileType, FilterUpload, FilterDownload, FilterFolderCreated,
    FilterMove, FilterDelete, FilterOnline, FilterWait, FileGroupDocuments, FileGroupSpreadsheets,
    FileGroupPresentations, FileGroupPdf, FileGroupImages, FileGroupVideo, FileGroupAudio, FileGroupArchives,
    FileGroupCodeText, FileGroupOther, FileGroupFolders, ActivityOperation, ActivityOutcome, AddAccount,
    AccountConfigured, AccountStorageFormat, RefreshAccount, StatusIconStyleHint, StatusTabHint,
    AccountPairCountHint, AccountStorageHint, AutomaticSyncHint, CopyConnectionId,
    PairStorage, PairPauseHalfHour, PairPauseTomorrow, PairPauseIndefinitely, StatusIconStyle, Colour,
    Symbol, Combined, ChooseFile, KeepOnDevice, FreeSpace,
    System, Light, Dark, Amoled, HighContrast,
    NewFilesOnlineOnly, CommonRules, TempRules, TempRuleValues, WindowsRules, WindowsRuleValues, NodeRules, NodeRuleValues, ManageDropbox,
    AppTitle, InstanceUnavailable, AppName, AppSubtitle, ConnectingTitle, ConnectingDetail,
    StartSyncShark, UpdateInProgress, ConnectionNotRunningTitle, ConnectionNotRunningDetail,
    ConnectionNoAnswerDetail, ConnectionNotTrustedTitle, ConnectionVersionMismatchText, StartUncertainTitle, StartUncertainDetail,
    ConnectionFailedTitle, ConnectionFailedFallback, DuplicatePairFields, AutomaticSync, AddPair,
    SyncAllNow, Pair, ThisDevice, LocalDeviceNoun, LocalRecoveryBin, Dropbox,
    SeparateVolumes, SaveOrDiscardFirst, Account, FolderSynced, FolderDeviceOnly,
    FolderDropboxOnly, FolderNotSynced, FolderPartlyTicked, FolderCurrent, FolderRemoveDropbox,
    FolderRecycleDevice, FolderKeepBoth, FolderCopyDevice, FolderCopyDropbox, FolderRejoin, ConfirmFolders,
    FolderOutcome, FolderBroken, SyncAgain, NoticeSyncAgain, KeepNotSynced, FirstDiffers,
    FirstOneSide, RespectDeletes, KeepEverything, MatchDeviceEffect, MatchDropboxEffect, RejoinLeaveAlone, RespectEffect,
    KeepEverythingEffect, MatchExactly, FolderRemovalCounts, FolderOneFile, FolderCounts, FolderLastKnown, FolderUnknown,
    FolderReplaced, Exclusions, Add, Remove, FileExtension, FileName,
    FilesUpload, FilesUploadFolder, FilesMove, FilesMoveHere, FilesCopyHere, FilesLink, FilesVersions, FilesRestore, FilesDownload, FilesDelete, FilesDeleteQuestion, FilesRestoreQuestion, FilesPending, FilesActionTotals, FilesVersion, FilesProblem, FilesNoMove, FilesPreview, FilesPageCount, FilesRetryFailed, FilesDismiss, FilesMoreVersions, FilesDeletedWebsite, FilesPlayPause, FilesSeek,
    FilesShowDeleted, FilesDeleted, NewFolder, NumberedFolderName, FolderName, FileNamePrefix, Notices, NoOpenNotices, NoRepairYet, ResultUnknown,
    SyncSharkDidNotComplete, RepairDirtiedCount,
    NoSyncingPairs, Retry, LogScope, TrayMenuFormat, PeriodFormat, Watching,
    ActiveUpload, ActiveDownload, ActiveDeleteLocal, ActiveDeleteRemote, ActiveMoveLocal, ActiveMoveRemote,
    ActiveRenameCaseLocal, ActiveRenameCaseRemote, ActivePlaceOnline, ActiveKeep, ActiveRelease,
    Working, NeedsAttention, PausedState, Off, Starting, NotAvailableYet,
    Unavailable, StartupRefused, OpenSyncShark, Quit, ActivityTab, OpenNoticesFormat,
    Name, CreatePair, NewPair, NewPairNumbered, SavePairFirst, PairFolderMissing, Cancel,
    FirstSyncNewest, FirstSyncNewestEffect, FirstSyncThisDevice, FirstSyncDropbox, RunKindAutoSync, RunKindRepair, RunOutcomeRunning,
    RunOutcomeCompleted, RunOutcomeFailed, RunOutcomeStopped, RunOutcomeStoppedByPause, RunOutcomeStoppedByHostStop, DisabledReason, FolderNotOnDevice,
    ChooseFolderTitle, ClipboardBusy, HomePage, ConnectionsPage, SettingsPage,
    ThemeChoice, RepairNow, DisconnectAction, IgnoredRows, GeneralTab, AppearanceRow,
    ThemeHint, PreferenceUnreadable,
    /** <summary>Measured bytes written and total size.</summary> */ TransferSize, ActivitySequence, NoticeReason, NoticeAttempts, NoticeNextRetry,
    NoticeVersion, FolderTab, StatusTab, WorkspaceMenu, NoticeIgnore,
    /// <summary>Hide all issues on the listed file.</summary>
    NoticeMuteFile,
    /// <summary>Hide all issues on the listed folder, not its descendants.</summary>
    NoticeMuteFolder,
    NoticeExclude, NoticeDelete, DeleteConfirmation, InvalidPairFields,
    RemoveCloudCopies, RemoveDownload, RemoveNow, RemoveConfig, ConfirmKeepRoots, ConfirmResetRoots,
    StatusIconStyleTitle, RelativePathTitle, DropboxFolderBrowserTitle,
    ThisComputerTitle, ChooseFileTitle, ChooseDeviceFolderTitle,
    RemoveConfigTitle,
    SyncWaitingTitle, HostNotRunningHeading, HostUnavailableHeading, HostNotTrustedHeading,
    HostIncompatibleHeading,
    ConfirmKeepRootsTitle, ConfirmResetRootsTitle,
    UnsavedRules, SaveRulesPrompt, DiscardRules, SaveRules, ConfirmChange, PairSearch,
    PairSyncingTip, PairPausedTip, Rename, DropboxFolderBrowser, RefreshFolders, Save,
    RulesLabel, RelativePath, Cut, Copy, Paste,
    SelectAll, CopyLocalPath, CopyRemoteLink, OpenRemoteFolder, Minimize,
    Maximize, MoreActions, ViewAllActivity, ViewAllNotices,
    AllActivity, PauseSync, ResumeSync, Today, StartingHint, StorageUnavailable, PairAccountFormat,
    OneOpenNotice, OpenNoticeCount, CopyRelativePath, RuleInputHint, ExclusionListLabel,
    PairMenu, OpenCurrentPair, ActivityShow, ActivityFileChanges, ActivityRuns, RunRequested,
    RunAutomatic, RunTrigger, RunStarted, RunEnded, RunUnexpected, RunTotals,
    RunEvents, ActivityAll, ActivityFolderScope, ActivityFileScope, ActivityPeriod,
    ActivityWeek, ActivityMonth, Clear, EmptyNotices, EmptyPairs, EmptyAccounts,
    EmptyExclusions, LoadingRows, ActivitySearch, ActivityDetails, RowNameFormat,
    ActivityTime, NoticeChoice, NoticeCharacter, NoticeShowCurrent, SwapReplaceAll, UseThisVersion, UseDropboxVersion, ThisVersionUsed, NoticeShortFailNameForbidden,
    NoticeShortFailSkipped, NoticeShortFailLocalUnreadable, NoticeShortFailRemoteUnreadable, NoticeShortFailLocalInUse, NoticeShortFailLocalInUseOrAccessDenied, NoticeShortFailLocalNoSpace,
    NoticeShortRecycleFailed, NoticeShortRecycleUnavailable, NoticeShortFailKindDiffers, NoticeShortInfoFolderKept, NoticeShortInfoHistoryUnread, NoticeShortFailBothCopiesKept, NoticeShortFailChooseVersion, NoticeShortInfoNewestPcWon,
    NoticeShortInfoNewestRemoteWon, NoticeShortInfoTiePcWon, NoticeShortInfoTieRemoteWon, NoticeShortInfoCapitalsDiffer, NoticeShortInfoMovedTwice, NoticeShortInfoMoveDeleted, NoticeShortInfoMoveEdited,
    NoticeShortInfoFolderMovedEdited,
    NoticeShortFailDriveUnsupported, NoticeShortFailDriveReadOnly,
    NoticeShortFailRemovalLeftItems, NoticeShortDownloadIncomplete, NoticeShortDownloadHashMismatch, NoticeShortDownloadRevisionMismatch, NoticeShortDropboxRefused, NoticeShortClashNameTaken,
    NoticeShortFailDropboxTooManyFiles, NoticeShortFailDropboxNoPermission, NoticeShortFailDropboxNoSpace, NoticeShortFailDropboxNameRejected, NoticeShortInfoAppearedOnPc, NoticeShortInfoAppearedInDropbox,
    /// <summary>Retention editor title.</summary>
    BinDays,
    /// <summary>Explains why a retention period was rejected.</summary>
    BinDaysInvalid,
    /// <summary>The largest size of the recovery bin: its name in a list and beside its field, the words for none, and why an input was rejected.</summary>
    BinLimit, MaximumSize, NoLimit, BinLimitInvalid,
    /// <summary>The device's name, in Settings.</summary>
    DeviceName,
    RecoveryBinTitle, BinLocation, KeepFilesFor, KeepFilesDays, EmptyBinNow, EmptyBinWarning,
    ExportDiagnostics, DiagnosticsSaved, DiagnosticsFailed,
    UpdatesTitle, CheckForUpdates, UpdateNow, UpdateChecking, UpdateDownloading,
    UpdateFailed,
    DriveNoAccount,
    DriveMounted,
    DriveNotMounted,
    AccountDrives,
    DriveConnectedAccount,
    DriveEnable,
    DriveDisable,
    Refresh,
    CopyPath,
    PreservedLocalFile,
    /// <summary>Search caption scoped to already listed PC folders.</summary>
    SearchListedFolders,
    /// <summary>Settings guidance following the shared setup launch confirmation.</summary>
    UpdateLaunchedFormat,
    NoticeApplying, NoticeOpenForPair, NoticeIgnored, OneNoticeIgnored, NoticeRestored, NoticeRetryQueued,
    NoticeChangedCount, NoticeFailureCount, NoticeBatchStopped, NoticeBatchUnknown, NoticeBatchLog,
    /// <summary>Heading for diagnostic actions in About.</summary>
    DiagnosticsTitle,
    /// <summary>Repeat a failed action at the user's request.</summary>
    TryAgain,
    /// <summary>The Dropbox web page of an account's files.</summary>
    DropboxHomePage,
    /// <summary>The Dropbox web page of deleted files.</summary>
    DropboxDeletedPage,
    /// <summary>The Dropbox web page of the account.</summary>
    DropboxAccountPage,
    /// <summary>Settings row for keeping and restoring a copy of the pairs and settings.</summary>
    Backup,
    /// <summary>Saves that copy in a chosen folder.</summary>
    SaveBackup,
    /// <summary>Where the copy was written.</summary>
    BackupSaved,
    /// <summary>A drive in the question before a restore: account, letter and name.</summary>
    BackupDrive,
    /// <summary>A pair in the question before a restore: name, local folder, account and Dropbox folder.</summary>
    BackupPair,
    /// <summary>The rules for all pairs, in Settings and in the question before a restore on a device without pairs.</summary>
    GlobalRulesLabel,
    /// <summary>Rules from the copy that only restored pairs gain.</summary>
    RestoredPairRules,
    /// <summary>An explicitly empty list, not the defaults.</summary>
    EmptyIgnoreRules,
    /// <summary>The pair's own rules, the ones it inherits, and the way to those.</summary>
    PairRulesLabel, FromSettings, EditInSettings, AllListedAbove,
    /// <summary>A rule that stands in both lists: beside its kind, and what its bin does.</summary>
    AlsoInSettings, RemoveFromPairOnly,
    /// <summary>The question before a Save after which rules no longer apply.</summary>
    RemoveIgnoreRule, RemoveIgnoreRules, RemovePairRulesHint, RemoveGlobalRulesHint,
    /// <summary>Outcome of adding or restoring a pair that is already here.</summary>
    AlreadyPaired,
    /// <summary>The phone's choice to sync on mobile data, in its Settings and in the question before a restore.</summary>
    MobileData,
    /// <summary>The phone's choice to keep the top part of Files in view, in the question before a restore.</summary>
    PinFilesHeader,
    /// <summary>The choice to show sync in the pill of Honor phones, in the phone's Settings and in the question before a restore.</summary>
    MagicCapsule,
    NewFolderAction, RuleExampleFolderName, RuleExampleFileName, RuleExampleFileExtension, RuleExampleFileNamePrefix, ActivityRateWaited, OneCurrentNotice, RemovePairMenu, RejoinDeleted, CheckDeletedFiles, IgnoredInside, RunFailed,
    RunUploaded, RunDownloaded, RunDeleted, RunMoved, RunNoChanges,
    HomeFirstSyncRunning, HomeNow, HomeNoticeDropboxKept, HomeNoticeFailed, HomeNoticeBin,
    HomeOffline, HomeDiskFull, EmptyFileChangesToday, HomeChangesToday, CancelRepair, RemovePairHistory, RemovePair, PauseQuestion, PauseChanges,
    PauseEnds, PauseEndsTomorrow, PairName, ChooseFolder, ChangeFolder, ChangeFolderSpoken, NotSavedYet, FolderIn, FolderInDropbox, WillSync,
    WillNotSync, StaysOnDevice, WillBeRemovedFromDropbox, WillStayOnDevice, StillBeingRemoved, FirstSyncDeviceEffect, FirstSyncSameFiles,
    FirstSyncKeptSide, FirstSyncChooseSide, RulesHint, WindowsRulesDetail, CreatePairTitle, WillSyncTitle, CreateWholeTitle,
    CreateWholeHint, CreateRemoveTitle, CreateRemove, StayInDropboxCount, StayOnDeviceCount, RemovedFromDeviceCount, RemovedFromDropboxCount,
    FolderCountsOnce, RespectMayRemove, CreatingPair, RemoveFromDropboxTitle, RemoveFromDropbox, RemoveFromDeviceTitle, RemoveFromDevice,
    FolderRemoveAny, FolderLastKnownFiles, AnyCopyWithIgnored, RemovedWithoutCopying, FoundOnlyInDropbox, FoundOnlyOnDevice, NothingFromDevice,
    BinRecovery, NewItemsStillSync, AfterSaving, WillCopyToDevice, NoFilesRemoved, CanBeRemoved, DeviceCopies, DropboxCopies, NewFirstSyncTitle,
    UntilNow, OldFolderKept, StillBeingRemovedTitle, StillBeingRemovedHint, Ok, LeaveRemoves, DiscardNewPairTitle, DiscardNewPairHint, SaveAndRemove,
    PickerTick, DropboxTop, AllOfDropbox, PickerUntick, ClearFilters, PreviousLocations, OnThisDevice, InDropbox, FailedDropboxNoPermissionThen,
    RunWatchingSince, FailedThen, LastStart, WaitBegan, Yesterday, GoToDay, ClearFiltersHint, NoticeNoAction,
    TryBinAgain, IgnoreHint, MuteHint, MutedNow, MutedFolderNow, Undo, IgnoreQuestion, IgnoreQuestionHint, IgnoreOneQuestion, IgnoreOneQuestionHint, NoticesNoMatch, ConnectAnotherAccount, InstalledVersion,
    /// <summary>Google Drive</summary>
    GoogleDrive,
    /// <summary>Connect Google Drive</summary>
    ConnectGoogleDrive,
    /// <summary>Choose the JSON file for your Google desktop app client.</summary>
    GoogleClientFile,
    /// <summary>This gives Sync Shark read access to all your Drive files.</summary>
    GoogleReadAccess,
    /// <summary>What a Google Drive pair does not yet do, before one is made or moved to a Drive folder.</summary>
    GoogleDriveTrialWarning,
    /// <summary>Read-only consequences, notices and the account named when adding a pair fails.</summary>
    DriveKeepEverything, DriveMatchDevice, DriveRemoveFolder, DriveCopyDevice, DriveRemoveRules,
    DriveChooseVersion, DriveNewestRemoteWon, DriveTieRemoteWon, DriveAppearedOnPc, DriveAppearedInDrive, DriveAddInterrupted,
    /// <summary>Disconnect all Google Drive accounts before installing an older version or your Dropbox accounts will not load.</summary>
    GoogleDowngrade,
    /// <summary>Connecting to Google Drive.</summary>
    ConnectingGoogleDrive,
    /// <summary>Choose a folder</summary>
    ChooseDriveFolder,
    /// <summary>My Drive</summary>
    MyDrive,
    /// <summary>Opening folder.</summary>
    OpeningFolder,
    /// <summary>Open</summary>
    OpenFolderAction,
    /// <summary>Choose</summary>
    ChooseAction,
    /// <summary>Chosen: name (ID). This choice is not saved.</summary>
    ChosenFolder,
    /// <summary>Reconnect</summary>
    ReconnectAction,
    /// <summary>Disconnect name from this PC?</summary>
    DisconnectFromPc,
    /// <summary>Search Activity by Name</summary>
    FilesSearchActivity,
    /// <summary>The device choice and the page of another device in Activity.</summary>
    DeviceChoice, DeviceDetail, DeviceLatest, DeviceNoMatch, DeviceFolder,
    /// <summary>What another device last reported of its pairs and notices, on the pages that show it.</summary>
    DeviceReport, DeviceNoReport, DevicePreview, DeviceWait, DeviceRetryIn,
#if WINDOWS
    // Texts of client-strings-windows.json: only Windows has these things.
    ExplorerOutsidePair, ExplorerOpenFailed, ExplorerInvalid, ExplorerIcon, OpenLocalFolder, FailedMarkAgreedRoot,
    StartWithWindows, StartWithWindowsHint, SyncAtSignIn, TrayAtSignIn, SyncSharkTrayFormat, CloseWindow, InstalledApps,
    DriveChooseUnused, DriveLetter, DriveTitle,
    /// <summary>Status while enabling an account drive.</summary>
    DriveSettingUp,
    /// <summary>Status while disabling an account drive.</summary>
    DriveTurningOff,
    /// <summary>The Windows settings page of installed apps.</summary>
    InstalledAppsPage,
    /// <summary>The Settings row of the Windows administrator approval.</summary>
    ApprovalTitle,
    /// <summary>What the administrator approval gives.</summary>
    ApprovalHint,
    /// <summary>The question before a change to a pair downloads online-only files, and its line for each pair.</summary>
    OnlineOnlyDownload, OnlineOnlyDownloadAfter, OnlineOnlyDownloadTitle, OnlineOnlyDownloadOne, OnlineOnlyDownloadMany,
    /// <summary>What the device's name in Settings is for.</summary>
    DeviceNameHint,
    /// <summary>What tells this PC's changes; a phone has none.</summary>
    HomeChangeJournal,
    /// <summary>What an ignore rule means for files that are only online.</summary>
    RulesHintOnlineOnly,
    /// <summary>What the recovery bins of several drives have in common.</summary>
    BinsKept, MaximumSizeOfBins,
#endif
    /// <summary>A download-only pair in the question before a restore.</summary>
    BackupDrivePair,
}
