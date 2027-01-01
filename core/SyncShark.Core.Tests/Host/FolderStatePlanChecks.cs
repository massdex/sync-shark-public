using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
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
        var (rules, effects, rows) = FolderStatePlan.Evaluate([new(path, state, differs, oneSide)],
            SettingsParser.Load(), pair, root == null ? [] : [root], Now, caught, _ => children ?? []);
        return (rules, effects, rows.Single());
    }
    /// <summary>Every pair of first-sync choices that a caller can send.</summary>
    internal static IEnumerable<(string Differs, string OneSide)> Choices => FolderStateChange.DiffersChoices.SelectMany(a => FolderStateChange.OneSideChoices
        .Where(b => FirstSyncRange.Refusal(a.Policy, b.Policy) == null).Select(b => (a.Word, b.Word)));

    /// <summary>The words of a first sync's two choices, the defaults for what is left out, and the refused ones.</summary>
    private static void CheckChoices()
    {
        var settings = SettingsParser.Load();
        string? reason = null;
        try { FolderStatePlan.Choices("newest", "match", settings); } catch (ArgumentException e) { reason = e.Message; }
        Check.Require(reason == Text.Get(TextKey.MatchNeedsWinner), "Newest wins with Match exactly must be rejected with its readable reason");
        Check.Require(FolderStatePlan.Choices(null, null, settings) == (FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), "app default is Newest wins with Respect deletes");
        Check.Require(FolderStatePlan.Choices("pc", null, settings) == (FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes), "omitted one-side choice uses the app default");
        Check.Require(FolderStatePlan.Choices("dropbox", "keep", settings) == (FirstRunPolicy.DropboxWins, OneSidePolicy.KeepEverything), "explicit Dropbox and Keep choices");
        foreach (var (differs, oneSide) in new (string?, string?)[] { ("bogus", null), (null, "bogus") })
        {
            try { FolderStatePlan.Choices(differs, oneSide, settings); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("Unknown first-sync choice was accepted");
        }
    }
    /// <summary>A folder that still syncs is stored as a removal that has not started: nothing else changes, the trees show the state it gets, it can
    /// be taken back or stopped as a whole, not in part, and a folder above replaces it and says so. When only the kept side has it yet, the box promises
    /// nothing and says that the change comes after the sync.</summary>
    private static void Waiting(PairDef synced)
    {
        foreach (var (state, side, kept, outcome) in new[] { (FolderStateChange.DropboxOnly, Side.Local, Kept.Remote, FolderStateOutcome.RemovePc), (FolderStateChange.PcOnly, Side.Remote, Kept.Local, FolderStateOutcome.RemoveDropbox) })
        {
            var root = Root("Up/A", true, true);
            var saved = Plan(synced, root, "Up/A", state);
            var pair = synced with { Rules = saved.Rules };
            Check.Require(saved.Rules.Exclusions.Count == 0 && saved.Rules.Removals.Single() == new PendingRemoval("Up/A", side) && saved.Effects.Count == 0 && saved.Row.Outcome == outcome && saved.Row.SyncsFirst(),
                $"{state}: a folder that still syncs was not only noted");
            var (rules, _, only) = Plan(synced, Root("Up/A", kept == Kept.Local, kept == Kept.Remote), "Up/A", state);
            Check.Require(rules.Removals.SequenceEqual(saved.Rules.Removals) && only.Outcome == FolderStateOutcome.None && only.SyncsFirst() && FolderChangeText.Explanation(only.Outcome, only.Path, "PC") == "" &&
                FolderChangeText.Nested(only) == Text.Get(TextKey.FolderSyncsFirst) + Environment.NewLine + Text.Get(TextKey.FolderLeaveUnchanged), state + ": the box hides that the other copy goes after the sync");
            Check.Require(saved.Rules.Shown.Single() == new Exclusion("Up/A", kept) && Plan(synced, null, "Up/A", state).Row.Outcome == outcome, state + ": the trees or the box of a new pair hide the removal");
            var stored = System.Text.Json.JsonSerializer.Deserialize<PairRules>(System.Text.Json.JsonSerializer.Serialize(saved.Rules, PairStore.Json), PairStore.Json)!;
            Check.Require(stored.Removals.SequenceEqual(saved.Rules.Removals), state + ": the removal changed in the store");
            var back = Plan(pair, root, "Up/A", FolderStateChange.Synced);
            Check.Require(back.Rules is { Exclusions.Count: 0, Removals.Count: 0, FirstSyncs.Count: 0 } && back.Effects.Count == 0 && back.Row.Outcome == FolderStateOutcome.None, state + ": ticking the folder again did more than end the removal");
            // Under a first sync that is still open it never goes by those choices, and it is scanned as far as the nearest one is.
            foreach (var scanned in new[] { true, false })
            {
                FirstSyncRange whole = new("", FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly, null, !scanned);
                FirstSyncRange up = new("Up", FirstRunPolicy.DropboxWins, OneSidePolicy.RespectDeletes, Earlier, !scanned);
                FirstSyncRange own = new("Up/A", FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly, Earlier, scanned);
                foreach (var open in new FirstSyncRange[][] { [whole with { Scanned = scanned }], [whole, up with { Scanned = scanned }], [whole, up, own] })
                {
                    var under = Plan(pair with { Rules = pair.Rules with { FirstSyncs = open } }, root, "Up/A", FolderStateChange.Synced);
                    Check.Require(under.Rules.FirstSyncs.SequenceEqual([.. open.Where(r => r.Path != "Up/A"), new("Up/A", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, Now, scanned)]),
                        $"{state}: ticked again under {open[^1]}: {string.Join(", ", under.Rules.FirstSyncs)}");
                    Check.Require(under.Rules is { Exclusions.Count: 0, Removals.Count: 0 } && under.Effects.Count == 0 && under.Row.Outcome == FolderStateOutcome.None, state + ": ticking the folder again under an open first sync cleared records or said more than that");
                }
                // A first sync still open on a folder inside it, and one beside it: the inner one keeps everything too with its own state of scanning, and the neighbour stays as it is.
                FirstSyncRange inner = new("Up/A/F", FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly, Earlier, !scanned);
                FirstSyncRange beside = new("Up/B", FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly, Earlier, scanned);
                foreach (var open in new FirstSyncRange[][] { [inner, beside], [whole with { Scanned = scanned }, inner, beside], [whole, up with { Scanned = scanned }, inner, beside], [whole, up, own, inner, beside] })
                {
                    var under = Plan(pair with { Rules = pair.Rules with { FirstSyncs = open } }, root, "Up/A", FolderStateChange.Synced);
                    var nearest = open.LastOrDefault(r => r.Path is "Up/A" or "Up" or "");
                    var expected = open.Where(r => r.Path is not ("Up/A" or "Up/A/F")).ToList();
                    expected.Add(inner with { Differs = FirstRunPolicy.NewestWins, OneSide = OneSidePolicy.KeepEverything, Since = Now });
                    if (nearest != null) expected.Add(nearest with { Path = "Up/A", Differs = FirstRunPolicy.NewestWins, OneSide = OneSidePolicy.KeepEverything, Since = Now });
                    Check.Require(under.Rules.FirstSyncs.OrderBy(r => r.Path, StringComparer.Ordinal).SequenceEqual(expected.OrderBy(r => r.Path, StringComparer.Ordinal)),
                        $"{state}: ticked again above {string.Join(", ", open.Select(r => r.Path))}: {string.Join(", ", under.Rules.FirstSyncs)}");
                    Check.Require(under.Rules is { Exclusions.Count: 0, Removals.Count: 0 } && under.Effects.Count == 0 && under.Row.Outcome == FolderStateOutcome.None, state + ": ticking the folder again above an open first sync inside it cleared records or said more than that");
                }
            }
            Check.Require(Plan(pair, root, "Up/A", state).Rules.Removals.SequenceEqual(saved.Rules.Removals), state + ": the same Save again changed the removal");
            Check.Require(Plan(pair, root, "Up/A", FolderStateChange.NotSynced, caught: true) is { Rules: { Removals.Count: 0, Exclusions: [{ Kept: Kept.Both }] }, Effects: [{ Clear: BaseClear.Unclean }] }, state + ": stopping sync was refused or lost the records");
            foreach (var inside in new[] { FolderStateChange.Synced, FolderStateChange.NotSynced, state })
            {
                string? said = null;
                try { Plan(pair, null, "Up/A/B", inside, children: ["B"]); } catch (InvalidDataException e) { said = e.Message; }
                Check.Require(said == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, "Up/A")), $"{state}: {inside} inside the folder was accepted");
            }
            foreach (var above in new[] { FolderStateChange.NotSynced, state })
                Check.Require(Plan(pair, Root("Up", true, true), "Up", above, caught: true) is { Row.Replaced: ["Up/A"] } over && over.Rules.Removals.All(r => r.Path == "Up") && over.Rules.Exclusions.Single().Path == "Up",
                    $"{state}: {above} above the folder left its removal or did not name it");
        }
        // The start writes what the Save writes for a folder in sync, and rules inside go only then.
        var nested = Pair(new Exclusion("A/B", Kept.Both, Earlier));
        var waits = Plan(nested, Root("A", true, true), "A", FolderStateChange.DropboxOnly);
        Check.Require(waits.Rules.Exclusions.Single().Path == "A/B" && waits.Row.Replaced.SequenceEqual(["A/B"]) && waits.Rules.Shown.Single().Path == "A", "A folder that waits lost the rule inside it");
        var (started, _) = waits.Rules.KeepOneSide("A", Kept.Remote, Root("A", true, true));
        var atOnce = Plan(nested, Root("A", true, true), "A", FolderStateChange.DropboxOnly, caught: true).Rules;
        Check.Require(started.Exclusions.SequenceEqual(atOnce.Exclusions) && started.Removals.SequenceEqual(atOnce.Removals) && started.Removals.Single().Started, "The start and the Save write different rules");
    }
    /// <summary>Whatever new states a folder and its items get in one Save, and whichever row comes first, each row shows the state from before the Save, with
    /// counts as old as that state. The host uses the first-sync choices of a row exactly when what the row starts from says so. It refuses a Save only
    /// for a folder or item that would go straight to the other side, or for an item that is to sync in a folder that is not, and answers every other one in full.</summary>
    private static void ShownUntilTheSave()
    {
        string[] states = [FolderStateChange.Synced, FolderStateChange.NotSynced, FolderStateChange.PcOnly, FolderStateChange.DropboxOnly];
        static bool Across(string from, string to) => (from, to) is (FolderStateChange.PcOnly, FolderStateChange.DropboxOnly) or (FolderStateChange.DropboxOnly, FolderStateChange.PcOnly);
        foreach (var kept in new Kept?[] { null, Kept.Both, Kept.Local, Kept.Remote })
            foreach (var folder in states)
                foreach (var item in states)
                    foreach (var parentFirst in new[] { true, false })
                    {
                        var before = FolderStateChange.Word(kept); var what = $"{before}, folder to {folder}, item to {item}, {(parentFirst ? "folder" : "item")} first";
                        FolderStateChange[] rows = [new("A", folder), new("A/X", item), new("A/Y", before == FolderStateChange.Synced && folder != before ? null : before), new("A/X/Deep")];
                        ItemRow[] roots = [Root("A", kept != Kept.Remote, kept != Kept.Local), .. rows.Skip(1).Select(row => Root(row.Path, true, true))];
                        // Never straight to the other side. An item that syncs again before its folder has ended the folder's rule already.
                        bool across = parentFirst ? Across(before, folder) || Across(folder, item) : Across(before, item) || item != FolderStateChange.Synced && Across(before, folder);
                        bool against = item == FolderStateChange.Synced && folder != FolderStateChange.Synced;
                        IReadOnlyList<FolderStateOutcome> Planned(params string[] listed) =>
                            FolderStatePlan.Evaluate(parentFirst ? rows : [.. Enumerable.Reverse(rows)], SettingsParser.Load(), kept is { } rule ? Pair(new Exclusion("A", rule)) : Pair(), roots, Now, true, _ => listed).Rows;
                        // The host lists what is in a folder only for some rows; a Save that contradicts itself is refused without that, too.
                        Check.Require(!against || Invalid(() => Planned()), what + ": without the folder's listing it is not refused");
                        IReadOnlyList<FolderStateOutcome> planned;
                        try { planned = Planned("X", "Y"); }
                        catch (ArgumentException) when (across || against) { continue; }
                        Check.Require(!across && !against && planned.Count == rows.Length, $"{what}: {planned.Count} answers");
                        foreach (var row in planned)
                        {
                            Check.Require(row.Displayed == before && row.Counts == (kept == null ? FolderStateOutcome.Current : FolderStateOutcome.LastKnown), $"{what}: until the Save it is not {row}");
                            Check.Require(FolderChangeBatch.OffersChoices(row.Stored, row.State) == (row.Outcome == FolderStateOutcome.SyncAgain), $"{what}: the choices are not those of {row}");
                        }
                    }
        // Also a rule and a waiting removal of an item itself, which the new state of the folder replaces.
        var own = Pair(new Exclusion("A", Kept.Both), new Exclusion("A/X", Kept.Remote)); own = own with { Rules = own.Rules with { Removals = [new("A/Y", Side.Remote)] } };
        var replaced = FolderStatePlan.Evaluate([.. new[] { "A", "A/X", "A/Y" }.Select(path => new FolderStateChange(path, FolderStateChange.PcOnly))], SettingsParser.Load(), own, [Root("A/X", true, true)], Now, true, _ => []).Rows;
        Check.Require(replaced.Select(row => row.Displayed).SequenceEqual([FolderStateChange.NotSynced, FolderStateChange.NotSynced, FolderStateChange.PcOnly]), $"A replaced rule or removal is not shown: {string.Join(", ", replaced)}");
    }
    private static bool Invalid(Action plan) { try { plan(); return false; } catch (ArgumentException) { return true; } }

    /// <summary>A refusal with only a bare word gives the general sentence, and a catalogue sentence with its filled places stays.</summary>
    private static void RefusalWords()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var app = LogFiles.OpenApp(directory.FullName);
            var general = Text.Get(TextKey.RequestFailed);
            static Exception Caught(Func<Exception> make) { try { throw make(); } catch (Exception e) { return e; } }
            foreach (var (error, status) in new (Exception, string)[] {
                (Caught(() => new InvalidDataException("Root")), ApiResult.Refused),
                (Caught(() => new ArgumentException(nameof(FolderStatePlan))), ApiResult.Invalid),
                (Caught(() => new KeyNotFoundException(nameof(FolderStatePlan))), ApiResult.Absent) })
            {
                var reply = HostDispatch.Failed(error);
                Check.Require(reply is { Refusal: TextKey.RequestFailed } && reply.Status == status && reply.Reason == general && reply.ShownReason() == general,
                    $"{error.GetType().Name} with only a bare word showed {reply.ShownReason() ?? reply.Status}");
            }
            var filled = Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, "Up/A"));
            var sentence = HostDispatch.Failed(Caught(() => new InvalidDataException(filled)));
            Check.Require(sentence is { Status: ApiResult.Refused, Refusal: null, Reason: var text } && text == filled && sentence.ShownReason() == filled,
                $"Our filled sentence was replaced by {sentence.ShownReason()}");
            var whole = HostDispatch.Failed(Caught(() => new InvalidDataException(Text.Get(TextKey.GoogleFoldersOnly))));
            Check.Require(whole is { Refusal: TextKey.GoogleFoldersOnly } && whole.ShownReason() == Text.Get(TextKey.GoogleFoldersOnly),
                $"Our whole sentence lost its key: {whole.Refusal}");
            var lines = RunLogChecks.ProcessLines(directory.FullName);
            Check.Require(lines.Any(line => line.Contains("InvalidDataException: Root", StringComparison.Ordinal)),
                "The reason of the bare refusal did not reach the log");
        }
        finally { directory.Delete(true); }
    }

    /// <summary>A Save whose folder got another neighbour since it was listed changes nothing. The client gets the stale code, by which both apps list
    /// the folders again, and the general sentence to show; the same Save with the new list is made.</summary>
    private static async Task StaleSave()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var api = new HostApi(f.Host, f.Commands);
        foreach (var name in new[] { "a", "b" }) f.Cloud.User.CreateFolder("/Pair A/Parent/" + name);
        Task<ApiResult> Save(FolderStateChange row, params string[] shown) => api.Call("pair.setExclusion",
            new SetExclusion(pair.Id, [row], Siblings: shown.Length == 0 ? null : new Dictionary<string, string[]> { ["Parent"] = shown }));
        IEnumerable<string> LeftOut() => f.Host.Store!.Pairs.Find(pair.Id)!.Rules.Exclusions.Select(e => e.Path);
        Check.Require((await Save(new("Parent", FolderStateChange.NotSynced))).IsOk(), "Setup: the folder was not left out");
        var tick = new FolderStateChange("Parent/a", FolderStateChange.Synced, null, FolderStateChange.Keep);
        var stale = await Save(tick, "a");
        Check.Require(stale is { Status: ApiResult.Refused, Reason: ApiResult.Stale, Refusal: TextKey.RequestFailed } && stale.ShownReason() == Text.Get(TextKey.RequestFailed)
            && LeftOut().SequenceEqual(["Parent"]), $"A Save made for an older list answered {stale.Status} {stale.Reason} {stale.Refusal}");
        var saved = await Save(tick, "a", "b");
        Check.Require(saved.IsOk() && LeftOut().SequenceEqual(["Parent/b"]), $"The Save with the new list answered {saved.Status} {saved.ShownReason()}");
    }

    /// <summary>A Save of folders beside each other costs the same work for each folder, however many there are.</summary>
    private static async Task StagingGrowth()
    {
        async Task<long> Allocated(int siblings)
        {
            var pair = Pair(); var selection = new FolderSelection(); selection.Load(pair);
            selection.SetFolder(SetExclusion.Remote, "/Pair", false);
            foreach (var kept in new[] { "Kept", "Other" }) selection.SetFolder(SetExclusion.Remote, "/Pair/" + kept, true);
            var children = Enumerable.Range(0, siblings).Select(i => new FolderChild("Folder" + i, true)).Concat([new("Kept", true), new("Other", true)]).ToArray();
            var draft = new FolderDraft(); draft.Stage("Folder0/Below", FolderStateChange.NotSynced);
            long before = GC.GetTotalAllocatedBytes(true);
            await selection.StageUnchanged(pair, draft, (_, _) => Task.FromResult(children));
            long bytes = GC.GetTotalAllocatedBytes(true) - before;
            Check.Require(draft.Staged.Count == siblings && draft.Staged.Values.All(s => s == FolderStateChange.DropboxOnly) && draft.Staged.ContainsKey("Folder0"),
                "A Save of the shown ticks did not stage one one-side outcome for each unticked folder, or left an outcome staged below one");
            return bytes;
        }
        await Allocated(1); // Loading the code allocates too.
        // Twice the folders is twice the work; a scan for each folder would be four times.
        long small = await Allocated(250), large = await Allocated(500);
        Check.Require(large < small * 3, $"Staging folders beside each other grows faster than their number: {small} -> {large} bytes");
    }

    /// <summary>The plan of folders beside each other costs the same work for each folder: folders that sync first, folders in sync, and folders
    /// that sync again in one that did not. Reading the record of another folder makes its key, which allocates.</summary>
    private static void PlanGrowth()
    {
        foreach (var (what, state, inSync, pair) in new[] { ("waiting", FolderStateChange.DropboxOnly, false, Pair()), ("in sync", FolderStateChange.DropboxOnly, true, Pair()),
            ("syncing again", FolderStateChange.Synced, false, Pair(new Exclusion("Top", Kept.Both, Earlier))) })
        {
            long Allocated(int siblings)
            {
                var names = Enumerable.Range(0, siblings * 2).Select(i => "Folder" + i).ToArray();
                var paths = names.Take(siblings).Select(name => "Top/" + name).ToArray();
                var rows = paths.Select(path => FolderStatePlan.Parse(new(path, state), SettingsParser.Load())).ToArray();
                var roots = paths.Select(path => Root(path, true, true)).ToDictionary(r => r.Key);
                var keys = inSync ? roots.Keys.ToHashSet() : [];
                var facts = new FolderStatePlan.Facts(keys, keys, _ => names);
                long before = GC.GetTotalAllocatedBytes(true);
                var (rules, _, _) = new FolderStatePlan(pair, roots.GetValueOrDefault, Now).Apply(rows, facts);
                long bytes = GC.GetTotalAllocatedBytes(true) - before;
                Check.Require(state == FolderStateChange.Synced ? rules.FirstSyncs.Count == siblings && rules.Exclusions.Count == siblings
                    : rules.Removals.Count == siblings && rules.Removals.All(r => r.Started == inSync), what + ": the plan is not one outcome for each folder");
                return bytes;
            }
            Allocated(1); // Loading the code allocates too.
            long small = Allocated(250), large = Allocated(500);
            Check.Require(large < small * 3, $"The plan of folders {what} grows faster than their number: {small} -> {large} bytes");
        }
    }

    public static async Task Run()
    {
        await StagingGrowth();
        PlanGrowth();
        CheckChoices();
        var drive = Pair() with { Provider = PairDef.GoogleDrive };
        var remove = Plan(drive, Root("A", true, true), "A", FolderStateChange.PcOnly).Row;
        var keptLocal = drive with { Rules = Pair(new Exclusion("A", Kept.Local)).Rules };
        var copy = Plan(keptLocal, Root("A", true, false), "A", FolderStateChange.Synced).Row;
        Check.Require(remove.Outcome == FolderStateOutcome.RemoveDropbox && remove.Reachable.Contains(remove.State) &&
            copy.Outcome == FolderStateOutcome.CopyToDropbox && copy.Reachable.Contains(copy.State), $"Drive previews: {remove}, {copy}");
        var service = ClientText.Service(drive);
        Check.Require(FolderChangeText.Explanation(remove.Outcome, remove.Path, "PC", service) == "Nothing is removed from Google Drive." &&
            FolderChangeText.Counts(remove, service) == "" && FolderChangeText.Nested(remove, service) == "", "Drive promised removal");
        Check.Require(FolderChangeText.Explanation(copy.Outcome, copy.Path, "PC", service) == "Files on this PC are not sent to Google Drive.", "Drive promised upload");
        Check.Require(FolderChangeText.Counts(remove) == "Any copy of the folder, including ignored files" &&
            FolderChangeText.Nested(remove) == Text.Get(TextKey.FolderSyncsFirst) + Environment.NewLine + Text.Get(TextKey.FolderLeaveUnchanged), "Dropbox lost removal details");
        RefusalWords();
        await StaleSave();
        ShownUntilTheSave();
        var overlapping = Pair(new Exclusion("A/B", Kept.Both), new Exclusion("A", Kept.Local));
        var index = FolderDraft.Index(overlapping.Rules.Exclusions); var draft = new FolderDraft(); draft.Load(index.States, index.Below);
        foreach (var (path, expected) in new[] { ("A/B/C", FolderStateChange.NotSynced), ("A/B", FolderStateChange.NotSynced), ("A/D", FolderStateChange.PcOnly) }) {
            var stored = Plan(overlapping, null, path, null).Row.Stored;
            Check.Require(stored == expected && draft.CurrentState(path) == stored && draft.Outcome(path) == stored &&
                draft.Tick(path, "remote") == FolderDraft.SideIncluded(stored, "remote"), "Editor and planner disagree on the nearest rule");
        }
        draft.Stage("A/B/C", FolderStateChange.Synced);
        Check.Require(draft.Tick("A/B", "remote") == null, "Staging a child did not invalidate its parent's tick");
        draft.Unstage("A/B/C");
        Check.Require(draft.Tick("A/B", "remote") == false, "Removing the last staged child left a mixed tick");
        var synced = Pair();
        var other = FolderStatePlan.Evaluate([new("A", FolderStateChange.DropboxOnly)], SettingsParser.Load(), synced, [Root("B", true, true)], Now, true, _ => []);
        Check.Require(other.Rules.Removals.Count == 0 && other.Rows.Single().Counts == FolderStateOutcome.NotKnown && other.Effects.Single().Clear == BaseClear.All,
            "A different root cannot supply a removal identity or counts");
        var normalized = FolderStatePlan.Evaluate([new(@"A\B", FolderStateChange.NotSynced)], SettingsParser.Load(), synced, [], Now, true, _ => []);
        Check.Require(normalized.Rows.Single().Path == "A/B" && normalized.Effects.Single() == new RangeEffect(PathNames.Key("A/B"), BaseClear.Unclean, false),
            "The caught-up proof follows the parsed path");
        // S to N: Since = now; the baseline of clean rows stays only after a passed fresh caught-up check.
        var stop = Plan(synced, Root("A", true, true), "A", FolderStateChange.NotSynced, caught: true);
        Check.Require(stop.Rules.Exclusions.Single() == new Exclusion("A", Kept.Both, Now) && stop.Effects.Single() == new RangeEffect(PathNames.Key("A"), BaseClear.Unclean, false) && stop.Row.Outcome == FolderStateOutcome.StopSync, "S to N keeps clean baseline after a passed check");
        Check.Require(Plan(synced, Root("A", true, true), "A", FolderStateChange.NotSynced).Effects.Single().Clear == BaseClear.All, "S to N without a fresh caught-up proof clears the range baseline");
        // S to D and S to P pin the removal to the root's identity.
        var toD = Plan(synced, Root("A", true, true), "A", FolderStateChange.DropboxOnly, caught: true);
        Check.Require(toD.Rules.Exclusions.Single().Kept == Kept.Remote && toD.Rules.Removals.Single() == new PendingRemoval("A", Side.Local, "42") && toD.Effects.Count == 0 && toD.Row.Outcome == FolderStateOutcome.RemovePc, "S to D writes a pinned PC removal");
        var toP = Plan(synced, Root("A", true, true), "A", FolderStateChange.PcOnly, caught: true);
        Check.Require(toP.Rules.Removals.Single() == new PendingRemoval("A", Side.Remote, "id:dbx") && toP.Row.Outcome == FolderStateOutcome.RemoveDropbox, "S to P writes a pinned Dropbox removal");
        Check.Require(Plan(synced, Root("A", false, true), "A", FolderStateChange.DropboxOnly, caught: true) is var none && none.Row.Outcome == FolderStateOutcome.None && none.Rules.Removals.Count == 0 && none.Effects.Single().Clear == BaseClear.All, "Nothing on the PC: no removal, baseline cleared now");
        Waiting(synced);
        // N to S under each B: a range with the chosen A and B and the rule's Since; rows due; the baseline is kept only under Respect deletes.
        var notSynced = Pair(new Exclusion("A", Kept.Both, Earlier));
        foreach (var (word, b) in new[] { (FolderStateChange.Keep, OneSidePolicy.KeepEverything), (FolderStateChange.Respect, OneSidePolicy.RespectDeletes), (FolderStateChange.Match, OneSidePolicy.MatchExactly) })
        {
            var back = Plan(notSynced, Root("A", true, true), "A", FolderStateChange.Synced, "pc", word);
            Check.Require(back.Rules.Exclusions.Count == 0 && back.Rules.FirstSyncs.Single() == new FirstSyncRange("A", FirstRunPolicy.LocalWins, b, Earlier) &&
                back.Effects.Single() == new RangeEffect(PathNames.Key("A"), b == OneSidePolicy.RespectDeletes ? BaseClear.None : BaseClear.All, true) && back.Row.Outcome == FolderStateOutcome.SyncAgain, $"N to S under {b}");
        }
        Check.Require(Invalid(() => Plan(notSynced, null, "A", FolderStateChange.Synced, "newest", "match")), "Newest wins with Match exactly is refused");
        var onlyDropbox = Pair(new Exclusion("A", Kept.Remote));
        Check.Require(Invalid(() => Plan(onlyDropbox, Root("A", false, true), "A", FolderStateChange.PcOnly)), "D to P is offered only from D*");
        // D*: a created folder at the rule path shows as Not synced; Keep not synced, Sync again and remove again.
        var appeared = Root("A", true, true);
        var shown = Plan(onlyDropbox, appeared, "A", null);
        Check.Require(shown.Row is { Appeared: true, Displayed: FolderStateChange.NotSynced, Stored: FolderStateChange.DropboxOnly } && shown.Rules.Exclusions.SequenceEqual(onlyDropbox.Rules.Exclusions) && shown.Rules.Removals.Count == 0, "D* is displayed as Not synced and a report changes nothing");
        Check.Require(Plan(onlyDropbox, appeared, "A", FolderStateChange.NotSynced).Rules.Exclusions.Single() == new Exclusion("A", Kept.Both, Now), "D* to N");
        // D and P to S, with a recorded copy on the other side or without, for the folder and for one in it: it syncs by the ordinary rules, whatever
        // choices a caller sends.
        var copySentences = ClientText.Get(ClientKey.KeepEverythingEffect) + Environment.NewLine + ClientText.Get(ClientKey.FirstSyncNewestEffect);
        foreach (var (kept, outcome) in new[] { (Kept.Remote, FolderStateOutcome.CopyToPc), (Kept.Local, FolderStateOutcome.CopyToDropbox) })
            foreach (var there in new[] { false, true })
                foreach (var (differs, oneSide) in Choices)
                {
                    var (pair, root, what) = (Pair(new Exclusion("A", kept)), there ? appeared : Root("A", kept == Kept.Local, kept == Kept.Remote), $"{kept}, a copy on the other side {there}, sent {differs} and {oneSide}");
                    var again = Plan(pair, root, "A", FolderStateChange.Synced, differs, oneSide);
                    Check.Require(again.Rules.FirstSyncs.Single() == new FirstSyncRange("A", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, Now) && again.Effects.Single() == new RangeEffect(PathNames.Key("A"), BaseClear.All, true) &&
                        again.Row.Appeared == there && again.Row.Outcome == outcome && !FolderChangeBatch.OffersChoices(again.Row.Stored, again.Row.State) &&
                        FolderChangeText.Nested(again.Row) == copySentences, $"{what}: {again.Rules.FirstSyncs.Single()}, {again.Row}");
                    var below = Plan(pair, root, "A/In", FolderStateChange.Synced, differs, oneSide, children: ["In", "Other"]);
                    Check.Require(below.Rules.FirstSyncs.SequenceEqual(again.Rules.FirstSyncs) && below.Rules.Exclusions.Single() == new Exclusion("A/Other", kept) && below.Row.Outcome == outcome && FolderChangeText.Nested(below.Row) == copySentences, $"{what}, a folder in it: {below.Rules.FirstSyncs.Single()}, {below.Row}");
                }
        Check.Require(shown.Row.Reachable.Contains(FolderStateChange.PcOnly) && shown.Row.Reachable.Contains(FolderStateChange.DropboxOnly), "D* offers both one-side outcomes");
        Check.Require(Plan(onlyDropbox, appeared, "A", FolderStateChange.PcOnly).Rules.Removals.Single() == new PendingRemoval("A", Side.Remote, "id:dbx"), "D* to P removes the Dropbox copy");
        var removedAgain = Plan(onlyDropbox, appeared, "A", FolderStateChange.DropboxOnly);
        Check.Require(removedAgain.Rules.Removals.Single() == new PendingRemoval("A", Side.Local, "42"), "D* to D removes again through Save");
        var fileRoot = appeared with { Local = new LocalFacts(false, 7, 5, 99) };
        Check.Require(Plan(onlyDropbox, fileRoot, "A", FolderStateChange.DropboxOnly).Rules.Removals.Single() == new PendingRemoval("A", Side.Local, "7", "5:99"), "a file at the rule path is pinned with its version");
        // A pending removal finishes first: its folder, and anything in it, cannot change until then. A report still answers, and a folder above may change.
        var pending = Pair(new Exclusion("A", Kept.Remote)) with { Rules = new([new("A", Kept.Remote)], [], Removals: [new("A", Side.Local, "42")]) };
        foreach (var (path, state) in new[] { ("A", FolderStateChange.NotSynced), ("A", FolderStateChange.Synced), ("A", FolderStateChange.DropboxOnly), ("A/B", FolderStateChange.Synced), ("A/B", FolderStateChange.NotSynced), ("A/B", FolderStateChange.DropboxOnly) })
        {
            string? said = null;
            try { Plan(pending, Root("A", true, true), path, state, children: ["B", "C"]); } catch (InvalidDataException e) { said = e.Message; }
            Check.Require(said == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, "A")), $"{path} to {state} changed a folder that is still being removed: {said}");
        }
        Check.Require(Plan(pending, Root("A", true, true), "A/B", null).Rules.Removals.Count == 1, "A report changed a pending removal");
        var above = pending with { Rules = new([new("Up/A", Kept.Remote)], [], Removals: [new("Up/A", Side.Local, "42")]) };
        Check.Require(Plan(above, Root("Up", true, true), "Up", FolderStateChange.NotSynced).Rules is { Exclusions.Count: 2 } stopped && stopped.Removals.SequenceEqual(above.Rules.Removals), "A folder above a pending removal could not change, or ended the removal");
        // When the folder above syncs again, a removal that runs goes on and one that has not started is taken back; a row for the folder being removed is refused.
        var running = notSynced with { Rules = new([new("A", Kept.Both, Earlier), new("A/B", Kept.Remote)], [], Removals: [new("A/B", Side.Local, "42"), new("A/C", Side.Local)]) };
        var ticked = Plan(running, Root("A", true, true), "A", FolderStateChange.Synced);
        Check.Require(ticked.Rules.Exclusions.SequenceEqual([new Exclusion("A/B", Kept.Remote)]) && ticked.Rules.Removals.SequenceEqual([new PendingRemoval("A/B", Side.Local, "42")]) && ticked.Rules.FirstSyncs.Single().Path == "A" && ticked.Row.Replaced.SequenceEqual(["A/C"]),
            $"A tick above a running removal left {string.Join(", ", ticked.Rules.Exclusions)} and {string.Join(", ", ticked.Rules.Removals)}");
        var both = new[] { "A", "A/B" }.Select(path => FolderStatePlan.Parse(new(path, FolderStateChange.Synced), SettingsParser.Load())).ToArray();
        string? refused = null;
        try { new FolderStatePlan(running, _ => null, Now).Apply(both, new(new HashSet<string>(), new HashSet<string>(), _ => ["B", "C"])); } catch (InvalidDataException e) { refused = e.Message; }
        Check.Require(refused == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, "A/B")), $"A tick above and on a folder that is being removed: {refused ?? "accepted"}");
        // Rule replacement: D/P replace nested rules; N leaves them.
        var nested = Pair(new Exclusion("A/B", Kept.Both, Earlier));
        var replace = Plan(nested, Root("A", true, true), "A", FolderStateChange.DropboxOnly, caught: true);
        Check.Require(replace.Rules.Exclusions.Single().Path == "A" && replace.Row.Replaced.SequenceEqual(["A/B"]), "a one-side target replaces nested rules and lists them");
        Check.Require(Plan(nested, Root("A", true, true), "A", FolderStateChange.NotSynced).Rules.Exclusions.Count == 2, "a Not synced target leaves nested rules");
        // A folder to one side is refused while a removal inside it that has started keeps the other side; the same side, and the Save after that removal ended, are accepted.
        foreach (var (inner, state, expectRefused) in new[] {
            (new PendingRemoval("A/B", Side.Remote, "42"), FolderStateChange.DropboxOnly, true),
            (new PendingRemoval("A/B", Side.Local, "id:dbx"), FolderStateChange.PcOnly, true),
            (new PendingRemoval("A/B", Side.Remote, "42"), FolderStateChange.PcOnly, false) })
        {
            var insideRemoval = Pair() with { Rules = new PairRules([], [], Removals: [inner]) };
            string? oppositeSaid = null;
            try
            {
                var accepted = Plan(insideRemoval, Root("A", true, true), "A", state, caught: true);
                Check.Require(!expectRefused && accepted.Rules.Exclusions.Single() == new Exclusion("A", state == FolderStateChange.DropboxOnly ? Kept.Remote : Kept.Local),
                    $"{state} above a removal keeping the same side: {accepted.Row.Outcome}");
            }
            catch (InvalidDataException e)
            {
                oppositeSaid = e.Message;
                Check.Require(expectRefused, $"{state} above a removal keeping the same side was refused: {oppositeSaid}");
            }
            Check.Require(!expectRefused || oppositeSaid == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, inner.Path)),
                $"{state} above a removal keeping the other side: {oppositeSaid ?? "accepted"}");
            var endedInner = insideRemoval with { Rules = insideRemoval.Rules with { Removals = [] } };
            var afterEnded = Plan(endedInner, Root("A", true, true), "A", state, caught: true);
            Check.Require(afterEnded.Rules.Exclusions.Single() == new Exclusion("A", state == FolderStateChange.DropboxOnly ? Kept.Remote : Kept.Local)
                && afterEnded.Rules.Removals.Single().Path == "A", $"{state} after the inner removal ended: {afterEnded.Row.Outcome}");
        }

        // A removal inside the folder that has not started keeps the other side: the choice above replaces it and names it.
        foreach (var (inner, state, kept) in new[] {
            (new PendingRemoval("A/B", Side.Remote), FolderStateChange.DropboxOnly, Kept.Remote),
            (new PendingRemoval("A/B", Side.Local), FolderStateChange.PcOnly, Kept.Local) })
        {
            var waitingInner = Pair() with { Rules = new PairRules([], [], Removals: [inner]) };
            var waitingAccepted = Plan(waitingInner, Root("A", true, true), "A", state, caught: true);
            Check.Require(waitingAccepted.Rules.Exclusions.Single() == new Exclusion("A", kept), $"{state} above a waiting removal keeping the other side lost its rule: {waitingAccepted.Row.Outcome}");
            Check.Require(waitingAccepted.Rules.Removals is [{ Path: "A", Kept: var remaining }] && remaining == kept && waitingAccepted.Row.Replaced.SequenceEqual([inner.Path]),
                $"{state} above a waiting removal should replace it with a single removal of A on the other side: {string.Join(", ", waitingAccepted.Rules.Removals)}");
        }

        // A folder given to one side is held against the removals that stood before the Save, whichever row comes first.
        foreach (var (inner, folder, parent) in new[] {
            (new PendingRemoval("A/M/B", Side.Remote, "42"), FolderStateChange.PcOnly, FolderStateChange.DropboxOnly),
            (new PendingRemoval("A/M/B", Side.Local, "42"), FolderStateChange.DropboxOnly, FolderStateChange.PcOnly) })
        {
            var opening = Pair() with { Rules = new PairRules([new("A", Kept.Both, Earlier)], [], Removals: [inner]) };
            var rows = new[] { new FolderStateChange("A/M", folder), new FolderStateChange("A", parent) };
            foreach (var order in new[] { rows, rows.Reverse().ToArray() })
            {
                ItemRow[] roots = [Root("A", true, true), Root("A/M", true, true)];
                string? said = null;
                try
                {
                    FolderStatePlan.Evaluate(order, SettingsParser.Load(), opening, roots, Now, true, _ => []);
                }
                catch (InvalidDataException e)
                {
                    said = e.Message;
                }
                Check.Require(said == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, inner.Path)), $"A Save of A/M to {folder} and A to {parent}: {said ?? "accepted"}");
            }
        }

        // Two started removals below the folder: the opposite one is second, and it is the one the refusal names.
        foreach (var (first, second, state) in new[] {
            (new PendingRemoval("A/B", Side.Local, "42"), new PendingRemoval("A/C", Side.Remote, "id:dbx"), FolderStateChange.DropboxOnly),
            (new PendingRemoval("A/B", Side.Remote, "42"), new PendingRemoval("A/C", Side.Local, "id:dbx"), FolderStateChange.PcOnly) })
        {
            var twoStarted = Pair() with { Rules = new PairRules([new("A", Kept.Both, Earlier)], [], Removals: [first, second]) };
            string? said = null;
            try
            {
                Plan(twoStarted, Root("A", true, true), "A", state, caught: true);
            }
            catch (InvalidDataException e)
            {
                said = e.Message;
            }
            Check.Require(said == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, second.Path)), $"{state} above two started removals: {said ?? "accepted"}");
        }

        await using (var fixture = new HostContractChecks.Fixture())
        {
            await fixture.Start();
            var storedPair = await fixture.AddPaused("Pair A");
            var storedRemoval = new PendingRemoval("Up/A", Side.Remote, "42");
            await fixture.Host.Store!.Pairs.SetRulesAsync(storedPair.Id, rules => rules with { Removals = [storedRemoval] }, default);
            var hostApi = new HostApi(fixture.Host, fixture.Commands);
            var reply = await hostApi.Call("pair.setExclusion", new SetExclusion(storedPair.Id, [new("Up", FolderStateChange.DropboxOnly)]));
            var after = fixture.Host.Store.Pairs.Find(storedPair.Id)!;
            Check.Require(reply is { Status: ApiResult.Refused, Reason: var sentence } && sentence == Text.Get(TextKey.FolderStillRemoving, (TextArg.Path, storedRemoval.Path))
                && after.Rules.Exclusions.Count == 0 && after.Rules.Removals.SequenceEqual([storedRemoval]),
                $"A Save above a started removal was answered {reply.Status} {reply.ShownReason()} and left {after.Rules.Exclusions.Count} rules, {after.Rules.Removals.Count} removals");
        }
        // Partial selection: siblings keep the folder's state and Since; the folder becomes a pending range; no removal.
        var partial = Plan(notSynced, null, "A/Keep", FolderStateChange.Synced, children: ["Keep", "Other", "file.txt"]);
        Check.Require(partial.Rules.Exclusions.Select(e => (e.Path, e.Kept, e.Since)).OrderBy(e => e.Path).SequenceEqual([("A/file.txt", Kept.Both, (DateTimeOffset?)Earlier), ("A/Other", Kept.Both, Earlier)]) &&
            partial.Rules.FirstSyncs.Single() == new FirstSyncRange("A", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, Earlier) && partial.Rules.Removals.Count == 0 && partial.Effects.Single() == new RangeEffect(PathNames.Key("A"), BaseClear.None, true), "partial selection");
        Check.Require(Plan(notSynced, null, "A/Keep", FolderStateChange.Synced, oneSide: FolderStateChange.Keep, children: ["Keep", "Other"]).Effects.Single() == new RangeEffect(PathNames.Key("A"), BaseClear.All, true), "partial selection under Keep everything");
        // The other order: the folder is ticked and an item in it keeps its state. It goes on under the rule of the folder; one with another state gets its own.
        foreach (var (pair, state) in new[] { (notSynced, FolderStateChange.NotSynced), (onlyDropbox, FolderStateChange.DropboxOnly) })
        {
            var rows = new[] { ("A", FolderStateChange.Synced), ("A/Other", state) }.Select(row => FolderStatePlan.Parse(new(row.Item1, row.Item2), SettingsParser.Load())).ToArray();
            var kept = new FolderStatePlan(pair, key => key == PathNames.Key("A/Other") ? Root("A/Other", true, true) : null, Now).Apply(rows, new(new HashSet<string>(), new HashSet<string>(), _ => []));
            Check.Require(kept.Rules.Exclusions.SequenceEqual([pair.Rules.Exclusions.Single() with { Path = "A/Other" }]) && kept.Rules.Removals.Count == 0 && kept.Effects.Single().Key == PathNames.Key("A") && kept.Rows[1].Outcome == FolderStateOutcome.None,
                $"{state}: an item that keeps its state in a ticked folder got {string.Join(", ", kept.Rules.Exclusions)} and {string.Join(", ", kept.Rules.Removals)}");
        }
        foreach (var (records, counts) in new (ItemRow[], string)[] { ([], FolderStateOutcome.NotKnown), ([Root("A/Other", false, true)], FolderStateOutcome.LastKnown) })
        {
            var own = FolderStatePlan.Evaluate([new("A", FolderStateChange.Synced), new("A/Other", FolderStateChange.NotSynced)], SettingsParser.Load(), onlyDropbox, records, Now, false, _ => []);
            Check.Require(own.Rules.Exclusions.Single() == new Exclusion("A/Other", Kept.Both, Now), counts + ": an item with another state than its ticked folder had kept the folder's rule");
            Check.Require(own.Rows[1] is { Stored: FolderStateChange.Synced, Displayed: FolderStateChange.DropboxOnly } row && row.Counts == counts, $"Until the Save the item is as its folder was, not {own.Rows[1]}");
        }
        Check.Require(Plan(notSynced, null, "A/Inner", FolderStateChange.NotSynced).Rules.Exclusions.Count == 2, "a nested folder given its own state stores its own rule");
        Check.Require(Invalid(() => Plan(synced, null, "", FolderStateChange.NotSynced)), "the pair root is never a state path");
    }
}
