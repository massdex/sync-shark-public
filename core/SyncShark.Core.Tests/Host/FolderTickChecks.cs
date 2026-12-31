using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>From the ticks on the screen to the rules of the Save: whatever was clicked first, the pair ends as the screen showed it.</summary>
internal static class FolderTickChecks
{
    private const string Pc = OptionKeys.LocalValue, Dropbox = SetExclusion.Remote;
    private static readonly string[] Items = ["A", "A/B", "A/B/D", "A/B/E", "A/C", "F"];
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch.AddDays(100);

    private static PairDef Pair(params Exclusion[] rules) => new("p", "Pair A", @"C:\Pair", "/Pair", "dropbox", "account", new(rules, []), null, null);
    private static string[] Children(string folder) => [.. Items.Where(item => PathNames.Parent(item) == folder).Select(PathNames.Name)];
    private static FolderDraft Draft(PairDef pair)
    {
        var index = FolderDraft.Index(pair.Rules.Shown); var draft = new FolderDraft(); draft.Load(index.States, index.Below, pair.Rules.Removals);
        return draft;
    }
    private static string Tick(bool? tick) => tick switch { true => "x", false => "o", null => "-" };
    private static string Screen(FolderDraft draft) => string.Join(' ', Items.Select(item => Tick(draft.Tick(item, Pc)) + Tick(draft.Tick(item, Dropbox))));
    private static string Said(IEnumerable<KeyValuePair<string, string>> rows) => string.Join(' ', rows.Select(row => row.Key + "=" + row.Value));

    private static async Task<(string Rows, int Listings)> Rows(PairDef pair, FolderDraft draft)
    {
        int read = 0; var listings = new FolderListings(); // The apps read a folder once for all of a Save.
        var rows = await draft.Rows(pair, (side, address) => listings.Get(side, address, () => {
            read++;
            return Task.FromResult<FolderChild[]>([.. Children(FolderSelection.Relative(side, side == Pc ? pair.LocalRoot : pair.RemoteRoot, address)!).Select(name => new FolderChild(name, true))]);
        }));
        return (Said(rows), read);
    }
    /// <summary>The pair after this draft's Save, planned by the host's own planner; null when it refuses to move a folder straight to the other side.</summary>
    private static async Task<PairDef?> Saved(PairDef pair, FolderDraft draft, bool caughtUp)
    {
        await Rows(pair, draft);
        var rows = draft.InOrder.Select(row => FolderStatePlan.Parse(new(row.Key, row.Value), SettingsParser.Load())).ToArray();
        var proven = caughtUp ? rows.Select(row => PathNames.Key(row.Path)).ToHashSet() : [];
        try { return pair with { Rules = new FolderStatePlan(pair, _ => null, Now).Apply(rows, new(proven, proven, Children)).Rules }; }
        catch (ArgumentException e) when (e.Message != nameof(FolderStatePlan.Row.Synced) && rows.Any(row => row.Target is Kept.Local && draft.CurrentState(row.Path) == FolderStateChange.DropboxOnly || row.Target is Kept.Remote && draft.CurrentState(row.Path) == FolderStateChange.PcOnly)) { return null; }
    }
    private static FolderDraft Clicked(PairDef pair, string clicks)
    {
        var draft = Draft(pair);
        foreach (var click in clicks.Split(' ')) { var (side, path) = (click[0] == 'p' ? Pc : Dropbox, click[2..]); draft.Toggle(side, path, false); }
        return draft;
    }

    /// <summary>Every order of clicks that ends in one screen sends the same rows. p: is a click in the tree of the PC, d: one in that of Dropbox.</summary>
    private static async Task Orders()
    {
        Exclusion pcOnly = new("A", Kept.Local), both = new("A", Kept.Both), inside = new("A/B", Kept.Both);
        foreach (var (name, pair, screen, rows, orders) in new (string, PairDef, string, string, string[])[] {
            ("two folders beside each other", Pair(), "-- oo oo oo xx xo", "A/B=both F=dropbox", ["p:A/B d:A/B d:F", "d:F d:A/B p:A/B", "d:A/B d:F p:A/B"]),
            ("a folder and one in it", Pair(), "-- xx xx xx ox xx", "A/C=pc", ["p:A p:A/B", "p:A/C", "p:A/B p:A/C p:A/B"]),
            ("inside a left-out folder, then the folder above", Pair(pcOnly), "xx xx xx xx xx xx", "A=synced", ["p:A/B p:A", "p:A", "p:A/C p:A/B p:A"]),
            ("a Not synced folder in one unticked on one side", Pair(both, inside), "xo xo xo xo xo xx", "A=dropbox", ["p:A", "d:A p:A d:A", "p:A d:A d:A"]),
            ("a dash ticks all of the folder", Pair(both, inside), "xx xx xx xx xx xx", "A=synced A/B=synced", ["p:A d:A", "d:A p:A", "p:A/B d:A/B p:A"]),
            ("a second click unticks all of it", Pair(inside), "ox ox ox ox ox xx", "A=pc", ["p:A p:A", "d:A p:A", "p:A d:A p:A p:A p:A d:A"]),
            ("a rule in a rule, and something ticked in both", Pair(pcOnly, inside), "-- -- xx oo ox xx", "A/B/D=synced", ["p:A/B/D d:A/B/D", "d:A/B/D p:A/B/D"]),
            ("an item in a left-out folder ticked on the PC only", Pair(both), "-- oo oo oo xo xx", "A=synced A/B=both A/C=dropbox", ["p:A/C", "p:A d:A p:A/B d:A/B d:A/C"]),
            ("an item in a left-out folder ticked in Dropbox only", Pair(both), "-- oo oo oo ox xx", "A=synced A/B=both A/C=pc", ["d:A/C", "p:A d:A p:A/B d:A/B p:A/C"]) })
            foreach (var clicks in orders)
            {
                var draft = Clicked(pair, clicks); var shown = Screen(draft); var sent = (await Rows(pair, draft)).Rows;
                Check.Require(shown == screen && sent == rows, $"{name}, {clicks}: screen {shown}, rows {sent}");
                Check.Require(Screen(draft) == screen, $"{name}, {clicks}: reading the rows changed the screen to {Screen(draft)}");
                var saved = await Saved(pair, draft, false);
                Check.Require(saved != null && Screen(Draft(saved)) == screen, $"{name}, {clicks}: the pair ends as {(saved == null ? "refused" : Screen(Draft(saved)))}");
            }
    }

    private static string Rules(PairDef pair) => string.Join(' ', pair.Rules.Exclusions.Cast<object>().Concat(pair.Rules.FirstSyncs).Concat(pair.Rules.Removals)
        .Select(rule => rule.ToString()).Order(StringComparer.Ordinal));

    /// <summary>"Left out, then one item ticked" and "ticked, then the others left out" end in one screen, so the pair gets the same rules, and an item that
    /// comes later syncs.</summary>
    private static async Task BothWays()
    {
        Exclusion since = new("A", Kept.Both, Now.AddDays(-1)), pcOnly = new("A", Kept.Local), dropboxOnly = new("A", Kept.Remote);
        foreach (var (name, pair, left, ticked) in new[] {
            ("on the PC", Pair(), "p:A p:A/C", "p:A/B"),
            ("in Dropbox", Pair(), "d:A d:A/C", "d:A/B"),
            ("on both sides", Pair(), "p:A d:A p:A/C d:A/C", "p:A/B d:A/B"),
            ("an item deeper in it", Pair(), "p:A p:A/B/D", "p:A/C p:A/B/E"),
            ("saved as left out", Pair(since), "p:A/C d:A/C", "p:A d:A p:A/B d:A/B"),
            ("saved as only on the PC", Pair(pcOnly), "p:A/C", "p:A p:A/B"),
            ("saved as only in Dropbox", Pair(dropboxOnly), "d:A/C", "d:A d:A/B"),
            ("saved as left out, ticked on the PC only", Pair(since), "p:A/C", "p:A d:A p:A/B d:A/B d:A/C"),
            ("saved as left out, ticked in Dropbox only", Pair(since), "d:A/C", "p:A d:A p:A/B d:A/B p:A/C"),
            ("saved as only on the PC, an item left out in Dropbox too", Pair(pcOnly), "d:A/C", "p:A p:A/B p:A/C d:A/C") })
            foreach (var caughtUp in new[] { false, true })
            {
                FolderDraft first = Clicked(pair, left), second = Clicked(pair, ticked);
                Check.Require(Screen(first) == Screen(second), $"{name}: the two orders show {Screen(first)} and {Screen(second)}");
                PairDef one = (await Saved(pair, first, caughtUp))!, other = (await Saved(pair, second, caughtUp))!;
                Check.Require(Rules(one) == Rules(other), $"{name}: the two orders save {Rules(one)} and {Rules(other)}");
                foreach (var side in new[] { Pc, Dropbox }) Check.Require(Draft(one).Tick("A/later", side) == true, $"{name}: an item that comes later stays out: {Rules(one)}");
            }
    }

    /// <summary>A folder with a removal on it or in it keeps its rule at a Save, and the removal stays.</summary>
    private static async Task RemovalInside()
    {
        static PairDef Removing(string path, params Exclusion[] rules)
        {
            var pair = Pair(rules);
            return pair with { Rules = pair.Rules with { Removals = [new(path, Side.Remote, "id:" + path)] } };
        }
        var itself = Removing("A", new Exclusion("A", Kept.Local)); var draft = Clicked(itself, "d:A/C");
        var sent = (await Rows(itself, draft)).Rows; var refused = false;
        try { await Saved(itself, draft, false); } catch (InvalidDataException) { refused = true; }
        Check.Require(sent == "A/C=both" && refused, $"A choice in a folder that is being removed sent {sent}{(refused ? "" : " and was accepted")}");
        var below = Removing("A/B", new("A", Kept.Both, Now.AddDays(-1)), new("A/B", Kept.Local)); draft = Clicked(below, "p:A/C");
        sent = (await Rows(below, draft)).Rows; var saved = (await Saved(below, draft, false))!;
        Check.Require(sent == "A/C=dropbox" && Rules(saved) == Rules(below with { Rules = below.Rules with { Exclusions = [.. below.Rules.Exclusions, new("A/C", Kept.Remote)] } }),
            $"A folder with a removal in it was split: {sent}, {Rules(saved)}");
    }

    // Every item keeps the tick it showed. A dash says only that the items in a folder differ from it; when all listed ones agree, it is gone after the Save.
    private static bool Ends(string shown, string saved) => shown.Zip(saved).All(tick => tick.First == '-' || tick.First == tick.Second);

    /// <summary>Every screen that clicks can reach from these rules is the state of the pair after its Save, or is refused, whatever was clicked first.</summary>
    private static async Task EveryScreen()
    {
        foreach (var rules in new Exclusion[][] { [], [new("A", Kept.Local)], [new("A", Kept.Both), new("A/B", Kept.Both)], [new("A/B", Kept.Remote)], [new("A", Kept.Local), new("A/B", Kept.Both)] })
        {
            var pair = Pair(rules); var seen = new HashSet<string>(); var saves = 0; var answers = new Dictionary<(string Screen, bool CaughtUp), bool>();
            var open = new Queue<Dictionary<string, string>>([[]]);
            while (open.TryDequeue(out var staged))
            {
                foreach (var side in new[] { Pc, Dropbox }) foreach (var item in Items)
                {
                    var draft = Draft(pair); draft.RestoreStaged(staged); draft.Toggle(side, item, false);
                    if (seen.Add(Said(draft.Staged.OrderBy(row => row.Key)))) open.Enqueue(draft.Staged.ToDictionary());
                }
                foreach (var caughtUp in new[] { false, true })
                {
                    var draft = Draft(pair); draft.RestoreStaged(staged); var shown = Screen(draft);
                    var saved = await Saved(pair, draft, caughtUp);
                    if (!answers.TryAdd((shown, caughtUp), saved != null))
                        Check.Require(answers[(shown, caughtUp)] == (saved != null), $"{Said(rules.Select(r => KeyValuePair.Create(r.Path, r.Kept.ToString())))} with {Said(staged)} shows {shown} and is {(saved == null ? "refused" : "saved")}, but not after other clicks");
                    if (saved == null) continue;
                    saves++;
                    Check.Require(Ends(shown, Screen(Draft(saved))), $"{Said(rules.Select(r => KeyValuePair.Create(r.Path, r.Kept.ToString())))} with {Said(staged)} shows {shown} and ends as {Screen(Draft(saved))}");
                }
            }
            Check.Require(saves > seen.Count, "Most screens were refused, not saved");
        }
    }

    /// <summary>A Save lists only the folders in which the ticks differ, and those above an item that was left out on both sides and is ticked on one.</summary>
    private static async Task Listings()
    {
        foreach (var (pair, clicks, expected) in new[] { (Pair(), "p:A d:F", 0), (Pair(new Exclusion("A", Kept.Both)), "p:A/B d:A/B", 0), (Pair(), "p:A p:A/B", 2), (Pair(), "p:A p:A/B/D", 4),
            (Pair(new Exclusion("A", Kept.Both)), "p:A", 2), (Pair(new Exclusion("A", Kept.Both)), "p:A/B", 4), (Pair(new Exclusion("A", Kept.Local)), "d:A/C", 4) })
        {
            var (_, listings) = await Rows(pair, Clicked(pair, clicks));
            Check.Require(listings == expected, $"{clicks}: {listings} listings instead of {expected}");
        }
    }

    /// <summary>An item left out on both sides that only one side holds syncs when it is ticked there, and its line says so before the Save. With both copies
    /// one tick keeps the item on one side.</summary>
    private static async Task OneCopy()
    {
        Exclusion x = new("X", Kept.Both), folder = new("A", Kept.Both), inside = new("X/I", Kept.Both);
        foreach (var isFolder in new[] { true, false })
        foreach (var (name, rules, pc, dropbox, clicks, item, expected) in new (string, Exclusion[], string[], string[], string, string, string)[] {
            ("only on the PC", [x], ["X"], [], "p:X", "X", "X=synced"),
            ("only in Dropbox", [x], [], ["X"], "d:X", "X", "X=synced"),
            ("in a left-out folder that both sides have, only on the PC", [folder], ["A", "A/X"], ["A"], "p:A/X", "A/X", "A/X=synced"),
            ("in a left-out folder that both sides have, only in Dropbox", [folder], ["A"], ["A", "A/X"], "d:A/X", "A/X", "A/X=synced"),
            ("in a left-out folder that only the PC has", [folder], ["A", "A/X"], [], "p:A/X", "A/X", "A/X=synced"),
            ("in a left-out folder that only Dropbox has", [folder], [], ["A", "A/X"], "d:A/X", "A/X", "A/X=synced"),
            ("both copies, ticked on the PC", [x], ["X"], ["X"], "p:X", "X", "X=dropbox"),
            ("both copies, ticked in Dropbox", [x], ["X"], ["X"], "d:X", "X", "X=pc"),
            ("both copies, ticked on both sides", [x], ["X"], ["X"], "p:X d:X", "X", "X=synced"),
            ("with a left-out folder in it", [x, inside], ["X", "X/I"], [], "p:X", "X", "X=synced X/I=synced"),
            ("with a folder in it unticked again", [x], ["X", "X/I", "X/J"], [], "p:X p:X/I", "X/J", "X/J=synced") })
        {
            if (!isFolder && pc.Concat(dropbox).Any(path => PathNames.Parent(path) == "X")) continue; // A file holds nothing.
            var pair = Pair(rules); var listings = new FolderListings(); var what = $"{(isFolder ? "a folder" : "a file")} {name}";
            Task<FolderChild[]> List(string side, string address) => listings.Get(side, address, () => {
                var parent = FolderSelection.Relative(side, side == Pc ? pair.LocalRoot : pair.RemoteRoot, address)!;
                return Task.FromResult<FolderChild[]>([.. (side == Pc ? pc : dropbox).Where(path => PathNames.Parent(path) == parent).Select(path => new FolderChild(PathNames.Name(path), isFolder || path == "A"))]);
            });
            var draft = Clicked(pair, clicks); var sent = Said(await draft.Rows(pair, List));
            Check.Require(sent == expected, $"{what}: {sent}");
            var state = expected.Split(' ').Select(row => row.Split('=')).Single(row => row[0] == item)[1];
            var shown = Clicked(pair, clicks).Displayed(item, false, pair, listings);
            Check.Require(shown == state, $"{what}: shown as {shown}");
        }
    }

    /// <summary>In a new pair an item that only one side holds syncs when it is ticked there; one that the user left unticked there stays out.</summary>
    private static async Task NewPair()
    {
        string[] onPc = ["A", "B", "D", "P", "P/Q", "P/R"], inDropbox = ["A", "B", "C", "E", "C/N"];
        FolderChild[] Named(string[] items, string parent) => [.. items.Where(item => PathNames.Parent(item) == parent).Select(item => new FolderChild(PathNames.Name(item), true))];
        // A dash is a folder in which the ticks differ: it alone has no state of its own.
        foreach (var (name, pc, dropbox, expected, dash) in new[] {
            ("a folder only in Dropbox was not ticked by itself", new[] { "+A", "+B" }, new[] { "+" }, "D=pc P=pc", ""),
            ("a folder only on the PC was not ticked by itself", ["+"], ["+A", "+B"], "C=dropbox E=dropbox", ""),
            ("only what the user left unticked stays out", ["+", "-D"], ["+", "-E"], "D=pc E=dropbox", ""),
            ("one folder ticked in a folder that only the PC has", ["+A", "+B", "+P/Q"], ["+A", "+B"], "C=both D=both E=both P/R=both", "P") })
        {
            var pair = Pair(); var selection = new FolderSelection(); var listings = new FolderListings();
            foreach (var (side, root, ticks) in new[] { (Pc, pair.LocalRoot, pc), (Dropbox, pair.RemoteRoot, dropbox) })
                foreach (var tick in ticks) selection.SetFolder(side, FolderSelection.Child(side, root, tick[1..]), tick[0] == '+');
            Task<FolderChild[]> List(string side, string address) => listings.Get(side, address, () => {
                var folder = FolderSelection.Relative(side, side == Pc ? pair.LocalRoot : pair.RemoteRoot, address)!; var items = side == Pc ? onPc : inDropbox;
                return folder.Length == 0 || items.Contains(folder) ? Task.FromResult(Named(items, folder)) : throw new IOException(folder + " is not there");
            });
            var rows = await selection.Project(List);
            var sent = string.Join(' ', rows.Select(row => row.Path + "=" + row.State));
            Check.Require(sent == expected, $"{name}: {sent}");
            foreach (var item in onPc.Union(inDropbox))
                Check.Require(selection.Outcome(item, pair, listings) == (item == dash ? null : rows.FirstOrDefault(row => row.Path == item || PathNames.Parent(item) == row.Path)?.State ?? FolderStateChange.Synced),
                    $"{name}: {item} is shown as {selection.Outcome(item, pair, listings)}");
        }
    }

    // Projecting a preview must not turn inherited ticks into independent choices for the next edit.
    private static async Task SaveChoices()
    {
        var pair = Pair(); var editor = Clicked(pair, "p:A d:A d:A/B"); var draft = editor.Copy();
        Check.Require((await Rows(pair, draft.Copy())).Rows == "A/B=pc A/C=both", "The first preview lost a sibling");
        draft.Choose("A/B", FolderStateChange.NotSynced, false);
        Check.Require((await Rows(pair, draft.Copy())).Rows == "A=both" && editor.Tick("A", Pc) == null, "Save expanded the original ticks");
        foreach (var caught in new[] { false, true }) {
            var saved = (await Saved(pair, draft.Copy(), caught))!;
            Check.Require(Rules(saved) == Rules((await Saved(pair, Clicked(pair, "p:A d:A"), caught))!) && Draft(saved).Tick("A/later", Pc) == false,
                "Choosing the last child separately left a later file syncing");
            var split = (await Saved(pair, editor.Copy(), caught))!;
            Check.Require(Draft(split).Tick("A/later", Pc) == true, "A partly ticked folder kept a later file out");
        }
        var nested = Pair(new Exclusion("A", Kept.Both), new Exclusion("A/B/D", Kept.Both));
        var mixed = Clicked(nested, "d:A/C"); mixed.Choose("A", FolderStateChange.Synced, false);
        Check.Require(Rules((await Saved(nested, mixed, false))!) == Rules((await Saved(nested, Clicked(nested, "d:A/C p:A"), false))!) &&
            mixed.Tick("A/B/D", Pc) == true, "Synced on the dash missed a collapsed grandchild");
    }

    private static async Task ReturnedCopy()
    {
        foreach (var kept in new[] { Kept.Local, Kept.Remote }) {
            var pair = Pair(new Exclusion("A", kept));
            foreach (var mixed in new[] { false, true }) {
                var draft = Draft(pair);
                if (mixed) {
                    draft.Toggle(kept == Kept.Local ? Pc : Dropbox, "A/B", false);
                    draft.Toggle(kept == Kept.Local ? Dropbox : Pc, "A/C", false);
                    Check.Require(draft.Tick("A", Pc, true) == null, "The returned folder must start on a dash");
                } else { draft.SetIncluded(Pc, "A", true, true); draft.SetIncluded(Dropbox, "A", true, true); }
                var tree = draft.Copy();
                if (mixed) tree.Toggle(Pc, "A", true);
                tree.Toggle(Pc, "A", true); tree.Toggle(Dropbox, "A", true);
                draft.Choose("A", FolderStateChange.NotSynced, true);
                var saved = (await Saved(pair, draft, false))!;
                Check.Require(Rules(saved) == Rules((await Saved(pair, tree, false))!) && draft.Staged.GetValueOrDefault("A") == FolderStateChange.NotSynced &&
                    Draft(saved).Tick("A/later", kept == Kept.Local ? Pc : Dropbox) == false, "Choosing Not synced after a copy returned split the folder");
            }
        }
    }

    private static async Task SingleCopyChoices()
    {
        foreach (var side in new[] { Pc, Dropbox }) {
            var pair = Pair(); var listings = new FolderListings(); var draft = Clicked(pair, "p:A d:A d:A/B");
            Task<FolderChild[]> List(string where, string address) => listings.Get(where, address, () =>
                Task.FromResult<FolderChild[]>(where == side ? [new("B", true), new("C", false)] : [new("B", true)]));
            var rows = await draft.Copy().Rows(pair, List);
            var changes = rows.Select(row => new FolderStateChange(row.Key, row.Value)).ToArray();
            var item = FolderStatePlan.Evaluate(changes, SettingsParser.Load(), pair, [], Now, true, Children).Rows.Single(row => row.Path == "A/C");
            var offered = FolderDraft.Choices(item, pair, listings).ToArray();
            Check.Require(item.State == FolderStateChange.NotSynced && draft.Tick(item.Path, side) == false && offered.Contains(item.State) &&
                offered.Contains(FolderStateChange.Synced) && !offered.Contains(side == Pc ? FolderStateChange.DropboxOnly : FolderStateChange.PcOnly),
                $"Wrong states offered for a file only on {side}");
        }
    }

    public static async Task Run() { await Orders(); await BothWays(); await RemovalInside(); await EveryScreen(); await Listings(); await OneCopy(); await NewPair(); await SaveChoices(); await ReturnedCopy(); await SingleCopyChoices(); }
}
