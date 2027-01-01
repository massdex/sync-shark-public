using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Plans one Save of folder states from the stored rules and the rule roots' rows, without I/O.</summary>
public sealed class FolderStatePlan
{
    /// <summary>One parsed Save row; Target null reports the folder without changing it. Notice and Outcome are the notice reason it acts on and its previewed outcome.</summary>
    internal sealed record Row(string Path, Kept? Target, bool Synced, FirstRunPolicy Differs, OneSidePolicy OneSide, string? Notice = null, string? Outcome = null);

    /// <summary>I/O results gathered before the store transaction: the paths that passed the fresh caught-up check, those of them in which nothing
    /// waits to sync, and the children of partial selections.</summary>
    internal sealed record Facts(IReadOnlySet<string> CaughtUp, IReadOnlySet<string> InSync, Func<string, IReadOnlyList<string>> Children);

    private readonly PairDef pair;
    private readonly Func<string, ItemRow?> find;
    private readonly DateTimeOffset now;
    private readonly PathRecords<Exclusion> exclusions;
    private readonly PathRecords<Exclusion> rejoined = new([], e => e.Path); // The rules that Rejoin has ended in this Save.
    private readonly PathRecords<FirstSyncRange> ranges;
    private readonly PathRecords<PendingRemoval> removals;
    private readonly PathRecords<PendingRemoval> saved;
    private readonly List<RangeEffect> effects = [];

    internal FolderStatePlan(PairDef pair, Func<string, ItemRow?> find, DateTimeOffset now)
    {
        (this.pair, this.find, this.now) = (pair, find, now);
        exclusions = new(pair.Rules.Exclusions, e => e.Path);
        ranges = new(pair.Rules.FirstSyncs, r => r.Path);
        removals = new(pair.Rules.Removals, r => r.Path);
        saved = new(pair.Rules.Removals, r => r.Path);
    }

    /// <summary>Plans one Save from the supplied item records without reading or saving the pair. With caughtUp, each folder outside the saved rules is in sync.</summary>
    public static (PairRules Rules, IReadOnlyList<RangeEffect> Effects, IReadOnlyList<FolderStateOutcome> Rows) Evaluate(
        IReadOnlyList<FolderStateChange> changes, EngineSettings settings, PairDef pair, IEnumerable<ItemRow> roots, DateTimeOffset now, bool caughtUp, Func<string, IReadOnlyList<string>> children)
    {
        var rows = changes.Select(change => Parse(change, settings)).ToArray();
        var (found, leftOut) = (roots.ToLookup(root => root.Key), pair.Rules.ExcludedPaths());
        var caught = rows.Select(row => PathNames.Key(row.Path)).Where(key => caughtUp && !leftOut.Covers(key)).ToHashSet();
        return new FolderStatePlan(pair, key => found[key].FirstOrDefault(), now).Apply(rows, new(caught, caught, children));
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
        // No notice action keeps a folder only on this PC; refused here, before the Save marks its files ahead of the notice admission.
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
        // An item cannot sync in a folder that the same Save leaves out: its row would end the folder's new rule, and all of the folder would sync.
        var leftOut = rows.Where(row => row.Target != null).Select(row => PathNames.Key(row.Path)).ToHashSet();
        if (rows.Any(row => row.Synced && PathNames.Ancestors(PathNames.Key(row.Path)).Any(leftOut.Contains))) throw new ArgumentException(nameof(Row.Synced));
        var folders = rows.Select(row => (Row: row, Root: find(PathNames.Key(row.Path)))).ToArray();
        // Until the Save each folder is as a row without a new state reports it before the first row is planned, and its counts are as old as that state.
        var reports = folders.Select(f => One(f.Row with { Target = null, Synced = false, Notice = null }, f.Root, facts, null)).ToArray();
        var planned = folders.Select(f => One(f.Row, f.Root, facts, refuse)).ToArray();
        var outcomes = planned.Zip(reports, (row, before) => row with { Displayed = before.Displayed, Counts = row.Counts == FolderStateOutcome.NotKnown ? row.Counts : before.Counts }).ToArray();
        return (pair.Rules with { Exclusions = exclusions.All, FirstSyncs = ranges.All, Removals = removals.All }, effects, outcomes);
    }

    // One function: the stored, shown and wanted state of one folder decide together whether it is refused, what changes and what the answer says.
    private FolderStateOutcome One(Row row, ItemRow? root, Facts facts, Func<Row, ItemRow?, string?, string?>? refuse)
    {
        var key = PathNames.Key(row.Path);
        var had = exclusions.At(key);
        var own = had ?? Handed(row, key);
        var above = exclusions.Nearest(key);
        var reason = had?.AppearanceReason(root);
        var appeared = reason != null;
        // A folder in a removal of this pair, unless an earlier row of this Save ended it, already has the state it is to become.
        var removal = removals.Nearest(key) is { } nearest && saved.At(PathNames.Key(nearest.Path)) == nearest ? nearest : null;
        var inside = removal != null && PathNames.Key(removal.Path) != key;
        Kept? stored = removal?.Kept ?? above?.Kept;
        Kept? displayed = appeared ? Kept.Both : stored;
        Kept? target = row.Synced ? null : row.Target ?? displayed;
        // A folder inside a rule that gets its own state stores its own rule, even when it equals the inherited one.
        bool change = (row.Target != null || row.Synced) && (target != stored || appeared || own == null && (above != null || inside) && target != null);
        // A confirmed removal finishes before its folder or anything in it changes: a delete Dropbox has not answered can still take effect.
        // One that has not started can still be taken back, but only as a whole.
        var opposite = change && (target is Kept.Local or Kept.Remote) ? saved.Within(key).FirstOrDefault(r => r.Started && r.Kept != target) : null;
        var removing = change && (inside || removal?.Started == true) ? removal : opposite;
        if (row.Notice != null && (refuse?.Invoke(row, root, reason) ?? (removing == null ? null : NoticeActionResult.Changed)) is {} refused)
            return new(row.Path, FolderStateChange.Word(stored), FolderStateChange.Word(displayed), appeared, FolderStateChange.Word(target), refused, null, null, FolderStateOutcome.NotKnown, FolderStateChange.Reachable(FolderStateChange.Word(displayed), row.Notice != null), []);
        if (removing != null) throw new InvalidDataException(Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, removing.Path)));
        string outcome = FolderStateOutcome.None;
        var replaced = Array.Empty<string>();
        if (change)
        {
            if (stored is Kept.Local or Kept.Remote && target is Kept.Local or Kept.Remote && target != stored && !appeared) throw new ArgumentException(nameof(row.Target));
            // A synced folder in which something still waits syncs first: only its removal is stored, not started.
            // A removal in it that has started goes on, unless the whole folder goes to one side now.
            var waits = target is Kept.Local or Kept.Remote && above == null && !facts.InSync.Contains(key);
            var within = removals.Within(key);
            replaced = [.. within.Where(r => !r.Started && r != removal).Select(r => r.Path)];
            foreach (var ended in within.Where(r => !(r.Started && (waits || target is null or Kept.Both)))) removals.Remove(ended);
            // A folder shown as kept on one side and ticked again before its removal starts keeps everything, also inside it: the nearest first
            // sync still open above it, or of the whole pair, scans for it, and every first sync still open on it or inside it keeps everything.
            if (target == null && removal != null)
            {
                if ((ranges.Nearest(key) ?? ranges.At("")) is { } open) ranges.Add(open with { Path = row.Path, Differs = FirstRunPolicy.NewestWins, OneSide = OneSidePolicy.KeepEverything, Since = now });
                foreach (var range in ranges.RemoveWithin(key)) ranges.Add(range with { Differs = FirstRunPolicy.NewestWins, OneSide = OneSidePolicy.KeepEverything, Since = now });
            }
            if (target == null) outcome = Rejoin(row, facts);
            else if (target == Kept.Both) outcome = StopSync(row, own, above?.Kept, facts);
            else
            {
                replaced = [.. FolderStateChange.Descendants(waits ? exclusions.Within(key) : exclusions.RemoveWithin(key), key), .. replaced];
                outcome = Remove(row, (Kept)target, root, waits, above != null);
            }
        }
        return new(row.Path, FolderStateChange.Word(stored), FolderStateChange.Word(displayed), appeared, FolderStateChange.Word(target), outcome, null, null,
            root == null ? FolderStateOutcome.NotKnown : stored == null ? FolderStateOutcome.Current : FolderStateOutcome.LastKnown,
            FolderStateChange.Reachable(FolderStateChange.Word(displayed), row.Notice != null), replaced);
    }

    // An item in a folder that this Save ticked, itself left as it was, goes on under the rule that the folder had, as every item beside the way down
    // does in Rejoin.
    private Exclusion? Handed(Row row, string key)
    {
        if (row.Notice != null || exclusions.Nearest(key) != null || rejoined.Nearest(key) is not { } rule || rule.Kept != row.Target) return null;
        exclusions.Add(rule with { Path = row.Path });
        return exclusions.At(key);
    }

    // Sync again: every rule at or above the folder ends and becomes a pending first sync. A one-side folder syncs by the ordinary rules, whatever
    // its records show; only a Not synced one uses the chosen A and B. Beside the way down, each item keeps the state and Since of the nearest
    // rule above it. No removal.
    private string Rejoin(Row row, Facts facts)
    {
        var outcome = FolderStateOutcome.None; Exclusion? rule = null;
        var chain = PathNames.Ancestors(row.Path).Reverse().Append(row.Path).ToArray();
        for (int i = 0; i < chain.Length; i++)
        {
            if (exclusions.At(PathNames.Key(chain[i])) is { } own)
            {
                rule = own; exclusions.Remove(own); rejoined.Add(own);
                var key = PathNames.Key(own.Path);
                ranges.RemoveWithin(key);
                // The records of the emptied side can be older than its removal, or miss what is new there, so they never decide about the choices.
                // The range of a one-side folder carries its Save time so each confirmation is its own action; history is never read for it.
                ranges.Add(own.Kept == Kept.Both ? new(own.Path, row.Differs, row.OneSide, own.Since)
                    : new(own.Path, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, now));
                effects.Add(new(key, Records(row, own), true));
                outcome = own.Kept == Kept.Both ? FolderStateOutcome.SyncAgain : own.Kept == Kept.Remote ? FolderStateOutcome.CopyToPc : FolderStateOutcome.CopyToDropbox;
            }
            if (rule == null || i + 1 == chain.Length) continue;
            foreach (var name in PathNames.SiblingExclusions(facts.Children(chain[i]), [PathNames.Name(chain[i + 1])]))
                exclusions.Add(rule with { Path = PathNames.Child(chain[i], name) }); // One with a rule of its own keeps that.
        }
        return outcome;
    }

    // Only Respect deletes asks what was deleted since the last sync. With the other choices, and in a folder kept on one side, no record of
    // that sync may read as a deletion.
    private static BaseClear Records(Row row, Exclusion rule) => rule.Kept == Kept.Both && row.OneSide == OneSidePolicy.RespectDeletes ? BaseClear.None : BaseClear.All;

    // To Not synced: rules under the folder stay. From Synced the baseline of clean rows stays only when the fresh caught-up check passed.
    private string StopSync(Row row, Exclusion? own, Kept? stored, Facts facts)
    {
        var key = PathNames.Key(row.Path);
        if (own != null) exclusions.Remove(own);
        exclusions.Add(new(row.Path, Kept.Both, now));
        ranges.RemoveWithin(key);
        effects.Add(new(key, stored == null && facts.CaughtUp.Contains(key) ? BaseClear.Unclean : BaseClear.All, false));
        return FolderStateOutcome.StopSync;
    }

    // To one side. The outcome is what the records show, so a preview, which has no caught-up check, says the same as the Save. A folder that
    // was never recorded, as every folder of a new pair, can have a copy there.
    private string Remove(Row row, Kept kept, ItemRow? root, bool waits, bool leftOut)
    {
        var side = kept == Kept.Remote ? Side.Local : Side.Remote;
        var nothing = waits && PendingRemoval.Of(row.Path, side, root) == null;
        if (waits) removals.Add(new(row.Path, side));
        else
        {
            // Its records replace every one in the folder, whose rules and removals One has ended; those of other folders are not read.
            ranges.RemoveWithin(PathNames.Key(row.Path));
            var (rules, effect) = new PairRules([], []).KeepOneSide(row.Path, kept, root);
            foreach (var rule in rules.Exclusions) exclusions.Add(rule);
            foreach (var removal in rules.Removals) removals.Add(removal);
            if (effect != null) { effects.Add(effect); nothing = true; }
        }
        return nothing && (leftOut || root != null) ? FolderStateOutcome.None
            : side == Side.Local ? FolderStateOutcome.RemovePc : FolderStateOutcome.RemoveDropbox;
    }
}
