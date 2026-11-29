namespace Massdex.SyncShark.Engine.Executor;

/// <summary>Notices operations for the executor module: the one owner that raises and closes an issue (section 2.4).</summary>
public sealed class Notices
{
    // Root identity failures belong to pair admission; temporary no-effect failures retain their provider wait.
    internal static ItemFailedException? ItemFailure(PairConfig pair, Exception fault) => fault switch
    {
        ItemFailedException item when item.Disposition != FailureDisposition.TemporaryNoEffect => item,
        ChangedUnderneathException changed when !PathNames.Same(changed.Path, pair.LocalRoot) &&
            !PathNames.Same(changed.Path, pair.DropboxRoot) => new(changed.Path, TextKey.FailChanged, changed),
        PathOccupiedException occupied => new(occupied.Path, TextKey.ClashNameTaken, occupied),
        _ => null
    };

    // Use evidence carried by the failure, not the direction of the planned transfer.
    internal static Side? FailedSide(ItemFailedException error) => error.InnerException switch
    {
        PathOccupiedException { CollidingSide: { } collision } => collision,
        ChangedUnderneathException { FailedSide: { } failed } => failed,
        ChangedUnderneathException { ObservedLocal: not null } => Side.Local,
        _ when error.Move is not null || error.Cause == TextKey.ReadDropboxFailed => Side.Dropbox,
        _ when error.LocalId is not null || error.Holder is not null || error.Cause is TextKey.ReadLocalFailed or
            TextKey.FailLocalInUse or TextKey.FailLocalInUseOrAccessDenied or TextKey.FailLocalNoSpace => Side.Local,
        _ => null
    };

    /// <summary>Raise or refresh one notice; the store keeps an unrelated Failure from displacing a PutBack notice and
    /// lets the newest put-back failure at a path replace its predecessor in the same slot.</summary>
    public Task<Notice?> RaiseAsync(IStore store, string pairId, Notice notice, CancellationToken ct, Notice? replacing = null) =>
        store.SaveNoticeAsync(pairId, notice, ct, replacing);

    /// <summary>Close one ordinary notice only when the exact reviewed identity still matches the stored row. A PutBack notice and a Recycle Bin
    /// warning are never closed here: each is the warning for a copy outside the pair, so only its own Retry or a later change of the same
    /// identified item settles it.</summary>
    public Task<bool> CloseAsync(IStore store, string pairId, Notice expected, CancellationToken ct, Func<bool>? free = null) =>
        expected.Kind == NoticeKind.PutBack || expected.Cause == TextKey.RecycleUnchecked ? Task.FromResult(false) : store.CloseNoticeAsync(pairId, expected, ct, free);

    // An unresolved effect only positive settlement releases: an in-flight move or an explicit unknown Dropbox outcome
    // is never retired by an ordinary comparison or a Repair scan, whatever evidence either holds.
    public static bool RequiresPositiveSettlement(Notice notice) => notice.Subject.Move != null || notice.Cause is TextKey.FailDropboxDeleteJobInvalid or TextKey.FailDropboxOutcomeUnknown;

    /// <summary>A never-synced KEEP rule is a path rule only: when its item is gone from that path, raise one Failure asking
    /// for an exclusion at the new place; close it when the item is back or the rule is gone. One probe per rule, and one of
    /// its folder when the item reads absent.</summary>
    public static async Task CheckKeepRulesAsync(PairConfig pair, ISide local, ISide dropbox, IStore store, CancellationToken ct)
    {
        var open = new List<Notice>();
        await foreach (var n in store.NoticesAsync(pair.PairId, ct)) if (n.Cause == TextKey.KeepRuleItemMissing) open.Add(n);
        // A rule riding a synced ancestor's row (nonempty tail) never synced its own item either; probe it on its configured side.
        foreach (var rule in pair.Exclusions.Where(e => e.Keep && (e.KeptBy is null || e.KeptBy is { Tail.Length: > 0 } leg && e.Side == leg.Origin)))
        {
            var side = rule.Side == Side.Local ? local : dropbox;
            var raised = open.Find(n => n.Subject.Incoming == rule.Side && PathNames.Same(n.Path, rule.Path));
            if (raised != null) open.Remove(raised);
            Entry? at;
            var parent = PathNames.Parent(rule.Path);
            try
            {
                at = await side.ReadOneAsync(rule.Path, ct);
                // Absence is evidence only inside a folder that reads present: a side or branch that reads wholly missing proves
                // nothing about this item. A top-level rule's folder is the pair root, read by no extra probe.
                if (at == null && raised == null && parent.Length != 0 && await side.ReadOneAsync(parent, ct) is not { IsFolder: true, Skip: null }) continue;
            }
            catch (Exception e) when (e is ItemFailedException or IOException or ChangedUnderneathException) { continue; } // Unread is not absent.
            if (at != null && raised != null) await store.CloseNoticeAsync(pair.PairId, raised, ct);
            if (at == null && raised == null)
                await store.SaveNoticeAsync(pair.PairId, new(0, NoticeKind.Failure, TextKey.KeepRuleItemMissing, rule.Path, new([], rule.Side), DateTimeOffset.UtcNow, false), ct);
        }
        foreach (var orphan in open) await store.CloseNoticeAsync(pair.PairId, orphan, ct); // Its rule was removed or now rides a synced row.
    }
}
