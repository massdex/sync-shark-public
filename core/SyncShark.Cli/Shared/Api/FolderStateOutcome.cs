using System.Text.Json.Serialization;
using SyncShark.Core.Contracts;

namespace SyncShark.Cli.Shared.Api;

/// <summary>What one Save row does. Displayed is the state until the Save, "both" for a one-side folder whose emptied side holds something. The
/// row starts from Stored, its state after the rows before it, or from "both" when Appeared; the first-sync choices count only from "both" to synced.
/// Outcome is a word from Outcomes; only a row that removes or copies has Files and Bytes, from Sync Shark's records and labelled by Counts;
/// Reachable lists the states the row may choose; Replaced lists nested rules the row replaces; ToPc and ToDropbox count the changes that still wait to sync when the row stops sync.</summary>
public sealed record FolderStateOutcome(string Path, string Stored, string Displayed, bool Appeared, string State, string Outcome,
    long? Files, long? Bytes, string Counts, IReadOnlyList<string> Reachable, IReadOnlyList<string> Replaced,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ToPc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ToDropbox = null)
{
    public const string Current = "current", LastKnown = "lastKnown", NotKnown = "notKnown";
    public const string None = "none", StopSync = "stopSync", RemovePc = "removePc", RemoveDropbox = "removeDropbox",
        CopyToPc = "copyToPc", CopyToDropbox = "copyToDropbox", SyncAgain = "syncAgain";
    /// <summary>Whether this row keeps a synced folder on one side only, so that the other copy goes once the folder has synced.</summary>
    public bool SyncsFirst() => Stored == FolderStateChange.Synced && State is FolderStateChange.PcOnly or FolderStateChange.DropboxOnly;
    /// <summary>What has not synced yet in a folder whose sync this row stops, or null. A folder that syncs first loses none of it.</summary>
    public string? Waiting() => State == FolderStateChange.NotSynced && ToPc is { } pc && ToDropbox is { } dropbox
        ? Text.Get(TextKey.StatusPendingIncoming, (TextArg.Path, Path), (TextArg.Count, CommandText.Count(pc)), (TextArg.Total, CommandText.Count(dropbox))) : null;
}
