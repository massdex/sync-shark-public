using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Plans one Save of folder states from the stored rules and the rule roots' rows, without I/O.</summary>
public sealed class FolderStatePlan
{
    /// <summary>One parsed Save row; Target null reports the folder without changing it. Notice and Outcome are the notice reason it acts on and its previewed outcome.</summary>
    internal sealed record Row(string Path, Kept? Target, bool Synced, FirstRunPolicy Differs, OneSidePolicy OneSide, string? Notice = null, string? Outcome = null);

    /// <summary>I/O results gathered before the store transaction: S to N paths that passed the fresh caught-up check, and the children of partial selections.</summary>
    internal sealed record Facts(IReadOnlySet<string> CaughtUp, Func<string, IReadOnlyList<string>> Children);

    private readonly PairDef pair;
    private readonly Func<string, ItemRow?> find;
    private readonly DateTimeOffset now;
    private readonly List<Exclusion> exclusions;
    private readonly List<FirstSyncRange> ranges;
    private readonly List<PendingRemoval> removals;
    private readonly List<RangeEffect> effects = [];

    internal FolderStatePlan(PairDef pair, Func<string, ItemRow?> find, DateTimeOffset now)
    {
        (this.pair, this.find, this.now) = (pair, find, now);
        exclusions = [.. pair.Rules.Exclusions];
        ranges = [.. pair.Rules.FirstSyncs];
        removals = [.. pair.Rules.Removals];
    }

    /// <summary>Plans one folder change from supplied facts without reading or saving the pair.</summary>
    public static (PairRules Rules, IReadOnlyList<RangeEffect> Effects, IReadOnlyList<FolderStateOutcome> Rows) Evaluate(
        FolderStateChange change, EngineSettings settings, PairDef pair, ItemRow? root, DateTimeOffset now, bool caughtUp, IReadOnlyList<string>? children)
    {
        var row = Parse(change, settings);
        HashSet<string> caught = caughtUp ? [PathNames.Key(row.Path)] : [];
        return new FolderStatePlan(pair, key => root?.Key == key ? root : null, now).Apply([row], new(caught, _ => children ?? []));
    }

    /// <summary>Validates a requested folder change and resolves its first-sync defaults.</summary>
    internal static Row Parse(FolderStateChange change, EngineSettings settings)
    {
        var path = HostApi.NoticePath(change.Path, change.Notice);
        if (path.Length == 0) throw new ArgumentException(nameof(change.Path)); // The pair root is never a state path.
        var synced = change.State == FolderStateChange.Synced;
        Kept? target = change.State switch {
            null or FolderStateChange.Synced => null, FolderStateChange.NotSynced => Kept.Both, FolderStateChange.PcOnly => Kept.Local,
            FolderStateChange.DropboxOnly => Kept.Remote, _ => throw new ArgumentException(nameof(change.State)) };
        // No notice action keeps a folder only on this PC; refused here, before the Save's download runs ahead of the notice admission.
        if (change.Notice != null && target == Kept.Local) throw new ArgumentException(nameof(change.State));
        var (differs, oneSide) = Choices(change.Differs, change.OneSide, settings);
        return new(path, target, synced, differs, oneSide, change.Notice, change.Outcome);
    }

    /// <summary>The per-action first-sync choices; app default when omitted; a pair FirstSyncRange.Refusal names is refused.</summary>
    public static (FirstRunPolicy, OneSidePolicy) Choices(string? differs, string? oneSide, EngineSettings settings)
    {
        var a = differs == null ? settings.DefaultFirstRunPolicy : FolderStateChange.Policy(FolderStateChange.DiffersChoices, differs);
        var b = oneSide == null ? settings.DefaultOneSidePolicy : FolderStateChange.Policy(FolderStateChange.OneSideChoices, oneSide);
        if (FirstSyncRange.Refusal(a, b) is {} refused) throw new ArgumentException(refused);
        return (a, b);
    }

    /// <summary>The rules after the Save, each range's effects and each row's outcome; Files and Bytes are filled by the caller.
    /// A row with a Notice is planned only when refuse, given its record and its derived notice reason, returns no outcome word.</summary>
    internal (PairRules Rules, IReadOnlyList<RangeEffect> Effects, IReadOnlyList<FolderStateOutcome> Rows) Apply(IReadOnlyList<Row> rows, Facts facts,
        Func<Row, ItemRow?, string?, string?>? refuse = null)
    {
        var outcomes = rows.Select(row => One(row, facts, refuse)).ToArray();
        return (pair.Rules with { Exclusions = exclusions.ToArray(), FirstSyncs = ranges.ToArray(), Removals = removals.ToArray() }, effects, outcomes);
    }

    private FolderStateOutcome One(Row row, Facts facts, Func<Row, ItemRow?, string?, string?>? refuse)
    {
        var key = PathNames.Key(row.Path);
        var own = exclusions.FirstOrDefault(e => PathNames.Key(e.Path) == key);
        var above = own ?? exclusions.Where(e => PathNames.IsUnderKey(key, PathNames.Key(e.Path))).OrderBy(e => e.Path.Length).FirstOrDefault();
        var root = find(key);
        var reason = own?.AppearanceReason(root);
        var appeared = reason != null;
        Kept? stored = above?.Kept;
        Kept? displayed = appeared ? Kept.Both : stored;
        Kept? target = row.Synced ? null : row.Target ?? displayed;
        if (row.Notice != null && refuse?.Invoke(row, root, reason) is {} refused)
            return new(row.Path, FolderStateChange.Word(stored), FolderStateChange.Word(displayed), appeared, FolderStateChange.Word(target), refused, null, null, FolderStateOutcome.NotKnown, FolderStateChange.Reachable(FolderStateChange.Word(displayed), row.Notice != null), []);
        string outcome = FolderStateOutcome.None; var replaced = Array.Empty<string>();
        bool change = row.Target != null || row.Synced;
        // A folder inside a rule that gets its own state stores its own rule, even when it equals the inherited one.
        if (change && (target != stored || appeared || own == null && above != null && target != null))
        {
            if (stored is Kept.Local or Kept.Remote && target is Kept.Local or Kept.Remote && target != stored && !appeared) throw new ArgumentException(nameof(row.Target));
            removals.RemoveAll(r => PathNames.IsSelfOrUnderKey(PathNames.Key(r.Path), key));
            if (target == null) outcome = own == null ? Partial(row, above!, facts) : Rejoin(row, own, appeared);
            else if (target == Kept.Both) outcome = StopSync(row, own, stored, facts);
            else (outcome, replaced) = Remove(row, (Kept)target, root);
        }
        return new(row.Path, FolderStateChange.Word(stored), FolderStateChange.Word(displayed), appeared, FolderStateChange.Word(target), outcome, null, null,
            root == null ? FolderStateOutcome.NotKnown : stored == null ? FolderStateOutcome.Current : FolderStateOutcome.LastKnown,
            FolderStateChange.Reachable(FolderStateChange.Word(displayed), row.Notice != null), replaced);
    }

    // Sync again: a one-side folder copies its kept side; a Not synced one runs a first sync with the chosen A and B.
    private string Rejoin(Row row, Exclusion own, bool appeared)
    {
        var key = PathNames.Key(row.Path);
        exclusions.Remove(own);
        ranges.RemoveAll(r => PathNames.Key(r.Path) == key);
        var copy = own.Kept != Kept.Both && !appeared;
        // A copy range carries its Save time so each confirmation is its own action; history is never read for it.
        ranges.Add(copy ? new(row.Path, own.Kept == Kept.Remote ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly, now)
            : new(row.Path, row.Differs, row.OneSide, own.Since));
        effects.Add(new(key, BaseClear.None, true));
        return copy ? own.Kept == Kept.Remote ? FolderStateOutcome.CopyToPc : FolderStateOutcome.CopyToDropbox : FolderStateOutcome.SyncAgain;
    }

    // Partial selection: each sibling on the way down keeps the folder's state and Since; the excluded folder becomes a pending range. No removal.
    private string Partial(Row row, Exclusion above, Facts facts)
    {
        var top = PathNames.Key(above.Path);
        exclusions.Remove(above);
        var chain = PathNames.Ancestors(row.Path).Where(a => PathNames.IsSelfOrUnderKey(PathNames.Key(a), top)).Reverse().Append(row.Path).ToArray();
        for (int i = 0; i + 1 < chain.Length; i++)
            foreach (var name in PathNames.SiblingExclusions(facts.Children(chain[i]), [PathNames.Name(chain[i + 1])]))
            {
                var child = PathNames.Child(chain[i], name);
                if (exclusions.Any(e => PathNames.Same(e.Path, child))) continue;
                exclusions.Add(above with { Path = child });
            }
        ranges.RemoveAll(r => PathNames.IsSelfOrUnderKey(PathNames.Key(r.Path), top));
        ranges.Add(above.Kept == Kept.Both ? new(above.Path, row.Differs, row.OneSide, above.Since)
            : new(above.Path, above.Kept == Kept.Remote ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly, now));
        effects.Add(new(top, BaseClear.None, true));
        return above.Kept == Kept.Both ? FolderStateOutcome.SyncAgain : above.Kept == Kept.Remote ? FolderStateOutcome.CopyToPc : FolderStateOutcome.CopyToDropbox;
    }

    // To Not synced: rules under the folder stay. From Synced the baseline of clean rows stays only when the fresh caught-up check passed.
    private string StopSync(Row row, Exclusion? own, Kept? stored, Facts facts)
    {
        var key = PathNames.Key(row.Path);
        if (own != null) exclusions.Remove(own);
        exclusions.Add(new(row.Path, Kept.Both, now));
        ranges.RemoveAll(r => PathNames.IsSelfOrUnderKey(PathNames.Key(r.Path), key));
        effects.Add(new(key, stored == null && facts.CaughtUp.Contains(key) ? BaseClear.Unclean : BaseClear.All, false));
        return FolderStateOutcome.StopSync;
    }

    // To one side: the rule replaces the rules under the folder; the confirmed removal is pinned to the root's identity and, for a file, its version.
    private (string, string[]) Remove(Row row, Kept kept, ItemRow? root)
    {
        var key = PathNames.Key(row.Path);
        var replaced = FolderStateChange.Descendants(exclusions, key);
        exclusions.RemoveAll(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), key));
        ranges.RemoveAll(r => PathNames.IsSelfOrUnderKey(PathNames.Key(r.Path), key));
        exclusions.Add(new(row.Path, kept));
        var side = kept == Kept.Remote ? Side.Local : Side.Remote;
        var id = side == Side.Local ? root?.Local?.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture) : root?.Remote?.Id;
        if (id != null) removals.Add(new(row.Path, side, id, PendingRemoval.VersionOf(root!, side)));
        else effects.Add(new(key, BaseClear.All, false)); // Nothing to remove: the baseline goes now, not after a pass.
        return (id == null ? FolderStateOutcome.None : side == Side.Local ? FolderStateOutcome.RemovePc : FolderStateOutcome.RemoveDropbox, replaced);
    }
}
