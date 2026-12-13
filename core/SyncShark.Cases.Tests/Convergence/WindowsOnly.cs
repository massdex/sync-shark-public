using SyncShark.Core.Tests.Fakes;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>The tag for rows that need Windows: NTFS links and ACLs, share-mode locks, Cloud Files residency, the shell bin,
/// removable volumes and Windows file names. Another platform's runner skips a tagged row with this reason; Windows checks its required device capabilities at run time.</summary>
public static class WindowsOnly
{
    /// <summary>Why the row needs Windows, or null for a portable row.</summary>
    public static string? Reason(CaseRow row) => Tags(row) is { Count: > 0 } tags ? string.Join(", ", tags) : null;

    /// <summary>Stable capability tags used by the exporter and the platform runners.</summary>
    public static List<string> Tags(CaseRow row)
    {
        var tags = new HashSet<string>(StringComparer.Ordinal);
        if (row.Random?.Family == RandomFamily.OnlineOnly) tags.Add("online_only");
        if (row.RemovableVolumeOnly) tags.Add("removable_volume");
        if (row.Expected.SelectMany(e => e.Notices).Any(n => n.Cause == TextKey.FailNameForbidden && n.Path != null && !PathNames.IsWindowsTransferPath(n.Path))) tags.Add("windows_filename");
        foreach (var entry in row.Setup.PcTree.Concat(row.Setup.Pairs.SelectMany(p => p.RemoteTree)).Concat(row.Expected.SelectMany(e => e.PcTree.Concat(e.RemoteTree))))
            Tag(entry.Access, tags);
        foreach (var step in row.Steps)
            switch (step)
            {
                case Stimulus s: Op(s, tags);
                    break;
                case DuringDownload d: Op(d.Edit, tags);
                    break;
                case InjectFault i:
                    if (i.Fault.Kind == FaultKind.AccessDenied) tags.Add("acl");
                    if (i.Fault.Kind == FaultKind.FileInUse) tags.Add("open_file_sharing");
                    if (i.OnFire is { } f) Op(f, tags);
                    break;
                case CreateJunction: tags.Add("junction"); break;
                case KillAfterRecycle: tags.Add("kill_after_recycle"); break;
                case TrimBin t: tags.Add("bin_trim"); foreach (var bin in t.Entries) Tag(bin.Entry.Access, tags);
                    break;
                case AddPair a:
                    foreach (var entry in a.Configuration.RemoteTree) Tag(entry.Access, tags);
                    break;
            }

        return [.. tags.OrderBy(t => t, StringComparer.Ordinal)];
    }

    private static void Op(Stimulus stimulus, HashSet<string> tags)
    {
        switch (stimulus.Operation)
        {
            case StimulusKind.OpenFile or StimulusKind.FreeSpace or StimulusKind.KeepOnPc or StimulusKind.Reset or StimulusKind.RegistrationLoss:
                tags.Add("online_only"); break;
            case StimulusKind.OpenInUse or StimulusKind.CloseInUse: tags.Add("open_file_sharing"); break;
            case StimulusKind.HardLink: tags.Add("hard_link"); break;
            case StimulusKind.CreateReparseLink: tags.Add("reparse_point"); break;
            case StimulusKind.CreatePlaceholder: tags.Add("placeholder"); break;
        }
    }

    private static void Tag(EntryAccess access, HashSet<string> tags)
    {
        if (access == EntryAccess.ReparseLink) tags.Add("reparse_point");
        if (access == EntryAccess.Placeholder) tags.Add("placeholder");
        if (access == EntryAccess.Unreadable) tags.Add("unreadable");
    }
}
