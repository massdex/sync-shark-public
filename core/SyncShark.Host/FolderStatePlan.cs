using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Plans one Save of folder states from the stored rules and the rule roots' rows, without I/O.</summary>
internal sealed class FolderStatePlan(PairDef pair, Func<string, ItemRow?> find, DateTimeOffset now)
{
    /// <summary>One parsed Save row; Target null reports the folder without changing it. Notice and Outcome are the notice reason it acts on and its previewed outcome.</summary>
    internal sealed record Row(string Path, Kept? Target, bool Synced, FirstRunPolicy Differs, OneSidePolicy OneSide, string? Notice = null, string? Outcome = null);

    /// <summary>I/O results gathered before the store transaction: S to N paths that passed the fresh caught-up check, and the children of partial selections.</summary>
    internal sealed record Facts(IReadOnlySet<string> CaughtUp, Func<string, IReadOnlyList<string>> Children);

    private readonly List<Exclusion> exclusions = [.. pair.Rules.Exclusions];
    private readonly List<FirstSyncRange> ranges = [.. pair.Rules.FirstSyncs];
    private readonly List<PendingRemoval> removals = [.. pair.Rules.Removals];
    private readonly List<RangeEffect> effects = [];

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

    /// <summary>The per-action first-sync choices; app default when omitted. Newest wins has no winning side for Match exactly.</summary>
    internal static (FirstRunPolicy, OneSidePolicy) Choices(string? differs, string? oneSide, EngineSettings settings)
    {
        var a = differs switch { null => settings.DefaultFirstRunPolicy, OptionKeys.NewestValue => FirstRunPolicy.NewestWins,
            OptionKeys.PcValue => FirstRunPolicy.LocalWins, OptionKeys.DropboxValue => FirstRunPolicy.DropboxWins, _ => throw new ArgumentException(nameof(differs)) };
        var b = oneSide switch { null => settings.DefaultOneSidePolicy, FolderStateChange.Keep => OneSidePolicy.KeepEverything,
            FolderStateChange.Respect => OneSidePolicy.RespectDeletes, FolderStateChange.Match => OneSidePolicy.MatchExactly, _ => throw new ArgumentException(nameof(oneSide)) };
        if (a == FirstRunPolicy.NewestWins && b == OneSidePolicy.MatchExactly) throw new ArgumentException(nameof(oneSide));
        return (a, b);
    }

    internal static string Word(Kept? kept) => kept switch { null => FolderStateChange.Synced, Kept.Both => FolderStateChange.NotSynced,
        Kept.Local => FolderStateChange.PcOnly, _ => FolderStateChange.DropboxOnly };

    /// <summary>The rules after the Save, each range's effects and each row's outcome; Files and Bytes are filled by the caller.
    /// A row with a Notice is planned only when refuse, given its record and whether its emptied side holds something, returns no outcome word.</summary>
    internal (PairRules Rules, IReadOnlyList<RangeEffect> Effects, IReadOnlyList<FolderStateOutcome> Rows) Apply(IReadOnlyList<Row> rows, Facts facts,
        Func<Row, ItemRow?, bool, string?>? refuse = null)
    {
        var outcomes = rows.Select(row => One(row, facts, refuse)).ToArray();
        return (pair.Rules with { Exclusions = exclusions.ToArray(), FirstSyncs = ranges.ToArray(), Removals = removals.ToArray() }, effects, outcomes);
    }

    private FolderStateOutcome One(Row row, Facts facts, Func<Row, ItemRow?, bool, string?>? refuse)
    {
        var key = PathNames.Key(row.Path);
        var own = exclusions.FirstOrDefault(e => PathNames.Key(e.Path) == key);
        var above = own ?? exclusions.Where(e => PathNames.IsUnderKey(key, PathNames.Key(e.Path))).OrderBy(e => e.Path.Length).FirstOrDefault();
        var root = find(key);
        var appeared = own is { Kept: not Kept.Both } && (own.Kept == Kept.Remote ? root?.Local : (object?)root?.Remote) != null;
        Kept? stored = above?.Kept;
        Kept? displayed = appeared ? Kept.Both : stored;
        Kept? target = row.Synced ? null : row.Target ?? displayed;
        if (row.Notice != null && refuse?.Invoke(row, root, appeared) is {} refused)
            return new(row.Path, Word(stored), Word(displayed), appeared, Word(target), refused, null, null, FolderStateOutcome.NotKnown, Reachable(stored, appeared, row.Notice != null), []);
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
        return new(row.Path, Word(stored), Word(displayed), appeared, Word(target), outcome, null, null,
            root == null ? FolderStateOutcome.NotKnown : stored == null ? FolderStateOutcome.Current : FolderStateOutcome.LastKnown,
            Reachable(stored, appeared, row.Notice != null), replaced);
    }

    // A one-side folder whose emptied side holds something again may go to either side (D* or P*); otherwise not straight across.
    // A notice row offers only the notice actions' states, which never include Only on this PC.
    private static string[] Reachable(Kept? stored, bool appeared, bool notice)
    {
        string[] states = stored is null or Kept.Both || appeared
            ? [FolderStateChange.Synced, FolderStateChange.NotSynced, FolderStateChange.PcOnly, FolderStateChange.DropboxOnly]
            : [FolderStateChange.Synced, FolderStateChange.NotSynced, Word(stored)];
        return notice ? [.. states.Where(state => state != FolderStateChange.PcOnly)] : states;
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
            foreach (var name in facts.Children(chain[i]))
            {
                var child = PathNames.Child(chain[i], name);
                if (PathNames.Same(child, chain[i + 1]) || exclusions.Any(e => PathNames.Same(e.Path, child))) continue;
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
        var replaced = exclusions.Where(e => PathNames.IsUnderKey(PathNames.Key(e.Path), key)).Select(e => e.Path).ToArray();
        exclusions.RemoveAll(e => PathNames.IsSelfOrUnderKey(PathNames.Key(e.Path), key));
        ranges.RemoveAll(r => PathNames.IsSelfOrUnderKey(PathNames.Key(r.Path), key));
        exclusions.Add(new(row.Path, kept));
        var side = kept == Kept.Remote ? Side.Local : Side.Remote;
        var id = side == Side.Local ? root?.Local?.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture) : root?.Remote?.Id;
        if (id != null) removals.Add(new(row.Path, side, id, PendingRemoval.VersionOf(root!, side)));
        else effects.Add(new(key, BaseClear.All, false)); // Nothing to remove: the baseline goes now, not after a pass.
        return (side == Side.Local ? FolderStateOutcome.RemovePc : FolderStateOutcome.RemoveDropbox, replaced);
    }
}
