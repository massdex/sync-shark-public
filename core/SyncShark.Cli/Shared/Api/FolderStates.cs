namespace SyncShark.Cli.Shared.Api;

/// <summary>Reply to pair.setExclusion: one outcome per requested row and the pair's rules after the call.</summary>
public sealed record FolderStates(IReadOnlyList<FolderStateOutcome> Rows, SyncShark.Core.Contracts.PairRules Rules);

/// <summary>What one Save row does. Displayed is the stored state, or "both" for a one-side folder whose emptied side holds something (Appeared).
/// Outcome is a word from Outcomes; Files and Bytes come from Sync Shark's records, labelled by Counts; Reachable lists the states the row may choose;
/// Replaced lists nested rules the row replaces.</summary>
public sealed record FolderStateOutcome(string Path, string Stored, string Displayed, bool Appeared, string State, string Outcome,
    long? Files, long? Bytes, string Counts, IReadOnlyList<string> Reachable, IReadOnlyList<string> Replaced)
{
    public const string Current = "current", LastKnown = "lastKnown", NotKnown = "notKnown";
    public const string None = "none", StopSync = "stopSync", RemovePc = "removePc", RemoveDropbox = "removeDropbox",
        CopyToPc = "copyToPc", CopyToDropbox = "copyToDropbox", SyncAgain = "syncAgain";
}
