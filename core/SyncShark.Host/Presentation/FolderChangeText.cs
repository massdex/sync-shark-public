using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// The words of a folder change: each folder state, a previewed row's effect, counts and replaced rules, and why a row was not done.
/// <c>device</c> is the client's word for its own side (PC, phone).
/// </summary>
public static class FolderChangeText
{
    /// <summary>The words for a folder state.</summary>
    public static string StateName(string state, string device, ClientKey service = ClientKey.Dropbox) => state switch {
        FolderStateChange.Synced => ClientText.Get(ClientKey.FolderSynced), FolderStateChange.PcOnly => ClientText.Format(ClientKey.FolderDeviceOnly, device),
        FolderStateChange.DropboxOnly => ClientText.Get(ClientKey.FolderDropboxOnly, service), FolderStateChange.NotSynced => ClientText.Get(ClientKey.FolderNotSynced),
        _ => throw Unusable(ApiResult.Malformed) };

    /// <summary>What a previewed outcome does with the item at <paramref name="path"/>; empty for none, because a sync can still remove a copy later.</summary>
    public static string Explanation(string outcome, string path, string device, ClientKey service = ClientKey.Dropbox) => outcome switch {
        FolderStateOutcome.None => string.Empty, FolderStateOutcome.StopSync => ClientText.Get(ClientKey.FolderKeepBoth),
        FolderStateOutcome.RemovePc => string.Format(ClientText.Get(ClientKey.FolderRecycleDevice, service), device, PathNames.Name(path)),
        FolderStateOutcome.RemoveDropbox => service == ClientKey.GoogleDrive ? ClientText.Get(ClientKey.DriveRemoveFolder) : string.Join(' ', ClientText.Format(ClientKey.FolderRemoveDropbox, device, PathNames.Name(path)), ClientText.Get(ClientKey.CheckDeletedFiles)),
        FolderStateOutcome.CopyToPc => string.Format(ClientText.Get(ClientKey.FolderCopyDropbox, service), device),
        FolderStateOutcome.CopyToDropbox => ClientText.Format(service == ClientKey.GoogleDrive ? ClientKey.DriveCopyDevice : ClientKey.FolderCopyDevice, device),
        FolderStateOutcome.SyncAgain => ClientText.Get(ClientKey.FolderRejoin), _ => throw Unusable(ApiResult.Malformed) };

    /// <summary>The file count and size of a previewed row that removes or copies, labelled current, last known or not known; empty for any other. A removal says that it takes ignored files too.</summary>
    public static string Counts(FolderStateOutcome info, ClientKey service = ClientKey.Dropbox)
    {
        if (service == ClientKey.GoogleDrive && info.Outcome == FolderStateOutcome.RemoveDropbox) return string.Empty;
        bool removes = info.Outcome is FolderStateOutcome.RemoveDropbox or FolderStateOutcome.RemovePc, last = info.Counts == FolderStateOutcome.LastKnown;
        if (!removes && info.Outcome is not (FolderStateOutcome.CopyToPc or FolderStateOutcome.CopyToDropbox)) return string.Empty;
        if (info is not { Files: {} files, Bytes: {} bytes }) return ClientText.Get(removes ? ClientKey.AnyCopyWithIgnored : ClientKey.FolderUnknown);
        var size = ClientText.FormatSize((ulong)bytes);
        var text = ClientText.Format(files == 1 ? ClientKey.FolderOneFile : ClientKey.FolderCounts, files, size);
        if (last) text = ClientText.Format(ClientKey.FolderLastKnown, text);
        if (!removes) return text;
        // The text for the last known number has no form for one file.
        var removed = last && files != 1 ? ClientText.Format(ClientKey.FolderLastKnownFiles, files, size) : ClientText.Format(ClientKey.FolderRemovalCounts, text);
        return string.Join(' ', removed, ClientText.Get(ClientKey.IgnoredInside));
    }

    /// <summary>What still waits to sync when the row stops sync, and one line per nested rule or removal it replaces.</summary>
    public static string Replaces(FolderStateOutcome info) =>
        string.Join(Environment.NewLine, info.Replaced.Select(p => ClientText.Format(ClientKey.FolderReplaced, p)).Prepend(info.Waiting()).OfType<string>());

    /// <summary>The same, and that a removal comes after the sync with the warning for that time, or what
    /// happens to the files of a one-side folder that is ticked again.</summary>
    public static string Nested(FolderStateOutcome info) => Nested(info, ClientKey.Dropbox);

    /// <summary>The preview hint for the pair's service.</summary>
    public static string Nested(FolderStateOutcome info, ClientKey service)
    {
        string[] after = info.SyncsFirst() && !(service == ClientKey.GoogleDrive && info.State == FolderStateChange.PcOnly) ? [Text.Get(TextKey.FolderSyncsFirst), Text.Get(TextKey.FolderLeaveUnchanged)]
            : info is { Outcome: FolderStateOutcome.CopyToPc or FolderStateOutcome.CopyToDropbox } ? [FirstSyncChoice.KeepEffect(DeviceWords.Device, service), ClientText.Get(ClientKey.FirstSyncNewestEffect, service)] : [];
        return string.Join(Environment.NewLine, after.Prepend(Replaces(info)).Where(line => line.Length != 0));
    }

    /// <summary>Why the host did not admit a notice row, or null for an outcome it plans.</summary>
    public static string? Refusal(string outcome, string device) =>
        outcome == NoticeActionResult.Changed ? ClientText.Get(ClientKey.NoticeChanged) : outcome == NoticeActionResult.OnPc ? ClientText.Format(ClientKey.NoticeOnDevice, device) : null;

    /// <summary>The failure of a preview that does not answer what was asked: our sentence for the screen, and the <paramref name="cause"/> for the log.</summary>
    internal static InvalidDataException Unusable(string cause) => new(Text.Get(TextKey.RequestFailed), new InvalidDataException(cause));
}
