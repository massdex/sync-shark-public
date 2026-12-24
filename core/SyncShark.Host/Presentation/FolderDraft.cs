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
    private Dictionary<string, int> below = new(PathNames.Comparer);
    private HashSet<string> removing = new(PathNames.Comparer);

    private Dictionary<string, (int Count, int Delta)>? stagedBelow;

    /// <summary>The staged outcome of each changed folder.</summary>
    public IReadOnlyDictionary<string, string> Staged => staged;

    /// <summary>
    /// Indexes a pair's stored rules in one pass: each folder's state, how many ruled folders lie below each folder, and the ruled
    /// paths in rule order (a repeated path keeps its first rule).
    /// </summary>
    public static (Dictionary<string, string> States, Dictionary<string, int> Below, List<string> Paths) Index(IEnumerable<Exclusion> rules)
    {
        var states = new Dictionary<string, string>(PathNames.Comparer); var descendants = new Dictionary<string, int>(PathNames.Comparer); var paths = new List<string>();
        foreach (var rule in rules) {
            if (!states.TryAdd(rule.Path, StoredState(rule))) continue;
            foreach (var parent in PathNames.Ancestors(rule.Path)) descendants[parent] = descendants.GetValueOrDefault(parent) + 1;
            paths.Add(rule.Path);
        }
        descendants[""] = states.Count; return (states, descendants, paths);
    }

    /// <summary>Replaces the stored rules with an <see cref="Index"/> of the pair's rules and its unfinished removals; staged outcomes stay.</summary>
    public void Load(Dictionary<string, string> states, Dictionary<string, int> descendants, IEnumerable<PendingRemoval>? removals = null)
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

    // Its own stored rule stands: nothing is staged over it.
    private bool Ruled(string path) => HasRule(path) && !staged.ContainsKey(path);

    /// <summary>The folder's stored state, inherited from its outermost ruled ancestor when it has no rule of its own.</summary>
    public string CurrentState(string path) => Resolve(path, false).State ?? FolderStateChange.Synced;

    private (string? State, bool Staged) Resolve(string path, bool includeDraft)
    {
        if (stored.TryGetValue(path, out var own)) return (own, false);
        string? inherited = null;
        foreach (var parent in PathNames.Ancestors(path)) {
            if (includeDraft && inherited == null && staged.TryGetValue(parent, out var proposed)) return (proposed, true);
            if (stored.TryGetValue(parent, out var saved)) inherited = saved;
        }
        return (inherited, false);
    }

    /// <summary>The folder's effective outcome, including staged changes.</summary>
    public string Outcome(string path) => staged.TryGetValue(path, out var state) ? state : BeforeDraft(path);

    /// <summary>Drops every staged outcome.</summary>
    public void Clear() { staged.Clear(); stagedBelow = null; }

    /// <summary>Puts back an exact copy of <see cref="Staged"/> taken earlier; bypasses Stage so its normalising never rewrites a captured state.</summary>
    public void RestoreStaged(IReadOnlyDictionary<string, string> snapshot) { Clear(); foreach (var (path, state) in snapshot) staged[path] = state; }

    /// <summary>Drops one staged outcome, once Save has stored it.</summary>
    public void Unstage(string path) { if (staged.Remove(path)) stagedBelow = null; }

    /// <summary>
    /// Whether one side of a folder is ticked: true or false, or null when folders below it differ. <paramref name="observedBoth"/> is the
    /// host planner's observation of a reappeared copy (FolderChild.Appeared), not the broken-sync badge.
    /// </summary>
    public bool? Tick(string path, string side, bool observedBoth = false)
    {
        var descendants = (stagedBelow ??= IndexStaged()).GetValueOrDefault(path);
        var (state, isStaged) = staged.TryGetValue(path, out var own) ? (own, true) : Resolve(path, true);
        if (isStaged && state != FolderStateChange.Synced) return SideTick(state!, Kept(side));
        if (!isStaged && state != null) return descendants.Count != 0 ? null :
            !observedBoth && SideTick(state, Kept(side));
        return below.GetValueOrDefault(path) + descendants.Delta > 0 ? null : true;
    }

    // Ticks on both sides share this projection until either the draft or its stored rules change.
    private Dictionary<string, (int Count, int Delta)> IndexStaged()
    {
        var index = new Dictionary<string, (int Count, int Delta)>(PathNames.Comparer);
        foreach (var (path, target) in staged) {
            var delta = target == FolderStateChange.Synced && stored.ContainsKey(path) ? -1 :
                target != FolderStateChange.Synced || CurrentState(path) != FolderStateChange.Synced ? 1 : 0;
            foreach (var parent in PathNames.Ancestors(path).Append("")) {
                var prior = index.GetValueOrDefault(parent);
                index[parent] = (prior.Count + 1, prior.Delta + delta);
            }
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

    /// <summary>Stages the state that ticks or unticks one side of a folder; ticking a Synced folder's side clears the rules below it.</summary>
    public void SetIncluded(string side, string path, bool included, bool observedBoth = false)
    {
        var kept = Kept(side); var other = kept == FolderStateChange.PcOnly ? FolderStateChange.DropboxOnly : FolderStateChange.PcOnly;
        var from = staged.GetValueOrDefault(path);
        var prior = from ?? (observedBoth ? FolderStateChange.NotSynced : BeforeDraft(path));
        if (included && from == null && prior == FolderStateChange.Synced) {
            var key = PathNames.Key(path);
            foreach (var child in stored.Keys.Concat(staged.Keys).Distinct(PathNames.Comparer).Where(p => PathNames.IsUnderKey(PathNames.Key(p), key)).ToArray()) Stage(child, FolderStateChange.Synced);
        } else {
            bool otherTick = SideTick(prior, other);
            Stage(path, IncludedState(side,included,otherTick), observedBoth);
        }
    }

    /// <summary>Stages one folder's outcome; staging the state it already has unstages it, and a one-side state replaces the outcomes staged below.</summary>
    public void Stage(string path, string state, bool observedBoth = false)
    {
        ClearBelowOneSide([(path, state)]);
        Set(path, state, observedBoth);
    }

    /// <summary>Stages outcomes listed parents first, clearing the outcomes staged earlier below their one-side folders once for all of them.</summary>
    internal void Stage(IReadOnlyCollection<(string Path, string State)> outcomes)
    {
        ClearBelowOneSide(outcomes);
        foreach (var (path, state) in outcomes) Set(path, state, false);
    }

    private void ClearBelowOneSide(IEnumerable<(string Path, string State)> outcomes)
    {
        var folders = outcomes.Where(o => o.State is FolderStateChange.PcOnly or FolderStateChange.DropboxOnly).Select(o => o.Path).ToHashSet(PathNames.Comparer);
        if (folders.Count == 0) return;
        foreach (var child in staged.Keys.Where(p => PathNames.Ancestors(p).Any(folders.Contains)).ToArray()) staged.Remove(child);
    }

    private void Set(string path, string state, bool observedBoth)
    {
        if (path.Length == 0) return;
        stagedBelow = null;
        if ((observedBoth ? FolderStateChange.NotSynced : BeforeDraft(path)) == state) staged.Remove(path); else staged[path] = state;
    }

    /// <summary>The state a stored rule gives its folder.</summary>
    public static string StoredState(Exclusion rule) => FolderStateChange.Word(rule.Kept);

    private string BeforeDraft(string path) => Resolve(path, true).State ?? FolderStateChange.Synced;

    // The one-side state that keeps a folder on this side only.
    private static string Kept(string side) => side == OptionKeys.LocalValue ? FolderStateChange.PcOnly : FolderStateChange.DropboxOnly;

    /// <summary>Returns the folder state implied by this side's selection and the opposite side.</summary>
    public static string IncludedState(string side,bool included,bool opposite) => included
        ? opposite ? FolderStateChange.Synced : Kept(side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue)
        : opposite ? Kept(side) : FolderStateChange.NotSynced;

    /// <summary>Whether this side is ticked in a folder state.</summary>
    public static bool SideIncluded(string state,string side) => SideTick(state,Kept(side));

    private static bool SideTick(string state, string side) => state != FolderStateChange.NotSynced && state != side;
}
