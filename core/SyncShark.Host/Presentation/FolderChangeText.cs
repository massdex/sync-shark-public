using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The words of a folder change: each folder state, a previewed row's effect, counts and replaced rules, and why a row was not done.
/// <c>device</c> is the client's word for its own side (PC, phone) and <c>bin</c> the word for where it puts removed local files.
/// </summary>
public static class FolderChangeText
{
    /// <summary>The words for a folder state.</summary>
    public static string StateName(string state, string device) => state switch {
        FolderStateChange.Synced => ClientText.Get(ClientKey.FolderSynced), FolderStateChange.PcOnly => ClientText.Format(ClientKey.FolderPcOnly, device),
        FolderStateChange.DropboxOnly => ClientText.Get(ClientKey.FolderDropboxOnly), FolderStateChange.NotSynced => ClientText.Get(ClientKey.FolderNotSynced),
        _ => throw new InvalidDataException(ApiResult.Malformed) };

    /// <summary>What a previewed outcome does.</summary>
    public static string Explanation(string outcome, string device, string bin) => outcome switch {
        FolderStateOutcome.None => ClientText.Get(ClientKey.FolderNoChange), FolderStateOutcome.StopSync => ClientText.Get(ClientKey.FolderKeepBoth),
        FolderStateOutcome.RemovePc => ClientText.Format(ClientKey.FolderRecyclePc, device, bin), FolderStateOutcome.RemoveDropbox => ClientText.Format(ClientKey.FolderRemoveDropbox, device),
        FolderStateOutcome.CopyToPc => ClientText.Format(ClientKey.FolderCopyDropbox, device), FolderStateOutcome.CopyToDropbox => ClientText.Format(ClientKey.FolderCopyPc, device),
        FolderStateOutcome.SyncAgain => ClientText.Get(ClientKey.FolderRejoin), _ => throw new InvalidDataException(ApiResult.Malformed) };

    /// <summary>A previewed row's file count and size, labelled current, last known or not known; a removal says what it removes.</summary>
    public static string Counts(FolderStateOutcome info)
    {
        var counts = info.Files is >= 0 && info.Bytes is >= 0 ? ClientText.Format(ClientKey.FolderCounts, info.Files, ClientText.FormatSize((ulong)info.Bytes.Value)) : null;
        var text = counts == null || info.Counts == FolderStateOutcome.NotKnown ? ClientText.Get(ClientKey.FolderUnknown)
            : info.Counts == FolderStateOutcome.LastKnown ? ClientText.Format(ClientKey.FolderLastKnown, counts) : counts;
        return info.Outcome is FolderStateOutcome.RemoveDropbox or FolderStateOutcome.RemovePc && counts != null && info.Counts != FolderStateOutcome.NotKnown
            ? ClientText.Format(ClientKey.FolderRemovalCounts, text) : text;
    }

    /// <summary>One line per nested rule the row replaces.</summary>
    public static string Nested(FolderStateOutcome info) => string.Join(Environment.NewLine, info.Replaced.Select(p => ClientText.Format(ClientKey.FolderReplaced, p)));

    /// <summary>Why the host did not admit a notice row, or null for an outcome it plans.</summary>
    public static string? Refusal(string outcome, string device) =>
        outcome == NoticeActionResult.Changed ? ClientText.Get(ClientKey.NoticeChanged) : outcome == NoticeActionResult.OnPc ? ClientText.Format(ClientKey.NoticeOnPc, device) : null;

    /// <summary>
    /// Why a confirmed Save failed while keeping a folder only on this device, around the reply's own <paramref name="shownReason"/>;
    /// null for any other reply.
    /// </summary>
    public static string? LocalOnlyFailure(ApiResult reply, SetExclusion batch, string shownReason, string device) =>
        reply.Status is ApiResult.Refused or ApiResult.Failed && batch.Rows.Any(row => row.State == FolderStateChange.PcOnly)
            ? ClientText.Format(ClientKey.PcOnlySaveFailed, device, shownReason) : null;
}
