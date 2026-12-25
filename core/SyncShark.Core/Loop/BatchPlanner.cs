using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;

namespace SyncShark.Core.Loop;

internal static class BatchPlanner
{
    private static bool Unread(ItemRow r) => r.Local?.Size == -1 || r.Remote?.Size < 0;
    private static async Task PlanMoves(Actor actor, Db db, PairDef pair, PathScope scope, IReadOnlyList<MoveMatch> moves, Dictionary<string,ItemRow> rows, List<Step> steps, Dictionary<string,string> notes, CancellationToken ct)
    {
        bool Outside(ItemRow r) => scope.Excludes(r.Path, r.Path, r.Local?.IsFolder ?? r.Remote?.IsFolder ?? false);
        foreach (var group in moves.GroupBy(m => m.From.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            bool twice = group.Select(m => m.MovedOn).Distinct().Count() > 1;
            var ordered = group.OrderBy(m => m.To.Key, StringComparer.Ordinal).ToArray();
            foreach (var m in ordered)
            {
                using var planning=PairActivitySlot.Current.Value?.At(PairActivityKind.Compare,m.From.Path);
                if (!rows.ContainsKey(m.To.Key) || Outside(m.From) || Unread(m.From) || Unread(m.To)) continue;
                var (move, note) = Decider.ForMove(m.From, m.To, m.MovedOn, twice);
                // Dropbox and Windows move a folder with its current contents, so one folder move is mirrored only while the other side's subtree is unchanged.
                if (move != null && m.From.Base?.IsFolder == true)
                {
                    // An unusable new name must still reach the paired move refusal, never a deletion.
                    if (move.Op == Op.MoveLocal && !DueBatch.Covered(db, pair, m, ct) && actor.CanName(m.To.Path)) continue;
                    var whole = await actor.MovesWhole(m.From,m.To, m.MovedOn == Side.Local ? Side.Remote : Side.Local, ct);
                    if (whole == null) { rows.Remove(m.From.Key); rows.Remove(m.To.Key); }
                    if (whole != true) continue;
                }
                if (move != null)
                {
                    steps.Add(move);
                    // The move carries the subtree; its rows are decided again once the move is recorded.
                    foreach (var k in rows.Keys.Where(k => PathNames.IsSelfOrUnderKey(k, m.From.Key) || PathNames.IsSelfOrUnderKey(k, m.To.Key)).ToList()) rows.Remove(k);
                }
                else if (note != null && (!twice || m == ordered[0] && ordered[0].To.Key != ordered[^1].To.Key))
                    notes[m.To.Key] = note;
            }
        }
    }
    private static async ValueTask<(bool Online, bool ReadAncestor)> Residency(Db db, PairDef current, ItemRow row, bool owned, CancellationToken ct)
    {
        if (!owned) return (false, false);
        if (row.Local is { IsFolder: false } file)
            return (LocalFacts.IsOnlineOnlyAttributes(file.Cloud) ? !file.Cloud.HasFlag(LocalFacts.Pinned) : file.Cloud.HasFlag(LocalFacts.Unpinned), false);
        if (row.Local != null || row.Remote is not { IsFolder: false }) return (false, false);
        if (current.Rules.NewFilesOnlineOnly) return (true, false);
        return (await db.Observed.PinnedAncestorAsync(current.Id, row.Key, ct) == true, true);
    }
    // An unread item keeps its one notice and waits for its next change, exactly like a locked file; it never starts a Repair.
    private static Step PlanUnread(ItemRow row) => new(Op.Fail, row, Note: row.Local?.Size != -1 ? nameof(TextKey.FailRemoteUnreadable)
        : LocalFacts.IsSkipped(row.LastError) ? row.LastError : nameof(TextKey.FailLocalUnreadable));
    internal static async Task<(bool,bool)> Turn(PairLoop loop, Actor actor, DueBatch batch,
        IRemoteReader reader, RemoteFeed.RemoteFeed remote, bool caught, bool owned, DateTimeOffset now,
        Db db, EngineSettings settings, ILog log, PairActivitySlot activity, CancellationToken ct)
    {
        activity.SetPhase(PairActivityKind.Compare,batch.Rows.Count);
        var rows = batch.Rows.ToDictionary(r => r.Key); var notes = new Dictionary<string,string>();
        var steps = new List<Step>();
        loop.BeginDecisionTrace(batch);
        await PlanMoves(actor, db, batch.Pair, batch.Scope, batch.Moves, rows, steps, notes, ct);
        var inputs = new Dictionary<string,DecideInput>();
        int ancestorReads = 0;
        foreach (var r in rows.Values)
        {
            using var planning=activity.At(PairActivityKind.Compare,r.Path);
            if (r.Remote?.Size == RemoteFacts.NonDownloadable) { steps.Add(new(Op.ExportOnly, r)); continue; }
            var range = batch.Scope.Range(r.Key);
            if (range is { Scanned: false }) continue; // Held until its range is scanned.
            if (Unread(r)) { steps.Add(PlanUnread(r)); continue; }
            var deleted = range is { OneSide: OneSidePolicy.RespectDeletes } && (range.Path.Length == 0 || range.Since != null) &&
                r.Base == null && r.Local != null && r.Remote == null && await db.Observed.IsDeletedNameAsync(batch.Pair.Id, r.Key, ct);
            var (wantOnline, readAncestor) = await Residency(db, batch.Pair, r, owned, ct);
            if (readAncestor) ancestorReads++;
            var input = new DecideInput(r, range, now, null, deleted, null, reader.Clock, settings.CaseRenameSuffix, wantOnline);
            inputs.Add(r.Key, input); steps.Add(Decider.For(input));
        }
        if (ancestorReads != 0) log.Line(LogLine.Of("Stage", nameof(IObservedStore.PinnedAncestorAsync), "", ancestorReads.ToString(System.Globalization.CultureInfo.InvariantCulture), LogLine.EndedOutcome));
        var needs = steps.Where(s => s.Op is Op.NeedHash or Op.NeedDeletion).ToArray();
        if (needs.Length != 0)
        {
            steps.RemoveAll(s => s.Op is Op.NeedHash or Op.NeedDeletion);
            foreach (var p in await actor.PrepareAsync(needs, ct)) { using var planning=activity.At(PairActivityKind.Compare,p.Row.Path); steps.Add(Decider.For(inputs[p.Row.Key] with {LocalHash = p.LocalHash, Deletion = p.Deletion})); }
        }
        for (int i = 0; i < steps.Count; i++)
            if (steps[i].Note == null && notes.TryGetValue(steps[i].Row.Key, out var note)) steps[i] = steps[i] with {Note = note};
        loop.EndDecisionTrace(steps);
        lock(activity) activity.Phase=new(PairActivityKind.Apply,PlannedChanges:steps.Count,ProcessedChanges:0);
        var named = new System.Collections.Concurrent.ConcurrentQueue<ItemRow>(); var held=await actor.RunAsync(steps, remote.CaughtUp && caught, ct, ownedRoot: owned, named: named); await loop.FixNames(actor, named, ct);
        return (steps.Any(s => s.Op == Op.Download && s.Row.Local != null ||
            !held && s.Op == Op.MoveLocal && s.Row.Base?.IsFolder == true),held);
    }
}
