using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NewFilesOnlineOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DropboxIcon = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Paused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ResumeAt = null,
    IReadOnlyList<FirstSyncRange>? FirstSyncs = null, IReadOnlyList<PendingRemoval>? Removals = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FirstSynced = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FixWindowsNames = null)
{
    // FirstSynced: the whole pair's first sync has completed once. Starting over within that mapping does not undo it.
    /// <summary>Pending first syncs; empty when none.</summary>
    public IReadOnlyList<FirstSyncRange> FirstSyncs { get; init; } = FirstSyncs ?? [];
    /// <summary>Confirmed removals not yet finished; empty when none.</summary>
    public IReadOnlyList<PendingRemoval> Removals { get; init; } = Removals ?? [];

    /// <summary>Whether this pair renames names Windows cannot use in Dropbox by itself: its own choice, otherwise the app setting.</summary>
    public bool FixesNames(bool app) => FixWindowsNames ?? app;

    // Rules, pending ranges and pending removals under from follow a move. copy keeps the old rules too:
    // a rule root renamed on one side while the other side still holds the old path. A destination that already has a record keeps it.
    internal PairRules? FollowMove(string from, string to, string key, bool copy)
    {
        bool Under(string path) => PathNames.IsSelfOrUnderKey(PathNames.Key(path), key);
        string Moved(string path) => to + PathNames.Composed(path)[from.Length..];
        IReadOnlyList<T> Follow<T>(IReadOnlyList<T> list, Func<T, string> path, Func<T, string, T> with, bool keepOld)
        {
            if (!list.Any(e => Under(path(e)))) return list;
            var taken = list.Where(e => keepOld || !Under(path(e))).Select(e => PathNames.Key(path(e))).ToHashSet(StringComparer.Ordinal);
            var moved = list.Where(e => Under(path(e))).Select(e => with(e, Moved(path(e)))).Where(e => taken.Add(PathNames.Key(path(e)))).ToHashSet();
            // In place for a move, appended for a copy; one record per key.
            return keepOld ? [.. list, .. moved] : list.Select(e => Under(path(e)) ? (with(e, Moved(path(e))), true) : (e, false))
                .Where(x => !x.Item2 || moved.Contains(x.Item1)).Select(x => x.Item1).ToArray();
        }
        var next = this with
        {
            Exclusions = Follow(Exclusions, e => e.Path, (e, v) => e with { Path = v }, copy),
            FirstSyncs = copy ? FirstSyncs : Follow(FirstSyncs, e => e.Path, (e, v) => e with { Path = v }, false),
            Removals = copy ? Removals : Follow(Removals, e => e.Path, (e, v) => e with { Path = v }, false)
        };
        return ReferenceEquals(next.Exclusions, Exclusions) && ReferenceEquals(next.FirstSyncs, FirstSyncs) &&
            ReferenceEquals(next.Removals, Removals) ? null : next;
    }

    public PrefixSet ExcludedPaths()
    {
        var paths = new PrefixSet();
        foreach (var rule in Exclusions) paths.Add(PathNames.Key(rule.Path));
        return paths;
    }
}
