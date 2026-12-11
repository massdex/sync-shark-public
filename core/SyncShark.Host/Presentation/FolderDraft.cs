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

    /// <summary>Replaces the stored rules with an <see cref="Index"/> of the pair's rules; staged outcomes stay.</summary>
    public void Load(Dictionary<string, string> states, Dictionary<string, int> descendants) { stored = states; below = descendants; }

    /// <summary>Whether a folder has its own stored rule.</summary>
    public bool HasRule(string path) => stored.ContainsKey(path);

    /// <summary>Whether the projected state is Not synced with two listed copies, or a copy has appeared beside its stored one-side rule.</summary>
    public bool Broken(string path, bool listedNotSynced) => listedNotSynced && (Outcome(path) == FolderStateChange.NotSynced || HasRule(path) && !staged.ContainsKey(path));

    /// <summary>The folder's stored state, inherited from its nearest ruled ancestor.</summary>
    public string CurrentState(string path)
    {
        foreach (var parent in PathNames.Ancestors(path).Prepend(path)) if (stored.TryGetValue(parent, out var state)) return state;
        return FolderStateChange.Synced;
    }

    /// <summary>The folder's effective outcome, including staged changes.</summary>
    public string Outcome(string path) => staged.TryGetValue(path, out var state) ? state : BeforeDraft(path);

    /// <summary>Drops every staged outcome.</summary>
    public void Clear() => staged.Clear();

    /// <summary>Puts back an exact copy of <see cref="Staged"/> taken earlier; bypasses Stage so its normalising never rewrites a captured state.</summary>
    public void RestoreStaged(IReadOnlyDictionary<string, string> snapshot) { staged.Clear(); foreach (var (path, state) in snapshot) staged[path] = state; }

    /// <summary>Drops one staged outcome, once Save has stored it.</summary>
    public void Unstage(string path) => staged.Remove(path);

    /// <summary>
    /// Whether one side of a folder is ticked: true or false, or null when folders below it differ. <paramref name="observedBoth"/> is the
    /// host planner's observation of a reappeared copy (FolderChild.Appeared), not the broken-sync badge.
    /// </summary>
    public bool? Tick(string path, string side, bool observedBoth = false)
    {
        var key = PathNames.Key(path); var descendants = below.GetValueOrDefault(path);
        foreach (var (child, target) in staged) if (path.Length == 0 || PathNames.IsUnderKey(PathNames.Key(child), key)) {
            if (target == FolderStateChange.Synced && stored.ContainsKey(child)) descendants--;
            else if (target != FolderStateChange.Synced || CurrentState(child) != FolderStateChange.Synced) descendants++;
        }
        foreach (var parent in PathNames.Ancestors(path).Prepend(path)) {
            if (staged.TryGetValue(parent, out var target)) {
                if (target != FolderStateChange.Synced) return SideTick(target, Kept(side));
                return descendants > 0 ? null : true;
            }
            if (stored.TryGetValue(parent, out var saved)) return staged.Keys.Any(p => PathNames.IsUnderKey(PathNames.Key(p), key)) ? null :
                !observedBoth && SideTick(saved, Kept(side));
        }
        return descendants > 0 ? null : true;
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
        if (path.Length == 0) return;
        if (state == FolderStateChange.PcOnly || state == FolderStateChange.DropboxOnly) {
            var key = PathNames.Key(path);
            foreach (var child in staged.Keys.Where(p => PathNames.IsUnderKey(PathNames.Key(p), key)).ToArray()) staged.Remove(child);
        }
        if ((observedBoth ? FolderStateChange.NotSynced : BeforeDraft(path)) == state) staged.Remove(path); else staged[path] = state;
    }

    /// <summary>The state a stored rule gives its folder.</summary>
    public static string StoredState(Exclusion rule) => rule.Kept switch {
        global::SyncShark.Core.Contracts.Kept.Remote => FolderStateChange.DropboxOnly, global::SyncShark.Core.Contracts.Kept.Local => FolderStateChange.PcOnly, _ => FolderStateChange.NotSynced };

    private string BeforeDraft(string path)
    {
        if (stored.TryGetValue(path, out var own)) return own;
        foreach (var parent in PathNames.Ancestors(path)) {
            if (staged.TryGetValue(parent, out var proposed)) return proposed;
            if (stored.TryGetValue(parent, out var inherited)) return inherited;
        }
        return FolderStateChange.Synced;
    }

    // The one-side state that keeps a folder on this side only.
    private static string Kept(string side) => side == OptionKeys.LocalValue ? FolderStateChange.PcOnly : FolderStateChange.DropboxOnly;

    /// <summary>Returns the folder state implied by this side's selection and the opposite side.</summary>
    public static string IncludedState(string side,bool included,bool opposite) => included
        ? opposite ? FolderStateChange.Synced : Kept(side==OptionKeys.LocalValue?SetExclusion.Remote:OptionKeys.LocalValue)
        : opposite ? Kept(side) : FolderStateChange.NotSynced;

    public static bool SideIncluded(string state,string side) => SideTick(state,Kept(side));

    private static bool SideTick(string state, string side) => state != FolderStateChange.NotSynced && state != side;
}
