using System.Text.Json.Serialization;

namespace SyncShark.Core.Contracts;

/// <summary>What the user chose for a pair, with its first syncs and removals that are not finished.</summary>
public sealed record PairRules(IReadOnlyList<Exclusion> Exclusions, IReadOnlyList<IgnoreRule> Ignores,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool NewFilesOnlineOnly = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DropboxIcon = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Paused = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ResumeAt = null,
    IReadOnlyList<FirstSyncRange>? FirstSyncs = null, IReadOnlyList<PendingRemoval>? Removals = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FirstSynced = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? FixWindowsNames = null)
{
    /// <summary>Inherited settings, absent from the pair's stored state.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IgnoreRule>? GlobalIgnores { get; init; }

    /// <summary>One matching rule per kind and spelling, including the reserved history folder.</summary>
    public IReadOnlyList<IgnoreRule> InForce() =>
        [.. (GlobalIgnores ?? []).Concat(Ignores).Append(IgnoreRule.Reserved).Distinct(IgnoreRule.ByKindAndValue)];

    // FirstSynced: the whole pair's first sync has completed once. Starting over within that mapping does not undo it.
    /// <summary>Pending first syncs; empty when none.</summary>
    public IReadOnlyList<FirstSyncRange> FirstSyncs { get; init; } = FirstSyncs ?? [];
    /// <summary>Confirmed removals not yet finished; empty when none.</summary>
    public IReadOnlyList<PendingRemoval> Removals { get; init; } = Removals ?? [];

    /// <summary>The rules as the folder trees show them: a removal that has not started counts as the rule it will become.</summary>
    [JsonIgnore]
    public IReadOnlyList<Exclusion> Shown
    {
        get
        {
            var waiting = Removals.Where(r => !r.Started).ToArray();
            if (waiting.Length == 0) return Exclusions;
            var folders = new PrefixSet();
            foreach (var removal in waiting) folders.Add(PathNames.Key(removal.Path));
            return [.. Exclusions.Where(e => !folders.Covers(PathNames.Key(e.Path))), .. waiting.Select(r => new Exclusion(r.Path, r.Kept))];
        }
    }

    /// <summary>Keeps path on one side only: its rule replaces every rule, first sync and removal in it, and the copy on the other side is
    /// named for removal. Effect is set when that side has no copy: then the saved records go at once, not after a removal.</summary>
    public (PairRules Rules, RangeEffect? Effect) KeepOneSide(string path, Kept kept, ItemRow? root)
    {
        var key = PathNames.Key(path);
        bool Outside(string other) => !PathNames.IsSelfOrUnderKey(PathNames.Key(other), key);
        var removals = Removals.Where(r => Outside(r.Path));
        var removal = PendingRemoval.Of(path, kept == Kept.Remote ? Side.Local : Side.Remote, root);
        return (this with
        {
            Exclusions = [.. Exclusions.Where(e => Outside(e.Path)), new(path, kept)],
            FirstSyncs = [.. FirstSyncs.Where(r => Outside(r.Path))],
            Removals = [.. removal == null ? removals : removals.Append(removal)]
        }, removal == null ? new(key, BaseClear.All, false) : null);
    }

    /// <summary>Whether this pair renames names Windows cannot use in Dropbox by itself: its own choice, otherwise the app setting.</summary>
    public bool FixesNames(bool app) => FixWindowsNames ?? app;

    // Rules, pending ranges and pending removals follow the moves of one write together, each by its own old name or its deepest moved folder. A move to
    // the same name says that the item stayed there. A copy keeps the old rules too, whatever moves above them: the other side still holds
    // the old path. To the same name it says only that. A destination whose own record stays keeps it; one whose record moves away in the
    // same write is free. A nested exclusion also stays at its old name in case the item comes back under a replacement folder.
    // A record that has a time gets the time of its move: an earlier deletion of its new name was not a deletion of its item.
    internal PairRules? FollowMoves(IReadOnlyList<(string Key, string From, string To, bool Copy, bool Tree)> moves, DateTimeOffset now)
    {
        var byOldName = moves.ToLookup(m => m.Key);
        var excluded = ExcludedPaths();
        IReadOnlyList<T> Follow<T>(IReadOnlyList<T> list, Func<T, string> path, Func<T, string, T> with, bool copies)
        {
            var carried = new HashSet<string>(StringComparer.Ordinal);
            IEnumerable<(T Record, string Key, bool Moved, bool Copied)> Places(T e)
            {
                var own = PathNames.Composed(path(e)); var key = PathNames.Fold(own); var held = false;
                foreach (var m in PathNames.Ancestors(key).Prepend(key).SelectMany(old => byOldName[old]))
                {
                    if (!m.Tree && m.Key != key || m.Copy && !copies) continue;
                    held |= m.Copy;
                    if (PathNames.Key(m.To) == m.Key) { if (m.Copy) continue; break; }
                    var to = m.To + own[m.From.Length..];
                    var destination = PathNames.Key(to);
                    yield return (with(e, to), destination, true, m.Copy);
                    if (copies && m.Key != key && excluded.CoversAbove(key))
                    {
                        carried.Add(destination);
                        held = true;
                    }
                    if (m.Copy) continue;
                    if (held) break;
                    yield break;
                }
                yield return (e, key, false, false);
            }
            var places = list.SelectMany(Places).ToArray();
            if (!places.Any(x => x.Moved)) return list;
            // A returning item brings its current choice. Only a confirmed occupant can reserve that name against it.
            carried.RemoveWhere(key => byOldName[key].Any(m => PathNames.Key(m.To) == key));
            var taken = places.Where(x => !x.Moved && !carried.Contains(x.Key)).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
            // In place for a move, appended for a copy; one record per key.
            return [.. places.Where(x => x.Moved ? taken.Add(x.Key) : !carried.Contains(x.Key)).OrderBy(x => x.Copied).Select(x => x.Record)];
        }
        var next = this with
        {
            Exclusions = Follow(Exclusions, e => e.Path, (e, v) => e with { Path = v, Since = e.Since == null ? null : now }, true),
            FirstSyncs = Follow(FirstSyncs, e => e.Path, (e, v) => e with { Path = v, Since = e.Since == null ? null : now }, false),
            Removals = Follow(Removals, e => e.Path, (e, v) => e with { Path = v }, false)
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
