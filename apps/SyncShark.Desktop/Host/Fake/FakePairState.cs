using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>A mutable pair inside the fake host, with the lists the edit screen needs.</summary>
internal sealed class FakePairState
{
    internal FakePairState(
        string pairId,
        string name,
        string accountId,
        string accountName,
        string localRoot,
        string dropboxRoot,
        FirstSyncRule firstSyncRule,
        SyncState state,
        DateTimeOffset? lastRepairFinished)
    {
        PairId = pairId;
        Name = name;
        AccountId = accountId;
        AccountName = accountName;
        LocalRoot = localRoot;
        DropboxRoot = dropboxRoot;
        FirstSyncRule = firstSyncRule;
        State = state;
        LastRepairFinished = lastRepairFinished;
    }

    internal string PairId { get; }

    internal string Name { get; set; }

    internal string AccountId { get; }

    internal string AccountName { get; }

    internal string LocalRoot { get; }

    internal string DropboxRoot { get; }

    internal FirstSyncRule FirstSyncRule { get; }

    internal bool IsOn { get; set; } = true;

    internal SyncState State { get; set; }

    internal DateTimeOffset? LastRepairFinished { get; set; }

    internal bool WaitsForNoticeDecision { get; set; }

    internal int ChangesWaitingToThisPc { get; set; }

    internal int ChangesWaitingToDropbox { get; set; }

    internal List<StoredExclusion> StoredExclusions { get; } = [];

    internal List<IgnoreRule> IgnoreRules { get; } = [];

    internal List<PairNotice> Notices { get; } = [];

    internal List<string> RunIds { get; } = [];

    internal int OpenNoticeCount => Notices.Count;

    internal PairStatus ToStatus()
    {
        return new PairStatus(
            PairId,
            Name,
            AccountId,
            AccountName,
            LocalRoot,
            DropboxRoot,
            FirstSyncRule,
            IsOn,
            IsOn ? State : SyncState.Off,
            false,
            PauseScope.None,
            LastRepairFinished,
            OpenNoticeCount,
            WaitsForNoticeDecision,
            ChangesWaitingToThisPc,
            ChangesWaitingToDropbox);
    }

}
