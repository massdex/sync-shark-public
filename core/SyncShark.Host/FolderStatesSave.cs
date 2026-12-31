using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;

namespace SyncShark.Host;

// Saves of folder states: listings and marks first, without the host's gate, then one store transaction under it.
internal sealed class FolderStatesSave(Host host)
{
    /// <summary>What a Save needs that takes long: the listings of the folders it splits, and the marks on the online-only files it keeps on this device.
    /// It runs without the gate, so that Pause, Cancel and the other pairs' commands go on meanwhile.</summary>
    internal async Task<(FolderStatePlan.Row[] Rows, Dictionary<string, IReadOnlyList<string>> Children)> Prepare(PairDef pair, IReadOnlyList<FolderStateChange> changes, bool preview,
        IReadOnlyDictionary<string,string[]>? siblings, CancellationToken ct) {
        var rows = changes.Select(c => FolderStatePlan.Parse(c, host.Settings)).ToArray();
        if (rows.Any(row => row.Notice != null) && rows.Any(row => row.Notice == null || !preview && row.Outcome == null)) throw new ArgumentException(nameof(FolderStateChange.Notice));
        var children = new Dictionary<string, IReadOnlyList<string>>(PathNames.Comparer);
        var stored = pair.Rules.ExcludedPaths();
        foreach (var row in rows) {
            if (row.Target == null && !row.Synced) continue;
            if (row.Synced)
                foreach (var folder in PathNames.Ancestors(row.Path).Where(a => stored.Covers(PathNames.Key(a))))
                    if (!children.ContainsKey(folder)) children.Add(folder, await ScopeChildren(pair,folder,preview,siblings,ct));
#if WINDOWS
            if (!preview && row.Target == Kept.Local) await KeepOnPc(pair, stored, row.Path, ct);
#endif
        }
        return (rows, children);
    }
#if WINDOWS
    // What only the PC will keep has to be on the PC: each online-only file gets the mark that Explorer sets, and the pair's next turn downloads
    // it like any other. A file that takes no mark stays in Dropbox too, because a removal never takes the only full copy.
    private async Task KeepOnPc(PairDef pair, PrefixSet leftOut, string folder, CancellationToken ct) {
        var loop = await host.LoopFor(pair, ct);
        await foreach (var path in Render.OnlineOnlyFiles(host.Store!, pair, folder, ct)) {
            if (leftOut.Covers(PathNames.Key(path))) continue; // Nothing syncs there, so no turn would download it.
            var outcome = nameof(Outcome.Done);
            try { loop.Pin(path, true); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) { outcome = e.GetType().Name; }
            LogFiles.Result(nameof(KeepOnPc), outcome, path, pair.Id);
        }
    }
#endif
    /// <summary>One Save of prepared folder states in one store transaction; Preview writes nothing. The pair has the exclusions it was prepared with.
    /// Rows with a Notice (all or none) are planned only while admitted, and at Confirm only with the outcome their preview showed; the others report why not.</summary>
    internal async Task<FolderStates> Save(PairDef pair, FolderStatePlan.Row[] rows, Dictionary<string, IReadOnlyList<string>> children, bool preview, CancellationToken ct) {
        var notices = rows.Any(row => row.Notice != null);
        var loop = host.Loop(pair.Id);
        var stored = pair.Rules.ExcludedPaths();
        // Prove clean baselines and one-step removals after preparation, with no intervening await. Unproven paths go item by item.
        var probed = rows.Where(row => !preview && row.Target != null && !stored.Covers(PathNames.Key(row.Path))).Select(row => row.Path).ToArray();
        var caught = new HashSet<string>(((loop == null ? null : await loop.CaughtUpAsync(probed, ct)) ?? []).Select(PathNames.Key), StringComparer.Ordinal);
        var now = host.Settings.Clock.GetUtcNow();
        var inSync = caught.Count == 0 ? caught : caught.Except(host.Store!.Pairs.StillToSync(pair.Id, caught)).ToHashSet(StringComparer.Ordinal);
        var facts = new FolderStatePlan.Facts(caught, inSync, folder => children.GetValueOrDefault(folder) ?? []);
        var keys = notices ? rows.Select(row => PathNames.Key(row.Path)) : null;
        if (preview) {
            var outcomes = host.Store!.Pairs.Lookup(pair.Id, (find, visible, load) => {
                if (keys != null) load(keys);
                return new FolderStatePlan(pair, find, now).Apply(rows, facts, notices ? Admission(pair, visible) : null).Rows;
            });
            var counted = outcomes.Select(o => WithCounts(pair, o)).ToArray();
            return new(notices ? counted : WithWaits(pair, stored, counted), pair.Rules, children.Count==0 ? null : children.ToDictionary(p=>p.Key,p=>p.Value.ToArray(),PathNames.Comparer));
        }
        var (rules, result) = await host.Store!.Pairs.SaveRulesAsync(pair.Id, keys, (def, find, visible) => {
            var admit = notices ? Previewed(def, find, visible, now, rows, facts) : null;
            var (next, effects, outcomes) = new FolderStatePlan(def, find, now).Apply(rows, facts, admit);
            if(!notices && rows.Where((r,i)=>r.Outcome!=null && r.Outcome!=outcomes[i].Outcome).Any()) throw new InvalidDataException(ApiResult.Stale);
            return (next, effects, (Rules: next, Rows: outcomes));
        }, ct, saved => {
            inSync.ExceptWith(saved.Rows.Where(o => o.Replaced.Count != 0).Select(o => PathNames.Key(o.Path))); // Nothing was observed under a rule this Save replaced.
            loop?.RulesSaved(saved.Rules, saved.Rules.Removals.Where(r => r.Started && inSync.Contains(PathNames.Key(r.Path))));
        });
        return new(result, rules);
    }
    // A notice Confirm also refuses a row whose planned outcome is no longer the previewed one; the Save is then planned without it.
    private static Func<FolderStatePlan.Row, ItemRow?, string?, string?> Previewed(PairDef def, Func<string, ItemRow?> find, Func<string, ItemRow?> visible,
        DateTimeOffset now, FolderStatePlan.Row[] rows, FolderStatePlan.Facts facts) {
        var admitted = Admission(def, visible);
        var planned = new FolderStatePlan(def, find, now).Apply(rows, facts, admitted).Rows;
        var changed = rows.Where((row, i) => planned[i].Outcome != row.Outcome).ToHashSet();
        return (row, item, derived) => admitted(row, item, derived) ?? (changed.Contains(row) ? NoticeActionResult.Changed : null);
    }
    private static Func<FolderStatePlan.Row, ItemRow?, string?, string?> Admission(PairDef pair, Func<string, ItemRow?> visible) {
        var scope = new PathScope(pair);
        return (row, item, derived) => {
            if (item == null) return NoticeActionResult.Changed;
            var reason = NoticeActions.Derived(row.Notice!) ? derived : scope.HidesKey(Side.Local, item.Key) ? null : SavedNotice.Read(visible(row.Path)?.LastError).Reason;
            if (reason != row.Notice) return NoticeActionResult.Changed;
            return row.Target == Kept.Remote && item.Local != null ? NoticeActionResult.OnPc : null;
        };
    }
    /// <summary>The Confirm reply of a notice Save: a count per outcome word and the first row not done.</summary>
    internal static string Word(FolderStateOutcome row) => row.Outcome == NoticeActionResult.Changed || row.Outcome == NoticeActionResult.OnPc ? row.Outcome : NoticeActionResult.Done;
    // Only a removal or a copy gets a number: what Sync Shark recorded on the side that it empties or reads.
    private FolderStateOutcome WithCounts(PairDef pair, FolderStateOutcome row) {
        Side? side = row.Outcome switch { FolderStateOutcome.RemovePc or FolderStateOutcome.CopyToDropbox => Side.Local, FolderStateOutcome.RemoveDropbox or FolderStateOutcome.CopyToPc => Side.Remote, _ => null };
        if (side == null || row.Counts == FolderStateOutcome.NotKnown) return row;
        var (files, bytes) = host.Store!.Pairs.Counts(pair.Id, PathNames.Key(row.Path), side.Value);
        return row with { Files = files, Bytes = bytes };
    }
    // Each folder whose sync this Save stops says what in it still waits to sync.
    private FolderStateOutcome[] WithWaits(PairDef pair, PrefixSet leftOut, FolderStateOutcome[] rows) {
        bool Stops(FolderStateOutcome row) => row.State != FolderStateChange.Synced && !leftOut.Covers(PathNames.Key(row.Path));
        var waits = new Queue<(long ToPc, long ToDropbox)>(host.Store!.Pairs.Waits(pair, rows.Where(Stops).Select(row => PathNames.Key(row.Path))));
        return [.. rows.Select(row => Stops(row) && waits.Dequeue() is var (toPc, toDropbox) && toPc + toDropbox != 0 ? row with { ToPc = toPc, ToDropbox = toDropbox } : row)];
    }
    private async Task<IReadOnlyList<string>> ScopeChildren(PairDef pair,string folder,bool preview,IReadOnlyDictionary<string,string[]>? siblings,CancellationToken ct) {
        var expected=siblings?.GetValueOrDefault(folder);
        // A client's tree leaves out the names that several Google Drive items share, so for such a pair the preview lists what the Save will compare with.
        if(preview && expected!=null && pair.Provider!=PairDef.GoogleDrive) return expected;
        var names=await Children(pair,folder,ct);
        if(!preview && siblings!=null && (expected==null || !names.ToHashSet(PathNames.Comparer).SetEquals(expected))) throw new InvalidDataException(ApiResult.Stale);
        return names;
    }
    private async Task<IReadOnlyList<string>> Children(PairDef pair, string folder, CancellationToken ct) {
        async Task<List<string>> Read(string side,string path) {
            var buffer=new FolderChildPage(false,_=>Task.CompletedTask);
            var result = await PairChildren.ListChildren(host.RootReader,side,path,pair,buffer,(name,folder)=>buffer.Add(new(name,folder)),ct,retry:false,files:host.LocalFiles,shared:true);
            if(!result.IsOk()) throw new InvalidDataException(result.Reason ?? result.Status);
            return buffer.Rows.Select(r=>r.Name).ToList();
        }
        var sides = await Task.WhenAll(host.LocalName(folder) is {} local ? Read(OptionKeys.LocalValue,PathNames.Composed(local)) : Task.FromResult(new List<string>()), Read(SetExclusion.Remote,folder));
        return sides[0].Union(sides[1],PathNames.Comparer).ToArray();
    }
}
