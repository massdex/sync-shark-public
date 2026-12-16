using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>Transitions as planned by one Save, without I/O.</summary>
internal static class FolderStatePlanChecks
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(100);
    private static readonly DateTimeOffset Earlier = Now.AddDays(-1);
    private static PairDef Pair(params Exclusion[] rules) => new("p", "Pair A", @"C:\Pair", "/Pair", "dropbox", "account", new(rules, []), null, null);
    private static ItemRow Root(string path, bool pc, bool dropbox) => new(PathNames.Key(path), path, pc ? "x" : null, dropbox ? "x" : null,
        pc ? new LocalFacts(true, 42, 0, 0) : null, dropbox ? new RemoteFacts(true, "id:dbx", null, null, 0, 0) : null, null, 0, null);
    private static (PairRules Rules, IReadOnlyList<RangeEffect> Effects, FolderStateOutcome Row) Plan(PairDef pair, ItemRow? root, string path, string? state,
        string? differs = null, string? oneSide = null, bool caught = false, IReadOnlyList<string>? children = null)
    {
        var (rules, effects, rows) = FolderStatePlan.Evaluate(new(path, state, differs, oneSide),
            SettingsParser.Load(), pair, root, Now, caught, children);
        return (rules, effects, rows.Single());
    }
    private static bool Invalid(Action plan) { try { plan(); return false; } catch (ArgumentException) { return true; } }

    public static Task Run()
    {
        var overlapping = Pair(new Exclusion("A/B", Kept.Both), new Exclusion("A", Kept.Local));
        var index = FolderDraft.Index(overlapping.Rules.Exclusions); var draft = new FolderDraft(); draft.Load(index.States, index.Below);
        foreach (var (path, expected) in new[] { ("A/B/C", FolderStateChange.PcOnly), ("A/B", FolderStateChange.NotSynced) }) {
            var stored = Plan(overlapping, null, path, null).Row.Stored;
            Check.Require(stored == expected && draft.CurrentState(path) == stored && draft.Outcome(path) == stored &&
                draft.Tick(path, "remote") == FolderDraft.SideIncluded(stored, "remote"), "Editor inherits the planner's outermost rule unless the folder has its own");
        }
        draft.Stage("A/B/C", FolderStateChange.Synced);
        Check.Require(draft.Tick("A/B", "remote") == null, "Staging a child did not invalidate its parent's tick");
        draft.Unstage("A/B/C");
        Check.Require(draft.Tick("A/B", "remote") == false, "Removing the last staged child left a mixed tick");
        var synced = Pair();
        var other = FolderStatePlan.Evaluate(new("A", FolderStateChange.DropboxOnly), SettingsParser.Load(), synced, Root("B", true, true), Now, false, null);
        Check.Require(other.Rules.Removals.Count == 0 && other.Rows.Single().Counts == FolderStateOutcome.NotKnown && other.Effects.Single().Clear == BaseClear.All,
            "A different root cannot supply a removal identity or counts");
        var normalized = FolderStatePlan.Evaluate(new(@"A\B", FolderStateChange.NotSynced), SettingsParser.Load(), synced, null, Now, true, null);
        Check.Require(normalized.Rows.Single().Path == "A/B" && normalized.Effects.Single() == new RangeEffect(PathNames.Key("A/B"), BaseClear.Unclean, false),
            "The caught-up proof follows the parsed path");
        // S to N: Since = now; the baseline of clean rows stays only after a passed fresh caught-up check.
        var stop = Plan(synced, Root("A", true, true), "A", FolderStateChange.NotSynced, caught: true);
        Check.Require(stop.Rules.Exclusions.Single() == new Exclusion("A", Kept.Both, Now) && stop.Effects.Single() == new RangeEffect(PathNames.Key("A"), BaseClear.Unclean, false) && stop.Row.Outcome == FolderStateOutcome.StopSync, "S to N keeps clean baseline after a passed check");
        Check.Require(Plan(synced, Root("A", true, true), "A", FolderStateChange.NotSynced).Effects.Single().Clear == BaseClear.All, "S to N without a fresh caught-up proof clears the range baseline");
        // S to D and S to P pin the removal to the root's identity.
        var toD = Plan(synced, Root("A", true, true), "A", FolderStateChange.DropboxOnly);
        Check.Require(toD.Rules.Exclusions.Single().Kept == Kept.Remote && toD.Rules.Removals.Single() == new PendingRemoval("A", Side.Local, "42") && toD.Effects.Count == 0 && toD.Row.Outcome == FolderStateOutcome.RemovePc, "S to D writes a pinned PC removal");
        var toP = Plan(synced, Root("A", true, true), "A", FolderStateChange.PcOnly);
        Check.Require(toP.Rules.Removals.Single() == new PendingRemoval("A", Side.Remote, "id:dbx") && toP.Row.Outcome == FolderStateOutcome.RemoveDropbox, "S to P writes a pinned Dropbox removal");
        Check.Require(Plan(synced, Root("A", false, true), "A", FolderStateChange.DropboxOnly) is var none && none.Row.Outcome == FolderStateOutcome.None && none.Rules.Removals.Count == 0 && none.Effects.Single().Clear == BaseClear.All, "Nothing on the PC: no removal, baseline cleared now");
        // N to S under each B: a range with the chosen A and B and the rule's Since; rows due; baseline kept.
        var notSynced = Pair(new Exclusion("A", Kept.Both, Earlier));
        foreach (var (word, b) in new[] { (FolderStateChange.Keep, OneSidePolicy.KeepEverything), (FolderStateChange.Respect, OneSidePolicy.RespectDeletes), (FolderStateChange.Match, OneSidePolicy.MatchExactly) })
        {
            var back = Plan(notSynced, Root("A", true, true), "A", FolderStateChange.Synced, "pc", word);
            Check.Require(back.Rules.Exclusions.Count == 0 && back.Rules.FirstSyncs.Single() == new FirstSyncRange("A", FirstRunPolicy.LocalWins, b, Earlier) &&
                back.Effects.Single() == new RangeEffect(PathNames.Key("A"), BaseClear.None, true) && back.Row.Outcome == FolderStateOutcome.SyncAgain, $"N to S under {b}");
        }
        Check.Require(Invalid(() => Plan(notSynced, null, "A", FolderStateChange.Synced, "newest", "match")), "Newest wins with Match exactly is refused");
        // D to S and P to S copy the kept side, with no chooser.
        var onlyDropbox = Pair(new Exclusion("A", Kept.Remote));
        var copy = Plan(onlyDropbox, Root("A", false, true), "A", FolderStateChange.Synced, "pc", "match");
        Check.Require(copy.Rules.FirstSyncs.Single() == new FirstSyncRange("A", FirstRunPolicy.DropboxWins, OneSidePolicy.CopyOnly, Now) && copy.Row.Outcome == FolderStateOutcome.CopyToPc, "D to S copies from Dropbox, ignoring A and B");
        Check.Require(Plan(Pair(new Exclusion("A", Kept.Local)), Root("A", true, false), "A", FolderStateChange.Synced).Rules.FirstSyncs.Single().Differs == FirstRunPolicy.LocalWins, "P to S copies from the PC");
        Check.Require(Invalid(() => Plan(onlyDropbox, Root("A", false, true), "A", FolderStateChange.PcOnly)), "D to P is offered only from D*");
        // D*: a created folder at the rule path shows as Not synced; Keep not synced, Sync again and remove again.
        var appeared = Root("A", true, true);
        var shown = Plan(onlyDropbox, appeared, "A", null);
        Check.Require(shown.Row is { Appeared: true, Displayed: FolderStateChange.NotSynced, Stored: FolderStateChange.DropboxOnly } && shown.Rules.Exclusions.SequenceEqual(onlyDropbox.Rules.Exclusions) && shown.Rules.Removals.Count == 0, "D* is displayed as Not synced and a report changes nothing");
        Check.Require(Plan(onlyDropbox, appeared, "A", FolderStateChange.NotSynced).Rules.Exclusions.Single() == new Exclusion("A", Kept.Both, Now), "D* to N");
        Check.Require(Plan(onlyDropbox, appeared, "A", FolderStateChange.Synced).Rules.FirstSyncs.Single().OneSide == OneSidePolicy.RespectDeletes, "D* to S uses the chooser, not CopyOnly");
        Check.Require(shown.Row.Reachable.Contains(FolderStateChange.PcOnly) && shown.Row.Reachable.Contains(FolderStateChange.DropboxOnly), "D* offers both one-side outcomes");
        Check.Require(Plan(onlyDropbox, appeared, "A", FolderStateChange.PcOnly).Rules.Removals.Single() == new PendingRemoval("A", Side.Remote, "id:dbx"), "D* to P removes the Dropbox copy");
        var again = Plan(onlyDropbox, appeared, "A", FolderStateChange.DropboxOnly);
        Check.Require(again.Rules.Removals.Single() == new PendingRemoval("A", Side.Local, "42"), "D* to D removes again through Save");
        var fileRoot = appeared with { Local = new LocalFacts(false, 7, 5, 99) };
        Check.Require(Plan(onlyDropbox, fileRoot, "A", FolderStateChange.DropboxOnly).Rules.Removals.Single() == new PendingRemoval("A", Side.Local, "7", "5:99"), "a file at the rule path is pinned with its version");
        // A later Save at or above a pending removal deletes it (paused pair).
        var pending = Pair(new Exclusion("A", Kept.Remote)) with { Rules = new([new("A", Kept.Remote)], [], Removals: [new("A", Side.Local, "42")]) };
        Check.Require(Plan(pending, Root("A", true, true), "A", FolderStateChange.NotSynced).Rules.Removals.Count == 0, "Keep not synced deletes the pending removal");
        Check.Require(Plan(pending, Root("A", true, false), "A", FolderStateChange.Synced).Rules.Removals.Count == 0, "Sync again deletes the pending removal");
        // Rule replacement: D/P replace nested rules; N leaves them.
        var nested = Pair(new Exclusion("A/B", Kept.Both, Earlier));
        var replace = Plan(nested, Root("A", true, true), "A", FolderStateChange.DropboxOnly);
        Check.Require(replace.Rules.Exclusions.Single().Path == "A" && replace.Row.Replaced.SequenceEqual(["A/B"]), "a one-side target replaces nested rules and lists them");
        Check.Require(Plan(nested, Root("A", true, true), "A", FolderStateChange.NotSynced).Rules.Exclusions.Count == 2, "a Not synced target leaves nested rules");
        // Partial selection: siblings keep the folder's state and Since; the folder becomes a pending range; no removal.
        var partial = Plan(notSynced, null, "A/Keep", FolderStateChange.Synced, children: ["Keep", "Other", "file.txt"]);
        Check.Require(partial.Rules.Exclusions.Select(e => (e.Path, e.Kept, e.Since)).OrderBy(e => e.Path).SequenceEqual([("A/file.txt", Kept.Both, (DateTimeOffset?)Earlier), ("A/Other", Kept.Both, Earlier)]) &&
            partial.Rules.FirstSyncs.Single() == new FirstSyncRange("A", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Earlier) && partial.Rules.Removals.Count == 0, "partial selection");
        Check.Require(Plan(notSynced, null, "A/Inner", FolderStateChange.NotSynced).Rules.Exclusions.Count == 2, "a nested folder given its own state stores its own rule");
        Check.Require(Invalid(() => Plan(synced, null, "", FolderStateChange.NotSynced)), "the pair root is never a state path");
        return Task.CompletedTask;
    }
}
