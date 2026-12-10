using SyncShark.Core.Tests.Fakes;
using static SyncShark.Core.Tests.Convergence.StimulusKind;

namespace SyncShark.Core.Tests.Convergence;

/// <summary>The tag for rows that need Windows: NTFS links and ACLs, share-mode locks, Cloud Files residency, the shell bin,
/// removable volumes and Windows file names. Another platform's runner skips a tagged row with this reason; Windows runs every row.</summary>
public static class WindowsOnly
{
    /// <summary>Why the row needs Windows, or null when every platform runs it.</summary>
    public static string? Reason(CaseRow row)
    {
        if (row.RemovableVolumeOnly) return "removable volume";
        if (row.Random?.Family == RandomFamily.OnlineOnly) return "Windows placeholder residency";
        if (row.Expected.SelectMany(e => e.Notices).Any(n => n.Cause == TextKey.FailNameForbidden && n.Path != null && !PathNames.IsWindowsTransferPath(n.Path)))
            return "Windows-only filename restriction";
        var reasons = row.Steps.Select(s => s switch {
            CreateJunction => "junction", TrimBin => "Windows bin trim",
            KillAfterRecycle => "stop between recycle and install", // shortcut: the fixture's name denial cannot split recycle from install off Windows; add a fixture hook when Android needs this row
            Stimulus { Operation: HardLink or OpenInUse or CloseInUse or CreateReparseLink or CreatePlaceholder or FreeSpace or KeepOnPc or OpenFile or RegistrationLoss or Reset } x => x.Operation.ToString(),
            InjectFault { Fault.Kind: FaultKind.FileInUse } => "Windows open file sharing",
            InjectFault { Fault.Kind: FaultKind.AccessDenied } => "Windows ACL denial",
            _ => null }).Where(s => s != null).ToList();
        foreach (var e in row.Setup.PcTree.Where(e => e.Access != EntryAccess.Normal)) reasons.Add(e.Access == EntryAccess.Unreadable ? "Windows metadata ACL" : e.Access.ToString());
        return reasons.Count == 0 ? null : string.Join(", ", reasons.Distinct());
    }
}
