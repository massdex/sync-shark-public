using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Contracts;

namespace SyncShark.Host.Presentation;

/// <summary>
/// One open pair's folder states: the stored rules and the outcomes staged over them. Staging sends nothing; Save sends the staged rows.
/// States and sides are wire values (<see cref="FolderStateChange"/>; side <c>local</c> or <c>remote</c>).
/// </summary>
public sealed class FolderDraft
{
    private readonly Dictionary<string, string> staged = new(PathNames.Comparer);
    private Dictionary<string, string> stored = new(PathNames.Comparer);
    private Dictionary<string, int[]> below = new(PathNames.Comparer);
    private HashSet<string> removing = new(PathNames.Comparer);

    private Dictionary<string, int[]>? stagedBelow;
    internal HashSet<string> Returned { get; set; } = new(PathNames.Comparer);

    // The place of each state in the counts of a folder's contents.
    private static readonly string[] States = [FolderStateChange.Synced, FolderStateChange.PcOnly, FolderStateChange.DropboxOnly, FolderStateChange.NotSynced];

    /// <summary>The staged outcome of each changed folder.</summary>
    public IReadOnlyDictionary<string, string> Staged => staged;

    // Parents first, whatever was clicked first.
    internal IEnumerable<KeyValuePair<string, string>> InOrder => ParentsFirst(staged, row => row.Key);

    /// <summary>
    /// Indexes a pair's stored rules in one pass: each folder's state, how many ruled folders of each state lie below each folder, and the
    /// ruled paths in rule order (a repeated path keeps its first rule).
    /// </summary>
    public static (Dictionary<string, string> States, Dictionary<string, int[]> Below, List<string> Paths) Index(IEnumerable<Exclusion> rules)
    {
        var states = new Dictionary<string, string>(PathNames.Comparer); var descendants = new Dictionary<string, int[]>(PathNames.Comparer); var paths = new List<string>();
        foreach (var rule in rules) {
            var state = StoredState(rule);
            if (!states.TryAdd(rule.Path, state)) continue;
            Count(descendants, rule.Path, state, 1);
            paths.Add(rule.Path);
        }
        return (states, descendants, paths);
    }

    private static void Count(Dictionary<string, int[]> index, string path, string state, int change)
    {
        if (change == 0) return;
        foreach (var parent in PathNames.Ancestors(path).Append("")) {
            if (!index.TryGetValue(parent, out var counts)) index[parent] = counts = new int[States.Length];
            counts[Array.IndexOf(States, state)] += change;
        }
    }

    /// <summary>Replaces the stored rules with an <see cref="Index"/> of the pair's rules and its unfinished removals; staged outcomes stay.</summary>
    public void Load(Dictionary<string, string> states, Dictionary<string, int[]> descendants, IEnumerable<PendingRemoval>? removals = null)
    {
        stored = states; below = descendants; stagedBelow = null;
        removing = (removals ?? []).Select(r => r.Path).ToHashSet(PathNames.Comparer);
    }

    /// <summary>Whether a folder has its own stored rule.</summary>
    public bool HasRule(string path) => stored.ContainsKey(path);

    /// <summary>Whether the projected state is Not synced with two listed copies, or a copy has appeared beside its stored one-side rule. A copy whose removal has not
    /// finished has not appeared: it still syncs, or it is going.</summary>
    public bool Broken(string path, bool listedNotSynced) => listedNotSynced && (Outcome(path) == FolderStateChange.NotSynced || Ruled(path) && !removing.Contains(path));

    /// <summary>What a folder shows: Not synced for a copy that <paramref name="appeared"/> beside its stored rule, else its effective outcome.</summary>
    public string Displayed(string path, bool appeared) => appeared && Ruled(path) ? FolderStateChange.Word(Core.Contracts.Kept.Both) : Outcome(path);

    /// <summary>The same, with the listings read so far: an item that only one side holds shows the state its Save gives it (<see cref="Rows"/>), in a folder
    /// staged on one side with another tick in it, and in or as an item staged on one side that was left out on both.</summary>
    public string Displayed(string path, bool appeared, PairDef pair, FolderListings listings)
    {
        var state = Displayed(path, appeared);
        return PathNames.Ancestors(path).Prepend(path).Any(folder => staged.TryGetValue(folder, out var kept) && OneSide(kept) && (Mixed(folder, kept) || LeftOut(folder)))
            ? Held(state, path, pair, listings, folder => !Mixed(folder, Outcome(folder))) : state;
    }

    // Its own stored rule stands: nothing is staged over it.
    private bool Ruled(string path) => HasRule(path) && !staged.ContainsKey(path) && !Replaced(path);

    // Its stored state keeps it out on both sides. Only such an item can be ticked on one side while the other has no copy of it.
    private bool LeftOut(string path) => CurrentState(path) is var state && !SideIncluded(state, OptionKeys.LocalValue) && !SideIncluded(state, SetExclusion.Remote);

    private static bool OneSide(string? state) => state is FolderStateChange.PcOnly or FolderStateChange.DropboxOnly;

    // A folder staged on one side replaces every rule stored in it.
    private bool Replaced(string path) => PathNames.Ancestors(path).Any(parent => OneSide(staged.GetValueOrDefault(parent)));

    /// <summary>The folder's stored state: its own rule, else that of the nearest folder above it with one.</summary>
    public string CurrentState(string path) =>
        PathNames.Ancestors(path).Prepend(path).Select(stored.GetValueOrDefault).FirstOrDefault(state => state != null) ?? FolderStateChange.Synced;

    /// <summary>The folder's effective outcome, including staged changes: its own state, else that of the nearest folder above it with one.</summary>
    public string Outcome(string path)
    {
        foreach (var folder in PathNames.Ancestors(path).Prepend(path))
            if (staged.TryGetValue(folder, out var state) || stored.TryGetValue(folder, out state) && !Replaced(folder)) return state;
        return FolderStateChange.Synced;
    }

    /// <summary>Drops every staged outcome.</summary>
    public void Clear() { staged.Clear(); stagedBelow = null; }

    /// <summary>Puts back an exact copy of <see cref="Staged"/> taken earlier; bypasses Stage so its normalising never rewrites a captured state.</summary>
    public void RestoreStaged(IReadOnlyDictionary<string, string> snapshot) { Clear(); foreach (var (path, state) in snapshot) staged[path] = state; }

    /// <summary>Copies just the ticks for editing or expanding into rows. Load replaces the shared rule indexes, never edits them.</summary>
    public FolderDraft Copy()
    {
        var copy = new FolderDraft { stored = stored, below = below, removing = removing, Returned = Returned };
        copy.RestoreStaged(staged);
        return copy;
    }

    /// <summary>Drops one staged outcome, once Save has stored it.</summary>
    public void Unstage(string path) { if (staged.Remove(path)) stagedBelow = null; }

    /// <summary>
    /// Whether one side of a folder is ticked: true or false, or null when something in it has another state. <paramref name="observedBoth"/>
    /// is the host planner's observation of a reappeared copy (FolderChild.Appeared), not the broken-sync badge.
    /// </summary>
    public bool? Tick(string path, string side, bool observedBoth = false)
    {
        var state = Displayed(path, observedBoth);
        return Mixed(path, state) ? null : SideIncluded(state, side);
    }

    private bool Mixed(string path, string state)
    {
        var rules = OneSide(staged.GetValueOrDefault(path)) || Replaced(path) ? null : below.GetValueOrDefault(path);
        var changes = (stagedBelow ??= IndexStaged()).GetValueOrDefault(path);
        return States.Where((other, i) => other != state && (rules?[i] ?? 0) + (changes?[i] ?? 0) != 0).Any();
    }

    // What the staged outcomes add to the counts of the stored rules, and which of those they take out. Ticks on both sides share this
    // projection until either the draft or its stored rules change.
    private Dictionary<string, int[]> IndexStaged()
    {
        var index = new Dictionary<string, int[]>(PathNames.Comparer);
        foreach (var (path, target) in staged) {
            Count(index, path, target, 1);
            if (Replaced(path)) continue;
            if (stored.TryGetValue(path, out var own)) Count(index, path, own, -1);
            if (OneSide(target) && below.TryGetValue(path, out var inside)) for (int i = 0; i < States.Length; i++) Count(index, path, States[i], -inside[i]);
        }
        return index;
    }

    /// <summary>A click ticks a mixed or unticked folder; the pair root is not editable.</summary>
    public void Toggle(string side, string path, bool observedBoth) => Toggle(side, path, observedBoth, Tick(path, side, observedBoth));

    /// <summary>Applies a click captured before an asynchronous rule load, including an indeterminate displayed tick.</summary>
    public void Toggle(string side, string path, bool observedBoth, bool? displayedTick)
    {
        if (path.Length != 0) SetIncluded(side, path, displayedTick != true, observedBoth);
    }

    /// <summary>Stages the state that ticks or unticks one side of a folder with everything in it; ticking a mixed folder makes all of it Synced.</summary>
    public void SetIncluded(string side, string path, bool included, bool observedBoth = false)
    {
        var shown = Displayed(path, observedBoth); var other = side == OptionKeys.LocalValue ? SetExclusion.Remote : OptionKeys.LocalValue;
        var state = included && Mixed(path, shown) ? FolderStateChange.Synced : IncludedState(side, included, SideIncluded(shown, other));
        var ruled = below.ContainsKey(path) ? stored.Keys : Enumerable.Empty<string>();
        Stage([(path, state), .. Under(path, ruled.Concat(staged.Keys)).Select(inside => (inside, state))], (path, observedBoth));
    }

    /// <summary>Chooses a state through the same clicks as the trees, including the first click that ticks a dash.</summary>
    public void Choose(string path, string state, bool appeared)
    {
        if (Tick(path, OptionKeys.LocalValue, appeared) == null) {
            SetIncluded(OptionKeys.LocalValue, path, true, appeared);
            SetIncluded(SetExclusion.Remote, path, true, appeared);
        }
        SetIncluded(OptionKeys.LocalValue, path, SideIncluded(state, OptionKeys.LocalValue), appeared);
        SetIncluded(SetExclusion.Remote, path, SideIncluded(state, SetExclusion.Remote), appeared);
    }

    /// <summary>Offers only states the item's own known copies can hold, not those of a folder above it.</summary>
    public static IEnumerable<string> Choices(FolderStateOutcome row, PairDef pair, FolderListings listings) =>
        row.Reachable.Where(state => Held(state, row.Path, pair, listings, _ => false) == state);

    /// <summary>Stages one folder's outcome; staging the state it already has unstages it, and a one-side state replaces the outcomes staged below.</summary>
    public void Stage(string path, string state, bool observedBoth = false) =>
        Stage([(path, state), .. Under(path, staged.Keys).Select(inside => (inside, OneSide(state) ? state : staged[inside]))], (path, observedBoth));

    private static IEnumerable<string> Under(string path, IEnumerable<string> paths)
    {
        var key = PathNames.Key(path);
        return paths.Where(inside => PathNames.IsUnderKey(PathNames.Key(inside), key));
    }

    // A returned folder can repeat its own rule or its parent. Projection preserves that answer, not inherited matches.
    internal void Stage(IReadOnlyCollection<(string Path, string? State)> outcomes, (string Path, bool Appeared)? click = null)
    {
        stagedBelow = null;
        foreach (var (path, state) in ParentsFirst(outcomes, o => o.Path)) {
            staged.Remove(path, out var previous);
            if (path.Length == 0 || state == null) continue;
            bool Answered() => click is {} row && row.Path == path ? row.Appeared :
                Returned.Contains(path) || previous == state && OneSide(state) && stored[path] == state;
            if (Outcome(path) != state || HasRule(path) && Answered()) staged[path] = state;
        }
    }

    // In key order a folder comes before everything in it.
    private static IEnumerable<T> ParentsFirst<T>(IEnumerable<T> items, Func<T, string> path) => items.OrderBy(item => PathNames.Key(path(item)), StringComparer.Ordinal);

    /// <summary>The staged outcomes as one Save sends them, parents first. A folder staged as left out with something of another state in
    /// it gives its state to each listed item instead (<see cref="Spread"/>), a left-out item ticked on one side is looked up on both, and a saved rule
    /// around a new state other than synced ends in the same way, in the draft too.</summary>
    public async Task<KeyValuePair<string, string>[]> Rows(PairDef pair, Func<string, string, Task<FolderChild[]>> list)
    {
        var open = staged.Where(row => row.Value != FolderStateChange.Synced && Mixed(row.Key, row.Value)).Select(row => row.Key).ToHashSet(PathNames.Comparer);
        var ticked = staged.Where(row => OneSide(row.Value) && !open.Contains(row.Key) && LeftOut(row.Key)).Select(row => row.Key).ToHashSet(PathNames.Comparer);
        ticked.RemoveWhere(item => PathNames.Ancestors(item).Any(folder => open.Contains(folder) || ticked.Contains(folder)));
        if (open.Count + ticked.Count != 0) {
            var outcomes = new List<(string Path, string? State)>(); var branches = Branches(staged.Keys);
            foreach (var folder in open.Where(folder => !PathNames.Ancestors(folder).Any(open.Contains)).ToArray())
                outcomes.AddRange(await Spread(folder, branches, Outcome, pair.LocalRoot, pair.RemoteRoot, list));
            if (ticked.Count != 0)
                outcomes.AddRange((await Spread("", Branches(ticked), Outcome, pair.LocalRoot, pair.RemoteRoot, list)).Where(row => ticked.Contains(row.Path)));
            // A stored rule that a one-side state replaced would count again in an item that syncs instead.
            var synced = outcomes.Where(row => row.State == FolderStateChange.Synced).Select(row => row.Path).ToHashSet(PathNames.Comparer);
            outcomes.AddRange(stored.Keys.Where(rule => Replaced(rule) && PathNames.Ancestors(rule).Any(synced.Contains)).Select(rule => (rule, (string?)FolderStateChange.Synced)));
            Stage(outcomes);
        }
        // The host ends a saved rule above an item that syncs again, and only then. One above an item with any other new state has to end in the rows: these are
        // the topmost of them. A folder with a removal on it or in it stays as it is, and the host answers for what lies in the removal.
        var split = staged.Where(row => row.Value != FolderStateChange.Synced).Select(row => PathNames.Ancestors(row.Key).LastOrDefault(Ruled)).OfType<string>().ToHashSet(PathNames.Comparer);
        split.ExceptWith(removing.SelectMany(path => PathNames.Ancestors(path).Prepend(path))); split.RemoveWhere(folder => !Mixed(folder, stored[folder]));
        if (split.Count != 0) {
            bool Within(string path) => PathNames.Ancestors(path).Prepend(path).Any(split.Contains);
            var items = (await Spread("", Branches(staged.Keys.Where(Within)), Outcome, pair.LocalRoot, pair.RemoteRoot, list)).Select(row => (row.Path, State: row.State ?? FolderStateChange.Synced));
            Stage([.. items.Where(row => Within(row.Path) && !(Ruled(row.Path) && stored[row.Path] == row.State))]);
        }
        return [.. InOrder];
    }

    /// <summary>The folders in which one of these paths lies, each with the names that lead to them.</summary>
    internal static Dictionary<string, HashSet<string>> Branches(IEnumerable<string> paths)
    {
        var branches = new Dictionary<string, HashSet<string>>(PathNames.Comparer);
        foreach (var start in paths) for (var path = start; path.Length > 0; path = PathNames.Parent(path)) {
            var parent = PathNames.Parent(path); if (!branches.TryGetValue(parent, out var names)) branches[parent] = names = new(PathNames.Comparer);
            if (!names.Add(PathNames.Name(path))) break;
        }
        return branches;
    }

    /// <summary>The one rule that turns ticks into the rows of a Save: a folder with a tick of its own in it has no state (null), and each item listed
    /// on either side, files included, has the state its ticks give (<see cref="Held(string, bool, bool)"/>).</summary>
    internal static async Task<List<(string Path, string? State)>> Spread(string folder, Dictionary<string, HashSet<string>> branches, Func<string, string> state,
        string localRoot, string remoteRoot, Func<string, string, Task<FolderChild[]>> list)
    {
        var rows = new List<(string, string?)>(); await Walk(folder, true, true); return rows;
        async Task Walk(string path, bool onPc, bool inDropbox)
        {
            if (!branches.TryGetValue(path, out var next)) { rows.Add((path, Held(state(path), onPc, inDropbox))); return; }
            rows.Add((path, null));
            async Task<HashSet<string>> Names(string side, string root, bool there) => there ? (await list(side, FolderSelection.Child(side, root, path))).Select(c => c.Name).ToHashSet(PathNames.Comparer) : new(PathNames.Comparer);
            var listed = await Task.WhenAll(Names(OptionKeys.LocalValue, localRoot, onPc), Names(SetExclusion.Remote, remoteRoot, inDropbox));
            foreach (var name in listed[0].Union(listed[1], PathNames.Comparer).Union(next, PathNames.Comparer)) {
                var child = PathNames.Child(path, name); bool pc = listed[0].Contains(name), dropbox = listed[1].Contains(name);
                if (!pc && !dropbox) (pc, dropbox) = (onPc, inDropbox); // Gone since it was ticked.
                if (next.Contains(name)) await Walk(child, pc, dropbox); else rows.Add((child, Held(state(child), pc, dropbox)));
            }
        }
    }

    /// <summary>The state of an item that these sides hold: one that a single side holds cannot be unticked on the other, so that side's tick decides.</summary>
    internal static string Held(string state, bool onPc, bool inDropbox) =>
        onPc != inDropbox && SideIncluded(state, onPc ? OptionKeys.LocalValue : SetExclusion.Remote) ? FolderStateChange.Synced : state;

    /// <summary>The same as far as the listings read so far know which sides hold it. The Save lists the folders in which the ticks differ; everything below
    /// one of their items goes with that item, so <paramref name="whole"/> says whether a folder has one state.</summary>
    internal static string Held(string state, string path, PairDef pair, FolderListings listings, Func<string, bool> whole)
    {
        var item = path; while (PathNames.Parent(item) is { Length: > 0 } parent && whole(parent)) item = parent;
        bool On(string side, string root) => !PathNames.Ancestors(item).Prepend(item).Any(name => listings.Lacks(side, FolderSelection.Child(side, root, PathNames.Parent(name)), PathNames.Name(name)));
        return Held(state, On(OptionKeys.LocalValue, pair.LocalRoot), On(SetExclusion.Remote, pair.RemoteRoot));
    }

    /// <summary>The state a stored rule gives its folder.</summary>
    public static string StoredState(Exclusion rule) => FolderStateChange.Word(rule.Kept);

    // The one-side state that keeps a folder on this side only.
    private static string Kept(string side) => side == OptionKeys.LocalValue ? FolderStateChange.PcOnly : FolderStateChange.DropboxOnly;

    /// <summary>Returns the folder state implied by this side's selection and the opposite side.</summary>
    public static string IncludedState(string side,bool included,bool opposite) => included
        ? opposite ? FolderStateChange.Synced : Kept(side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue)
        : opposite ? Kept(side) : FolderStateChange.NotSynced;

    /// <summary>Whether this side is ticked in a folder state.</summary>
    public static bool SideIncluded(string state,string side) => state != FolderStateChange.NotSynced && state != Kept(side);
}
