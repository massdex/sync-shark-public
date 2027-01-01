using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

internal static class BatchPlanner
{
    private static bool Unread(ItemRow r) => r.Local?.Size == -1 || r.Remote?.Size < 0;
    // One function: the moves are decided in order, and each one that stands closes its names, through one shared set, to the moves after it and to the rest of the turn.
    private static async Task PlanMoves(Actor actor, Db db, PairDef pair, PathScope scope, IReadOnlyList<MoveMatch> moves, HashSet<string> keys, List<Step> steps, Dictionary<string,string> notes, CancellationToken ct)
    {
        // The old and new names of the moves that stand. A move carries everything at and under both, so those names leave the turn together.
        var carried = new PrefixSet();
        bool Open(string key) => keys.Contains(key) && !carried.Covers(key);
        bool Outside(ItemRow r) => scope.Excludes(r.Path, r.Path, r.Local?.IsFolder ?? r.Remote?.IsFolder ?? false);
        bool Pending(string key) => pair.Rules.FirstSyncs.Select(f => f.Path).Concat(pair.Rules.Removals.Select(r => r.Path)).Any(path => PrefixSet.ResponsibilityOverlaps(key, PathNames.Key(path), true));
        // A folder gets its new name before anything moves into it: in Dropbox and in Windows the first move into a missing folder makes it, and its name is taken.
        var targets = moves.Select(m => m.To.Key).ToHashSet();
        foreach (var group in moves.GroupBy(m => m.From.Key).OrderBy(g => g.Max(m => PathNames.Ancestors(m.To.Key).Count(targets.Contains))).ThenBy(g => g.Key, StringComparer.Ordinal))
        {
            bool twice = group.Select(m => m.MovedOn).Distinct().Count() > 1;
            var ordered = group.OrderBy(m => m.To.Key, StringComparer.Ordinal).ToArray();
            foreach (var m in ordered)
            {
                using var planning=PairActivitySlot.Current.Value?.At(PairActivityKind.Compare,m.From.Path);
                // What goes into a moved folder waits with its old name until that move is recorded; alone, the old name would count as deleted.
                if (carried.CoversAbove(m.To.Key)) carried.Add(m.From.Key);
                if (!Open(m.To.Key)) continue;
                var (move, note) = Outside(m.From) || Unread(m.From) || Unread(m.To) ? default : Decider.ForMove(m.From, m.To, m.MovedOn, twice);
                // Dropbox and Windows move a folder with its current contents, so one folder move is mirrored only while the other side's subtree is unchanged;
                // one renamed here also takes along what Dropbox added or edited in it, unless a first sync or a removal is pending on either name.
                if (move != null && m.From.Base?.IsFolder == true && !m.Waits)
                {
                    string? told = null;
                    Func<bool>? carries = move.Op == Op.MoveRemote && m.From is { Base.RemoteId: { Length: > 0 } id, Remote: { IsFolder: true } there } && there.Id == id && !Pending(m.From.Key) && !Pending(m.To.Key)
                        ? () =>
                        {
                            var edited = DueBatch.Carries(db, pair, m, ct);
                            if (edited == true) told = SavedNotice.Of(nameof(TextKey.InfoFolderMovedEdited), m.From.Path);
                            return edited != null;
                        } : null;
                    // An unusable new name must still reach the paired move refusal, never a deletion.
                    bool? whole = move.Op == Op.MoveLocal && !DueBatch.Covered(db, pair, m, ct) && actor.CanName(m.To.Path) ? false
                        : await actor.MovesWhole(m.From,m.To, m.MovedOn == Side.Local ? Side.Remote : Side.Local, ct, carries);
                    if (whole == null) { keys.Remove(m.From.Key); keys.Remove(m.To.Key); }
                    move = whole == true ? move with { Note = told } : null;
                }
                // The one place that decides whether a move stands also gives its names their wait, or ends it once the old name is due.
                if (move != null ? m.Waits : m.From.Base?.IsFolder == true && Open(m.From.Key))
                    await DueBatch.Wait(db, pair.Id, m, move != null, ct);
                if (move != null)
                {
                    if (!m.Waits) steps.Add(move);
                    // The move carries the subtree; its rows are decided again once the move is recorded.
                    carried.Add(m.From.Key);
                    carried.Add(m.To.Key);
                }
                else if (note != null && (!twice || m == ordered[0] && ordered[0].To.Key != ordered[^1].To.Key))
                    notes[m.To.Key] = note;
            }
        }
        keys.RemoveWhere(carried.Covers);
    }
    private static async ValueTask<(bool? Online, bool ReadAncestor)> Residency(Db db, PairDef current, ItemRow row, bool? owned, CancellationToken ct)
    {
        if (owned != true) return (owned, false);
        if (row.Local is { IsFolder: false } file)
            return (LocalFacts.IsOnlineOnlyAttributes(file.Cloud) ? !file.Cloud.HasFlag(LocalFacts.Pinned) : file.Cloud.HasFlag(LocalFacts.Unpinned), false);
        if (row.Local != null || row.Remote is not { IsFolder: false }) return (false, false);
        if (current.Rules.NewFilesOnlineOnly) return (true, false);
        return (await db.Observed.PinnedAncestorAsync(current.Id, row.Key, ct) == true, true);
    }
    private static Step Decide(PairActivitySlot.ItemLease item, DecideInput input)
    {
        var step = Decider.For(input);
        item.Explain(step.Reason);
        return step;
    }
    // Unread items that do not wait for a change in Google Drive keep their retry without starting a Repair.
    private static Step PlanUnread(ItemRow row) => new(Op.Fail, row, Note: SavedNotice.OfDrive(row.Remote, row, static r => r.Path)
        ?? (row.Local?.Size != -1 ? nameof(TextKey.FailRemoteUnreadable)
        : SavedNotice.Read(row.LastError).Reason is nameof(TextKey.FailSkipped) or nameof(TextKey.FailLocalUnreadable) ? row.LastError : nameof(TextKey.FailLocalUnreadable)));
    // The new name of a due old name can join their move; only a due row is decided on its own. Known has the keys whose deletion, rename on the PC or folder move the end of the PC's side answers for, or null for all.
    // Returns whether both sides were read up to their ends, and whether a step was held.
    internal static async Task<(bool Judged,bool Held)> Turn(PairLoop loop, Actor actor, DueBatch batch,
        IRemoteReader reader, RemoteFeed.RemoteFeed remote, bool caught, bool owned, DateTimeOffset now,
        Db db, EngineSettings settings, ILog log, PairActivitySlot activity, CancellationToken ct, TimeSpan? unreadDelay = null, HashSet<string>? known = null)
    {
        var keys = batch.Rows.Concat(batch.Moves.Select(m => m.To)).Select(r => r.Key).ToHashSet(); var notes = new Dictionary<string,string>();
        var steps = new List<Step>();
        await PlanMoves(actor, db, batch.Pair, batch.Scope, batch.Moves, keys, steps, notes, ct);
        var inputs = new Dictionary<string,DecideInput>();
        bool? manages = owned;
#if WINDOWS
        if (actor.Covered) manages = null;
#endif
        int ancestorReads = 0; var unread = new List<ItemRow>();
        foreach (var r in batch.Rows.Where(r => keys.Contains(r.Key)))
        {
            using var planning=activity.At(PairActivityKind.Compare,r.Path);
            if (r.Remote?.Size == RemoteFacts.NonDownloadable) { steps.Add(new(Op.ExportOnly, r)); continue; }
            var range = batch.Scope.Range(r.Key);
            if (range is { Scanned: false }) continue; // Held until its range is scanned.
            if (Unread(r)) { unread.Add(r); continue; }
            // The store leaves these out of what is due; one can still come with the old name of a move.
            if (r.Base == null && batch.Scope.StaysAlone(r.Key, r.Local != null, r.Remote != null)) continue;
            // Missing on the side that a waiting removal empties: new on the side that keeps the folder, whatever was saved or chosen before.
            var anew = batch.Scope.Keeps(r);
            if (anew) range = null;
            var deleted = range is { OneSide: OneSidePolicy.RespectDeletes } && (range.Path.Length == 0 || range.Since != null) &&
                r.Base == null && r.Local != null && r.Remote == null && await db.Observed.IsDeletedNameAsync(batch.Pair.Id, r.Key, ct);
            // Keep on PC needs full arrivals and, under an outer pair, the existing online-only files too.
            var keep = (manages == null || owned && r.Local == null) && batch.Scope.Leaves(Side.Remote, r.Key);
            var (wantOnline, readAncestor) = await Residency(db, batch.Pair, r, keep ? false : manages, ct);
            if (readAncestor) ancestorReads++;
            var input = new DecideInput(anew ? r with { Base = null } : r, range, now, null, deleted, null, reader.Clock, settings.CaseRenameSuffix, wantOnline);
            inputs.Add(r.Key, input);
            steps.Add(Decide(planning, input));
        }
        // A file can be read again without a change of its own, so each try looks at the disk before the stored answer counts.
        var read = await actor.ReadAgainAsync(unread, ct);
        steps.AddRange(unread.Where(r => !read.Contains(r.Key)).Select(PlanUnread));
        if (ancestorReads != 0) log.Line(LogLine.Of(LogLine.StageKind, nameof(IObservedStore.PinnedAncestorAsync), "", ancestorReads.ToString(System.Globalization.CultureInfo.InvariantCulture), LogLine.EndedOutcome));
        // A folder deleted in Dropbox decides about the unchanged files in it, unread, whether they are due in this turn or not.
        var leaving = new PrefixSet();
        foreach (var s in steps) if (s is { Op: Op.DeleteLocal, Row: { Local.IsFolder: true, Remote: null, Base: not null } }) leaving.Add(s.Row.Key);
        for (int i = 0; i < steps.Count; i++)
            if (steps[i] is { Op: Op.NeedHash, Row: { Local: { } local, Remote: null, Base: { } saved } row } && leaving.CoversAbove(row.Key) && Decider.LocalChanged(local, saved, null) == false)
                steps[i] = new(Op.DeleteLocal, row);
        var needs = steps.Where(s => s.Op is Op.NeedHash or Op.NeedDeletion).ToArray();
        if (needs.Length != 0)
        {
            steps.RemoveAll(s => s.Op is Op.NeedHash or Op.NeedDeletion);
            foreach (var p in await actor.PrepareAsync(needs, ct))
            {
                using var planning=activity.At(PairActivityKind.Compare,p.Row.Path);
                steps.Add(Decide(planning, inputs[p.Row.Key] with {LocalHash = p.LocalHash, Deletion = p.Deletion}));
            }
        }
        for (int i = 0; i < steps.Count; i++)
            if (steps[i].Note == null && notes.TryGetValue(steps[i].Row.Key, out var note)) steps[i] = steps[i] with {Note = note};
        activity.SetPhase(PairActivityKind.Apply, steps.Count);
        var named = new System.Collections.Concurrent.ConcurrentQueue<ItemRow>(); var judged = remote.CaughtUp && caught; var held=await actor.RunAsync(steps, judged, ct, ownedRoot: owned, named: named, unreadDelay: unreadDelay, planned: batch.Scope, known: known); await loop.FixNames(actor, named, ct);
        return (judged, held);
    }
}
