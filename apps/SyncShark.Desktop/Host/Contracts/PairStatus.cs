namespace Massdex.SyncShark.Desktop.Host.Contracts;

/// <summary>One pair exactly as status reports it.</summary>
public sealed record PairStatus(
    string PairId,
    string Name,
    string AccountId,
    string AccountName,
    string LocalRoot,
    string DropboxRoot,
    FirstSyncRule FirstSyncRule,
    bool IsOn,
    SyncState? State,
    bool IsPaused,
    PauseScope PauseScope,
    DateTimeOffset? LastRepairFinished,
    int OpenNoticeCount,
    bool? WaitsForNoticeDecision,
    int? ChangesWaitingToThisPc,
    int? ChangesWaitingToDropbox);
