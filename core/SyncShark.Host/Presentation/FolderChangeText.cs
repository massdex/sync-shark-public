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
        FolderStateChange.Synced => ClientText.Get(ClientKey.FolderSynced), FolderStateChange.PcOnly => ClientText.Format(ClientKey.FolderDeviceOnly, device),
        FolderStateChange.DropboxOnly => ClientText.Get(ClientKey.FolderDropboxOnly), FolderStateChange.NotSynced => ClientText.Get(ClientKey.FolderNotSynced),
        _ => throw Unusable(ApiResult.Malformed) };

    /// <summary>What a previewed outcome does with the item at <paramref name="path"/>.</summary>
    public static string Explanation(string outcome, string path, string device, string bin) => outcome switch {
        FolderStateOutcome.None => ClientText.Get(ClientKey.FolderNoChange), FolderStateOutcome.StopSync => ClientText.Get(ClientKey.FolderKeepBoth),
        FolderStateOutcome.RemovePc => ClientText.Format(ClientKey.FolderRecycleDevice, device, bin),
        FolderStateOutcome.RemoveDropbox => string.Join(' ', ClientText.Format(ClientKey.FolderRemoveDropbox, device, PathNames.Name(path)), ClientText.Get(ClientKey.CheckDeletedFiles)),
        FolderStateOutcome.CopyToPc => ClientText.Format(ClientKey.FolderCopyDropbox, device), FolderStateOutcome.CopyToDropbox => ClientText.Format(ClientKey.FolderCopyDevice, device),
        FolderStateOutcome.SyncAgain => ClientText.Get(ClientKey.FolderRejoin), _ => throw Unusable(ApiResult.Malformed) };

    /// <summary>A previewed row's file count and size, labelled current, last known or not known; a removal says that it takes ignored files too.</summary>
    public static string Counts(FolderStateOutcome info)
    {
        var counts = info.Files is >= 0 && info.Bytes is >= 0 ? ClientText.Format(info.Files == 1 ? ClientKey.FolderOneFile : ClientKey.FolderCounts, info.Files, ClientText.FormatSize((ulong)info.Bytes.Value)) : null;
        var text = counts == null || info.Counts == FolderStateOutcome.NotKnown ? ClientText.Get(ClientKey.FolderUnknown)
            : info.Counts == FolderStateOutcome.LastKnown ? ClientText.Format(ClientKey.FolderLastKnown, counts) : counts;
        if (info.Outcome is not (FolderStateOutcome.RemoveDropbox or FolderStateOutcome.RemovePc)) return text;
        if (counts == null || info.Counts == FolderStateOutcome.NotKnown) return ClientText.Get(ClientKey.AnyCopyWithIgnored);
        // The text for the last known number has no form for one file.
        var removed = info.Counts == FolderStateOutcome.LastKnown && info.Files != 1 ? ClientText.Format(ClientKey.FolderLastKnownFiles, info.Files!, ClientText.FormatSize((ulong)info.Bytes!.Value))
            : ClientText.Format(ClientKey.FolderRemovalCounts, text);
        return string.Join(' ', removed, ClientText.Get(ClientKey.IgnoredInside));
    }

    /// <summary>What still waits to sync when the row stops sync, and one line per nested rule or removal it replaces.</summary>
    public static string Replaces(FolderStateOutcome info) =>
        string.Join(Environment.NewLine, info.Replaced.Select(p => ClientText.Format(ClientKey.FolderReplaced, p)).Prepend(info.Waiting()).OfType<string>());

    /// <summary>The same, and that a removal comes after the sync with the warning for that time.</summary>
    public static string Nested(FolderStateOutcome info)
    {
        ClientKey[] after = info.SyncsFirst() ? [ClientKey.FolderSyncsFirst, ClientKey.FolderLeaveUnchanged] : [];
        return string.Join(Environment.NewLine, after.Select(key => ClientText.Get(key)).Prepend(Replaces(info)).Where(line => line.Length != 0));
    }

    /// <summary>Why the host did not admit a notice row, or null for an outcome it plans.</summary>
    public static string? Refusal(string outcome, string device) =>
        outcome == NoticeActionResult.Changed ? ClientText.Get(ClientKey.NoticeChanged) : outcome == NoticeActionResult.OnPc ? ClientText.Format(ClientKey.NoticeOnDevice, device) : null;

    /// <summary>The failure of a preview that does not answer what was asked: our sentence for the screen, and the <paramref name="cause"/> for the log.</summary>
    internal static InvalidDataException Unusable(string cause) => new(Text.Get(TextKey.RequestFailed), new InvalidDataException(cause));
}
