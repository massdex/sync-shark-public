using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>Names Windows cannot use: the name rule's repair, the rename Preview over the whole set, and the Character grouping.</summary>
internal static class NoticeRenameChecks
{
    private const string Names = nameof(TextKey.FailNameForbidden), InUse = nameof(TextKey.FailLocalInUse);

    public static async Task Run()
    {
        Repairs();
        OwnRowIsNoClash();
        await Preview();
    }

    // Case 11: each refused part is repaired by the same rule that refused it; Swap gives one part its own replacement.
    private static void Repairs()
    {
        foreach (var (name, expected) in new[] {
            ("a:b.txt", "a_b.txt"), ("q?\"<>|*.txt", "q______.txt"), ("end.", "end_"), ("end ", "end_"), ("CON", "CON_"), ("con.txt", "con_.txt"),
            ("LPT1.log", "LPT1_.log"), ("COM¹", "COM¹_"), ("CON.", "CON__"), ("a:b?.", "a_b__"), ("fine.txt", "fine.txt") })
        {
            var repaired = PathNames.WindowsName(name, PathNames.DefaultReplacement);
            Check.Require(repaired == expected && PathNames.IsWindowsName(repaired), $"{name} was repaired to {repaired}, not {expected}");
        }
        Check.Require(PathNames.WindowsName("a:b?.", "_", ":", "-") == "a-b__", "Swap did not give the other refused parts the default");
        Check.Require(PathNames.WindowsName("end.", "_", PathNames.EndsWithDot, "x") == "endx", "Swap of the final dot did not use its replacement");
        Check.Require(RenameChecks.Resolve("a:b?.", Names, _ => null, null, "-")?.NewName == "a-b--", "Swap with no part did not give every refused part its replacement");
        var still = PathNames.WindowsName("a:", "_", ":", ".");
        Check.Require(still == "a." && !PathNames.IsWindowsName(still), "A repair that is still unusable was not reported as unusable");
        foreach (var (path, target, part) in new[] { ("a/b:c/d:e", "a/b:c", ":"), ("CON/x", "CON", PathNames.ReservedName), ("a/x.", "a/x.", PathNames.EndsWithDot),
            ("A:", "A:", ":"), ("a/b /c", "a/b ", PathNames.EndsWithSpace), ("CON.a:b", "CON.a:b", PathNames.ReservedName) })
            Check.Require(PathNames.WindowsTarget(path) == (target, part), $"The refused target of {path} was {PathNames.WindowsTarget(path)}");
        Check.Require(PathNames.WindowsTarget("ok/fine.txt") == null, "A usable path had a refused target");
        Check.Require(PathNames.RefusedCharacter("a:b") == ':' && PathNames.RefusedCharacter("a/b") == '/' && PathNames.RefusedCharacter("-") == null,
            "A replacement's refused character was not found");
    }

    // A Dropbox rename to a name Windows refuses leaves the PC copy, with the notice, at the old name; the default new name is often that
    // old name. Renaming back is not a clash while that PC copy is still the one last synced with the Dropbox item and Dropbox holds nothing
    // at the old name; a replaced PC file, an occupied Dropbox name or any other recorded item at the new name is a clash.
    private static void OwnRowIsNoClash()
    {
        static ItemRow Row(string path, string? note, long? local, string? id, BaseFacts? synced = null) => new(PathNames.Key(path), path, null, null,
            local is { } file ? new LocalFacts(false, file, 1, 1) : null, id == null ? null : new RemoteFacts(false, id, "rev", "hash", 1, 1), synced, 0, note);
        static BaseFacts Synced(long file, string id) => new(false, file, 1, 1, id, "rev", "hash", 1, 1);
        RenameOutcome? Back(ItemRow own)
        {
            var rows = new[] { own, Row("a:b", null, null, "id:a:b"), Row("c_d", null, 3, null), Row("c:d", Names, null, "id:c:d") }.ToDictionary(r => r.Key);
            ItemRow? Find(string key) => rows.GetValueOrDefault(key);
            ItemRow? Visible(string path) => Find(PathNames.Key(path)) is { LastError: not null } row ? row : null;
            var renames = new[] { RenameChecks.Resolve("a_b", Names + "	a:b", Find)!, RenameChecks.Resolve("c:d", Names, Find)! };
            Check.Require(renames.Select(r => (r.Target, r.NewName)).SequenceEqual([("a:b", "a_b"), ("c:d", "c_d")]), "Setup: the renames resolved to " + string.Join(", ", renames.Select(r => (r.Target, r.NewName))));
            var checks = RenameChecks.Check(renames, Visible, Find);
            Check.Require(checks[1].Refusal == RenameOutcome.Clash, "The rename onto another recorded item was " + checks[1].Refusal);
            return checks[0].Refusal;
        }
        Check.Require(Back(Row("a_b", Names + "	a:b", 1, null, Synced(1, "id:a:b"))) == null, "The rename back to the notice's own PC copy was a clash");
        Check.Require(Back(Row("a_b", Names + "	a:b", 2, null, Synced(1, "id:a:b"))) == RenameOutcome.Clash, "The rename back onto a replaced PC file was not a clash");
        Check.Require(Back(Row("a_b", Names + "	a:b", 1, "id:other", Synced(1, "id:a:b"))) == RenameOutcome.Clash, "The rename back onto an occupied Dropbox name was not a clash");
        Check.Require(Back(Row("a_b", Names + "	a:b", 1, null)) == RenameOutcome.Clash, "The rename back onto a PC file never synced with the item was not a clash");
    }

    private static async Task Preview()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var api = new HostApi(f.Host, f.Commands);
        var instance = ((HostInfo)(await Send("host.get", new { }, null)).Value!).Instance;
        Task<ApiResult> Send(string method, object input, string? id) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, JsonSerializer.SerializeToElement(input, ApiWire.Json), id)), default);
        async Task<RenameLine[]> Rename(object input)
        {
            var reply = await Send("item.rename", input, instance);
            return reply.Value is Page<RenameLine> { Next: null } page ? [.. page.Items] : throw new InvalidDataException("Preview did not reply one page of lines: " + reply.Status + " " + reply.Reason);
        }
        var a = await f.AddPaused("A");
        var db = f.Host.Store!;
        await Seed(db, a, [("bad:", null, true), ("bad:/1", Names, false), ("bad:/2", Names, false), ("bad:/3", Names, false), ("x:", Names, false), ("X?", Names, false),
            ("y:", Names, false), ("y_", null, false), ("u", InUse, false), ("a:b?", Names, false)]);
        object Row(string path) => new { path, notice = Names };

        // Case 13: three notices under one unusable folder give one target line; new names that differ only in capitals clash both; a recorded item at a new name clashes.
        Check.Require(db.Pairs.Lookup(a.Id, (find, visible, _) => {
            var before = visible("x:");
            db.Pairs.IgnoreAsync(a.Id, "x:", default).GetAwaiter().GetResult();
            return before != null && visible("x:") == null && find(PathNames.Key("x:")) != null;
        }), "The execution lookup reused a stale visible notice");
        await db.Pairs.IgnoreAsync(a.Id, "x:", default, hidden:false);
        Check.Require(await db.Pairs.IgnoreAsync(a.Id,"x:",default,mute:true), "Mute before manual preview");
        var generation = f.Host.Generation;
        using var app = LogFiles.OpenApp(f.Folder.FullName);
        var logs = new LogFiles().Retained(f.LogFolder, a.Id).Select(r => r.Id).ToHashSet();
        var lines = await Rename(new { pair = a.Id, rows = new[] { "bad:/1", "bad:/2", "bad:/3", "x:", "X?", "y:" }.Select(Row), preview = true });
        Check.Require(logs.SetEquals(new LogFiles().Retained(f.LogFolder, a.Id).Select(r => r.Id)), "Preview created a run log for a paused pair");
        Check.Require(f.Host.Generation == generation, "A preview announced a change");
        Check.Require(lines.Select(l => (l.Target, l.NewName, l.Outcome)).SequenceEqual([("bad:", "bad_", null), ("x:", "x_", "clash"), ("X?", "X_", "clash"), ("y:", "y_", "clash")]),
            "The preview lines were " + string.Join(", ", lines.Select(l => (l.Target, l.NewName, l.Outcome))));
        Check.Require(lines[0].Id == "id:bad:" && lines[0].Path == "bad:/1", "The folder line did not carry its recorded Dropbox id and its first notice");
        var edited = await Rename(new { pair = a.Id, rows = lines.Select(l => l with { NewName = l.Target == "X?" ? "X2" : l.Target == "bad:" ? "bad." : null, Outcome = null }), preview = true });
        Check.Require(edited.Select(l => l.Outcome).SequenceEqual([NoticeActionResult.Word(RenameOutcome.Unusable), null, null, NoticeActionResult.Word(RenameOutcome.Clash)]),
            "An edited line was not checked again over the whole set: " + string.Join(", ", edited.Select(l => l.Outcome)));
        var changed = await Rename(new { pair = a.Id, rows = new[] { new { path = "x:", notice = InUse }, new { path = "u", notice = Names } }, preview = true });
        Check.Require(changed.All(l => l.Outcome == NoticeActionResult.Changed && l.Target == null), "A row that does not hold the names notice was previewed as a rename");

        // Case 12: Swap refuses a replacement Windows refuses or a slash; no replacement uses the default; a result that is still unusable is marked.
        foreach (var replacement in new[] { ":", "a/b", "" })
            Check.Require((await Send("item.rename", new { pair = a.Id, rows = new[] { Row("x:") }, preview = true, part = ":", replacement }, instance)).Status == ApiResult.Invalid,
                $"Swap accepted the replacement '{replacement}'");
        Check.Require((await Rename(new { pair = a.Id, rows = new[] { Row("x:") }, preview = true, part = ":" })).Single().NewName == "x_", "Swap without a replacement did not use _");
        Check.Require((await Rename(new { pair = a.Id, rows = new[] { Row("x:") }, preview = true, part = ":", replacement = "-" })).Single().NewName == "x-", "Swap did not use its replacement");
        Check.Require((await Rename(new { pair = a.Id, rows = new[] { Row("x:"), Row("X?") }, preview = true, replacement = "-" })).Select(l => l.NewName).SequenceEqual(["x-", "X-"]),
            "Swap over mixed characters did not replace each with the one replacement");
        var unusable = (await Rename(new { pair = a.Id, rows = new[] { Row("y:") }, preview = true, part = ":", replacement = "." })).Single();
        Check.Require(unusable.NewName == "y." && unusable.Outcome == NoticeActionResult.Word(RenameOutcome.Unusable), "A still unusable result was not marked");

        Check.Require(await db.Pairs.IgnoreAsync(a.Id,"x:",default,false,nameof(TextKey.MutedItem)), "Restore after manual preview");
        // Case 15 (listing): Character summaries carry the part as Code and count a name once under each of its parts ("a:b?" under ":" and "?");
        // Group = part lists its rows; the names reason offers Swap.
        async Task<ItemInfo[]> List(object input) => (await Send("item.list", input, instance)).Value is Page<ItemInfo> page ? [.. page.Items] : throw new InvalidDataException("item.list failed");
        var byReason = await List(new { pair = a.Id, view = ItemList.Notices, groupBy = ItemList.ByReason });
        var byPart = await List(new { pair = a.Id, view = ItemList.Notices, groupBy = ItemList.ByCharacter });
        Check.Require(byPart.Select(g => (g.Code, g.Count)).SequenceEqual([(":", 6L), ("?", 2L), (InUse, 1L)]) && byReason.Single(g => g.Code == Names).Count == 7,
            "The Character summaries were " + string.Join(", ", byPart.Select(g => (g.Code, g.Count))));
        Check.Require(byPart.Single(g => g.Code == ":").Actions!.Contains(NoticeOffer.Swap) && !byPart.Single(g => g.Code == InUse).Actions!.Contains(NoticeOffer.Swap) &&
            byReason.Single(g => g.Code == Names).Actions!.Contains(NoticeOffer.Swap) && byReason.Single(g => g.Code == Names).Actions!.Contains(NoticeOffer.Rename),
            "Swap and Rename were not offered on the names reason only");
        var colon = await List(new { pair = a.Id, view = ItemList.Notices, groupBy = ItemList.ByCharacter, group = ":" });
        Check.Require(colon.Select(r => r.Path).SequenceEqual(["a:b?", "bad:/1", "bad:/2", "bad:/3", "x:", "y:"]) && colon.All(r => r.Code == Names && r.Actions!.Contains(NoticeOffer.Swap)),
            "Group = part did not list that part's rows with the names reason and Swap");
        var group = await Rename(new { pair = a.Id, rows = Array.Empty<object>(), preview = true, groupBy = ItemList.ByCharacter, group = "?", part = "?", replacement = "-" });
        Check.Require(group.Select(l => (l.Target, l.NewName)).SequenceEqual([("a:b?", "a_b-"), ("X?", "X-")]), "A whole Character group was not previewed with its Swap: " + string.Join(", ", group.Select(l => (l.Target, l.NewName))));

        // Search narrows the list, the summaries and a group preview alike; the pair notice has no path, so a search leaves it out.
        Check.Require((await List(new { pair = a.Id, view = ItemList.Notices, search = "bad" })).Select(r => r.Path).SequenceEqual(["bad:/1", "bad:/2", "bad:/3"]),
            "An ungrouped search did not list only the matching rows");
        Check.Require((await List(new { pair = a.Id, view = ItemList.Notices, groupBy = ItemList.ByReason, search = "bad" })).Select(g => (g.Code, g.Count)).SequenceEqual([(Names, 3L)]),
            "The reason summaries did not count only the matching rows");
        Check.Require((await List(new { pair = a.Id, view = ItemList.Notices, groupBy = ItemList.ByCharacter, search = "?" })).Select(g => (g.Code, g.Count)).SequenceEqual([(":", 1L), ("?", 2L)]),
            "The Character summaries did not count only the matching rows");
        var searched = await Rename(new { pair = a.Id, rows = Array.Empty<object>(), preview = true, groupBy = ItemList.ByReason, group = Names, search = "y" });
        Check.Require(searched.Select(l => l.Target).SequenceEqual(["y:"]), "A group preview did not keep to the search: " + string.Join(", ", searched.Select(l => l.Target)));

        // Case 15 (stopped pair): a Confirm on a pair that is not running is refused and changes nothing.
        Check.Require(!Directory.Exists(ResourceNames.LogDirectory(f.Folder.FullName)),"Rename previews created an app result");
        var refused = await Send("item.rename", new { pair = a.Id, rows = new[] { lines[0] with { Outcome = null } } }, instance);
        Check.Require(RunLogChecks.ProcessLines(f.Folder.FullName).Single().EndsWith("\trefused",StringComparison.Ordinal),"Stopped rename did not log one refusal");
        Check.Require(refused.Status == ApiResult.Refused && db.Pairs.VisibleNotice(a.Id, "bad:/1") != null && db.Pairs.Find(a.Id, PathNames.Key("bad:"))?.Remote != null,
            "A Confirm on a stopped pair was not refused: " + refused.Status);

        // notices rename finds the notice by its path, says why a previewed line is not admitted, and confirms an admitted one (here refused: the pair is stopped).
        Check.Require((await f.Call(2, "notices", "rename", "--pair", a.Id, "--rel", "nothing")).TrimEnd() == Text.Get(TextKey.ItemNotFound, (TextArg.Path, "nothing")),
            "A rename of a path with no notice was not refused");
        Check.Require((await f.Call(1, "notices", "rename", "--pair", a.Id, "--rel", "Y:")).TrimEnd() ==
            Text.Get(TextKey.NoticeNotRenamed, (TextArg.Path, "y:"), (TextArg.Reason, Text.Get(TextKey.OutcomeClash))), "A clashing rename was not refused at its preview with its wording");
        Check.Require(Enum.GetValues<RenameOutcome>().Where(o => o != RenameOutcome.Done).Select(NoticeActionResult.Word).Append(NoticeActionResult.OnPc).All(w => CommandText.Outcome(w) != w),
            "An outcome word has no wording");
        var confirmed = await f.Call(2, "notices", "rename", "--pair", a.Id, "--rel", "y:", "--name", "y2");
        Check.Require(!confirmed.Contains(ApiResult.Invalid, StringComparison.Ordinal) && db.Pairs.VisibleNotice(a.Id, "y:") != null,
            "An admitted rename was not confirmed as previewed: " + confirmed);

        // notices rename-all previews a whole group as the clients do and renames only with --confirm; --swap with --character replaces that character.
        var swapped = await f.Call(0, "notices", "rename-all", "--pair", a.Id, "--character", "?", "--swap", "-");
        Check.Require(swapped.TrimEnd().Split(Environment.NewLine).SequenceEqual([Text.Get(TextKey.NoticeRenameLine, (TextArg.Path, "a:b?"), (TextArg.Value, "a_b-")),
            Text.Get(TextKey.NoticeRenameLine, (TextArg.Path, "X?"), (TextArg.Value, "X-")), Text.Get(TextKey.NoticeRenameConfirm, (TextArg.Count, "2"))]), "The Swap group preview was: " + swapped);
        Check.Require(db.Pairs.VisibleNotice(a.Id, "X?") != null, "A group preview without --confirm renamed something");
        var confirmedGroup = await f.Call(2, "notices", "rename-all", "--pair", a.Id, "--search", "bad", "--confirm");
        Check.Require(confirmedGroup.StartsWith(Text.Get(TextKey.NoticeRenameLine, (TextArg.Path, "bad:"), (TextArg.Value, "bad_")), StringComparison.Ordinal) && !confirmedGroup.Contains(ApiResult.Invalid, StringComparison.Ordinal),
            "A confirmed group was not previewed then confirmed (refused here: the pair is stopped): " + confirmedGroup);

        // notices exclude keeps a notice's item in Dropbox by its stored path and reason, even a top-level name a command path refuses.
        await f.Call(0, "notices", "exclude", "--pair", a.Id, "--rel", "y:", "--keep", "dropbox");
        Check.Require(db.Pairs.Find(a.Id)!.Rules.Exclusions.Any(e => e.Path == "y:" && e.Kept == Kept.Remote), "notices exclude did not keep the item in Dropbox");

        // notices rename swaps one notice's refused characters, or only --character, with --swap's text, as the clients' one-row Swap does.
        Check.Require((await f.Call(2, "notices", "rename", "--pair", a.Id, "--rel", "a:b?", "--character", "?", "--swap", "-")).StartsWith(
            Text.Get(TextKey.NoticeRenameLine, (TextArg.Path, "a:b?"), (TextArg.Value, "a_b-")), StringComparison.Ordinal), "One notice's Swap of one character was not previewed as asked");
        // A --character that is not a part Windows refuses is refused, never read as the wider names group.
        foreach (var verb in new[] { "rename-all", "keep-dropbox-all" })
            Check.Require(!(await f.Call(2, "notices", verb, "--pair", a.Id, "--character", Names)).Contains(" -> ", StringComparison.Ordinal), $"notices {verb} took a reason as a character");

        // notices keep-dropbox-all previews a names group kept only in Dropbox and saves it only with --confirm.
        var keep = (await f.Call(0, "notices", "keep-dropbox-all", "--pair", a.Id, "--character", "?")).TrimEnd().Split(Environment.NewLine);
        Check.Require(keep[^1] == Text.Get(TextKey.NoticeKeepDropboxAllConfirm, (TextArg.Count, (keep.Length - 1).ToString(System.Globalization.CultureInfo.InvariantCulture))) &&
            keep.Contains("X?") && !db.Pairs.Find(a.Id)!.Rules.Exclusions.Any(e => e.Path == "X?"), "The keep-in-Dropbox group preview was: " + string.Join(" | ", keep));
        Check.Require((await f.Call(0, "notices", "keep-dropbox-all", "--pair", a.Id, "--character", "?", "--confirm")).Contains(Text.Get(TextKey.NoticeGroupDone, (TextArg.Count, (keep.Length - 1).ToString(System.Globalization.CultureInfo.InvariantCulture))), StringComparison.Ordinal) &&
            db.Pairs.Find(a.Id)!.Rules.Exclusions.Any(e => e.Path == "X?" && e.Kept == Kept.Remote), "notices keep-dropbox-all --confirm did not keep the group in Dropbox");

        // Case 16 (setting): turning the effective setting on makes the names notices due, a top-level one included, without a Repair;
        // "app" stores no choice; an unrelated update leaves the choice; host.setSettings turns it on for pairs that follow the app.
        var b = await f.AddPaused("B");
        await Seed(db, b, [("A:", Names, false), ("z?", Names, false), ("w", InUse, false)]);
        string[] Due(PairDef pair) => [.. DueBatch.Read(db, pair.Id, long.MaxValue - 1, 10, default).Batch.Rows.Select(r => r.Path).Order(StringComparer.Ordinal)];
        Check.Require(Due(b).Length == 0, "Setup: a seeded notice was due");
        Check.Require((await Send("pair.update", new { id = b.Id, fixWindowsNames = "off" }, instance)).IsOk() && db.Pairs.Find(b.Id)!.Rules.FixWindowsNames == false && Due(b).Length == 0,
            "Off was not stored, or made notices due");
        Check.Require((await Send("pair.update", new { id = b.Id, fixWindowsNames = "on" }, instance)).IsOk() && db.Pairs.Find(b.Id)!.Rules.FixWindowsNames == true,
            "On was not stored");
        Check.Require(Due(b).SequenceEqual(["A:", "z?"]), "Turning the setting on did not make every names notice due: " + string.Join(",", Due(b)));
        Check.Require((await Send("pair.update", new { id = b.Id, name = "B2" }, instance)).IsOk() && db.Pairs.Find(b.Id)!.Rules.FixWindowsNames == true, "An unrelated update changed the choice");
        Check.Require((await Send("pair.update", new { id = b.Id, fixWindowsNames = "maybe" }, instance)).Status == ApiResult.Invalid, "An unknown choice was accepted");
        Check.Require((await Send("pair.update", new { id = b.Id, fixWindowsNames = "app" }, instance)).IsOk() && db.Pairs.Find(b.Id)!.Rules.FixWindowsNames == null, "As in Settings was not stored as no choice");
        await Seed(db, b, [("A:", Names, false), ("z?", Names, false)]);
        Check.Require((await Send("host.setSettings", new { fixWindowsNames = true }, instance)).IsOk() && Due(b).SequenceEqual(["A:", "z?"]),
            "The app setting did not make the names notices of a pair that follows it due");
        await f.Call(2, "settings", "fix-names", "--choice", "app");
        await f.Call(0, "settings", "fix-names", "--choice", "off");
        await Seed(db, b, [("A:", Names, false), ("z?", Names, false)]);
        Check.Require((await f.Call(0, "settings", "fix-names", "--choice", "on")) is "" && Due(b).SequenceEqual(["A:", "z?"]),
            "settings fix-names did not turn the app setting off and on again");
    }

    // Each row is observed in Dropbox, then given its note (if any) and left waiting for observation.
    internal static async Task Seed(Db db, PairDef pair, (string Path, string? Note, bool Folder)[] rows)
    {
        await db.Observed.ApplyRemoteAsync(pair.Id, [.. rows.Select(r => new RemoteSeen(r.Path, new(r.Folder, "id:" + r.Path, r.Folder ? null : "rev", r.Folder ? null : "hash", 1, 1)))], null, default);
        var due = DueBatch.Read(db, pair.Id, long.MaxValue - 1, 100, default).Batch.Rows.Where(row => rows.Any(r => r.Path == row.Path && r.Note != null));
        await db.Base.RecordAsync(pair.Id, [.. due.Select(row => new Recorded(row, RecordKind.Failed, row.Local, row.Remote, null, rows.Single(r => r.Path == row.Path).Note, long.MaxValue))], default);
    }
}
