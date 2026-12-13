using SyncShark.Cli.Shared.Api;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;

namespace SyncShark.Host;

// Saves of folder states: I/O before the store transaction, then one transaction.
public sealed partial class Host
{
    /// <summary>One Save of folder states: I/O first, then one store transaction; Preview writes nothing.
    /// Rows with a Notice (all or none) are planned only while admitted, and at Confirm only with the outcome their preview showed; the others report why not.</summary>
    internal async Task<FolderStates> SaveFolders(PairDef pair, IReadOnlyList<FolderStateChange> changes, bool preview, CancellationToken ct, IReadOnlyDictionary<string,string[]>? siblings=null) {
        var rows = changes.Select(c => FolderStatePlan.Parse(c, Settings)).ToArray();
        var notices = rows.Any(row => row.Notice != null);
        if (notices && rows.Any(row => row.Notice == null || !preview && row.Outcome == null)) throw new ArgumentException(nameof(FolderStateChange.Notice));
        var loop = members.GetValueOrDefault(pair.Id)?.Loop;
        var children = new Dictionary<string, IReadOnlyList<string>>(PathNames.Comparer);
        var stored = pair.Rules.ExcludedPaths();
        foreach (var row in rows) {
            var key = PathNames.Key(row.Path);
            if (row.Target == null && !row.Synced) continue;
            if (row.Synced && !pair.Rules.Exclusions.Any(e => PathNames.Key(e.Path) == key))
                foreach (var folder in PathNames.Ancestors(row.Path).Where(a => stored.Covers(PathNames.Key(a))))
                    if (!children.ContainsKey(folder)) children.Add(folder, await ScopeChildren(pair,folder,preview,siblings,ct));
            // Kept on the PC must hold the bytes: download online-only files first so a failed read refuses the entire Save.
#if WINDOWS
            if (!preview && row.Target == Kept.Local) await (loop ?? BindingFor(pair).Entry).MaterializeAsync(ct, row.Path);
#endif
        }
        // Prove clean baselines and one-step removals after preparation, with no intervening await. Unproven paths go item by item.
        var probed = rows.Where(row => !preview && row.Target != null && !stored.Covers(PathNames.Key(row.Path))).Select(row => row.Path).ToArray();
        var caught = new HashSet<string>(loop == null ? [] : (await loop.CaughtUpAsync(probed, ct)).Select(PathNames.Key), PathNames.Comparer);
        var facts = new FolderStatePlan.Facts(caught, folder => children.GetValueOrDefault(folder) ?? []);
        var now = Settings.Clock.GetUtcNow();
        var keys = notices ? rows.Select(row => PathNames.Key(row.Path)) : null;
        if (preview) {
            var outcomes = Store!.Pairs.Lookup(pair.Id, (find, visible, load) => {
                if (keys != null) load(keys);
                return new FolderStatePlan(pair, find, now).Apply(rows, facts, notices ? Admission(pair, visible) : null).Rows;
            });
            return new(outcomes.Select(o => WithCounts(pair, o)).ToArray(), pair.Rules, children.Count==0 ? null : children.ToDictionary(p=>p.Key,p=>p.Value.ToArray(),PathNames.Comparer));
        }
        var (rules, result) = await Store!.Pairs.SaveRulesAsync(pair.Id, keys, (def, find, visible) => {
            var admit = notices ? Previewed(def, find, visible, now, rows, facts) : null;
            var (next, effects, outcomes) = new FolderStatePlan(def, find, now).Apply(rows, facts, admit);
            if(!notices && rows.Where((r,i)=>r.Outcome!=null && r.Outcome!=outcomes[i].Outcome).Any()) throw new InvalidDataException(ApiResult.Stale);
            return (next, effects, (next, outcomes));
        }, ct);
        loop?.RulesSaved(rules, rules.Removals.Where(r => caught.Contains(PathNames.Key(r.Path))));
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
        var scope = new PathScope(pair, new DriveInfo(Path.GetPathRoot(pair.LocalRoot)!).DriveType);
        return (row, item, derived) => {
            if (item == null) return NoticeActionResult.Changed;
            var reason = NoticeActions.Derived(row.Notice!) ? derived : scope.HidesKey(Side.Local, item.Key) ? null : visible(row.Path)?.LastError?.Split('\t')[0];
            if (reason != row.Notice) return NoticeActionResult.Changed;
            return row.Target == Kept.Remote && item.Local != null ? NoticeActionResult.OnPc : null;
        };
    }
    /// <summary>The Confirm reply of a notice Save: a count per outcome word and the first row not done.</summary>
    internal static NoticeActionResult NoticeResult(IReadOnlyList<FolderStateOutcome> rows) {
        static string Word(FolderStateOutcome row) => row.Outcome == NoticeActionResult.Changed || row.Outcome == NoticeActionResult.OnPc ? row.Outcome : NoticeActionResult.Done;
        return NoticeActionResult.Of(rows.Select(Word));
    }
    // Counts come from Sync Shark's records: the side a removal empties, the side a copy reads, otherwise the PC side.
    private FolderStateOutcome WithCounts(PairDef pair, FolderStateOutcome row) {
        if (row.Counts == FolderStateOutcome.NotKnown) return row;
        var side = row.Outcome is FolderStateOutcome.RemoveDropbox or FolderStateOutcome.CopyToPc ? Side.Remote : Side.Local;
        var (files, bytes) = Store!.Pairs.Counts(pair.Id, PathNames.Key(row.Path), side);
        return row with { Files = files, Bytes = bytes };
    }
    private async Task<IReadOnlyList<string>> ScopeChildren(PairDef pair,string folder,bool preview,IReadOnlyDictionary<string,string[]>? siblings,CancellationToken ct) {
        var expected=siblings?.GetValueOrDefault(folder);
        if(preview && expected!=null) return expected;
        var names=await Children(pair,folder,ct);
        if(!preview && siblings!=null && (expected==null || !names.ToHashSet(PathNames.Comparer).SetEquals(expected))) throw new InvalidDataException(ApiResult.Stale);
        return names;
    }
    private async Task<IReadOnlyList<string>> Children(PairDef pair, string folder, CancellationToken ct) {
        async Task<List<string>> Read(string side,string path) {
            var buffer=new FolderChildPage(false,_=>Task.CompletedTask);
            var result = await ListChildren(side,path,pair,buffer,(name,folder)=>buffer.Add(new(name,folder)),ct,retry:false);
            if(!result.IsOk()) throw new InvalidDataException(result.Reason ?? result.Status);
            return buffer.Rows.Select(r=>r.Name).ToList();
        }
        var sides = await Task.WhenAll(LocalName(folder) is {} local ? Read(OptionKeys.LocalValue,local) : Task.FromResult(new List<string>()), Read(SetExclusion.Remote,folder));
        return sides[0].Union(sides[1],PathNames.Comparer).ToArray();
    }
}
