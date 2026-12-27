using System.Net;
using System.Text;
using System.Text.Json;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Dropbox;

namespace SyncShark.Core.Tests.Act;

/// <summary>An online-only file of a pair inside another pair goes up to its own folder as a copy that Dropbox makes itself. The copies go through the
/// real Dropbox client, each case in one group with other files.</summary>
internal static class CopyInDropboxChecks
{
    internal static async Task Run()
    {
        using var pc = new PcUser();
        var top = Directory.CreateDirectory(pc.At("Outer")).FullName;
        if (!PlaceholdersChecks.RegistrationAvailable(top, nameof(CopyInDropboxChecks))) return;
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default);
        var outer = LocalWalkChecks.Pair(top) with { Id = Guid.NewGuid().ToString("N"), RemoteRoot = "/First" };
        await db.Pairs.AddAsync(outer, default);
        CloudFiles.Register(outer);
        try
        {
            using var fixture = new Fixture(db, outer, Directory.CreateDirectory(Path.Combine(top, "inner")).FullName);
            foreach (var check in new Func<Fixture, Task>[] { MixedGroup, ReplacementProof, ChangedBeforeDelete, StopAfterDelete, MoveProof, FullCopyGroup, StageInFolder, EachAnswer, WithoutHash, ShortReply, NoProof, CutOffLookup, NoWayToCopy, SamePlace, SourceChanged, LeftOutMeanwhile, LeftOutBeforeSending, StopBetween, StopAfterCopy, TodaysWay, Loop.CoveredPairCheck.Residency })
            {
                await fixture.Start();
                await check(fixture);
            }
        }
        finally { CloudFiles.Unregister(outer.Id); }
    }

    // Free and occupied names share one request. Only a resident file sends bytes.
    private static async Task MixedGroup(Fixture f)
    {
        Step[] steps = [await f.Cold("one"), await f.Resident("resident"), await f.Cold("moved", known: false), (await f.Cold("changed", older: "older")) with { Note = nameof(TextKey.InfoNewestPcWon) }, await f.Cold("two")];
        var before = steps[3].Row;
        await f.Db.Base.RecordAsync(f.Inner.Id, [new(before, RecordKind.Synced, before.Local, before.Remote, null, null, 0, Again: true)], default);
        steps[3] = steps[3] with { Row = f.Row("changed") };
        await f.Actor().RunAsync(steps, true, default);
        var stage = f.Copies[2].To;
        Check.Require(PathNames.Folder(stage) == "/Second/" && StageNames.IsStage(PathNames.Name(stage), f.Inner.Id) &&
            f.Copies.SequenceEqual([("id:one", "/Second/one"), ("id:moved", "/Second/moved"), ("id:changed", stage), ("id:two", "/Second/two")]) && f.Launches == 1,
            "The copies did not go out once, by file ID, in one batch: " + string.Join(", ", f.Copies));
        Check.Require(f.Lookups == 1 && f.Reads.SequenceEqual(["rev:rev-moved"]), $"{f.Lookups} lookups of the outer pair, asked Dropbox for {string.Join(", ", f.Reads)}");
        Check.Require(f.Fetched.Count == 0 && LocalFacts.IsPointer(f.Local("changed")), "The replacement downloaded its source");
        Check.Require(f.Deletes.SequenceEqual([new DeleteItem("/Second/changed", "older")]) && f.Moves.SequenceEqual([new MoveItem(stage, "/Second/changed", "id:copy-changed")]), "Wrong revision or move identity");
        Check.Require(f.Row("changed") is { Base.RemoteRev: "older", Remote.Rev: "older", Tries: 1, LastError: nameof(TextKey.InfoNewestPcWon) }, "The replacement advanced the agreement before the feed, or lost the notice");
        Check.Require(f.Lines.Count(l => l == LogLine.Effect(nameof(Op.DeleteRemote), "changed", "", nameof(Side.Remote), "older".Length)) == 1 &&
            f.Lines.Count(l => l == LogLine.Effect(nameof(Op.Upload), "changed", LogLine.CopiedInDropbox, nameof(Side.Remote), null)) == 1, "Expected one deletion and one publication");
        async Task<Step> NextChange()
        {
            var row = f.Row("changed");
            var proof = await f.Actor().PrepareAsync([new(Op.NeedHash, row)], default);
            return Decider.For(new(row, null, DateTimeOffset.UtcNow, proof.Single().LocalHash, false, null, null, "", null));
        }
        await f.SeeInDropbox("changed");
        await f.Actor().RunAsync([await NextChange()], true, default);
        Check.Require(f.Row("changed") is { Base.RemoteId: "id:copy-changed", LastError: nameof(TextKey.InfoNewestPcWon) }, "The feed did not settle the replacement with its notice");
        Check.Require(await f.Db.Pairs.IgnoreAsync(f.Inner.Id, "changed", default), "Could not ignore the conflict notice");
        f.Replace("changed");
        await f.Db.Observed.ApplyLocalAsync(f.Inner.Id, [new("changed", f.Local("changed"))], null, default);
        var edit = await NextChange();
        Check.Require(edit is { Op: Op.Upload, Note: null }, "The one-sided change was not an ordinary upload");
        await f.Actor().RunAsync([edit], true, default);
        await f.SeeInDropbox("changed");
        await f.Actor().RunAsync([await NextChange()], true, default);
        Check.Require(f.Row("changed") is { Base.RemoteId: "id:copy-another", LastError: null }, "The ordinary replacement did not settle or revived the ignored conflict notice");
        Check.Require(f.Uploads.SequenceEqual([("/Second/resident", (string?)null, "resident")]),
            "The other files did not go up as before: " + string.Join(", ", f.Uploads));
        foreach (var name in new[] { "one", "moved", "two" })
        {
            Check.Require(f.Row(name) is { Base: { } saved, LastError: null } row && saved.RemoteId == "id:copy-" + name && saved.RemoteRev == "copy-" + name && row.Remote?.Id == saved.RemoteId &&
                LocalFacts.IsPointer(row.Local) && LocalFacts.IsPointer(f.Local(name)), $"The copy was not recorded with its own facts: {f.Row(name)}");
            Check.Require(f.Lines.Count(line => line == LogLine.Effect(nameof(Op.Upload), name, LogLine.CopiedInDropbox, nameof(Side.Remote), null)) == 1, "The log does not name the copy of " + name);
        }
        Check.Require(f.Relists == 0, "A clear answer restarted the session");
    }

    private static async Task ReplacementProof(Fixture f)
    {
        f.Answer = (id, to) => id switch {
            "id:wrong" => Fixture.Success(f.There[to] = Fixture.Metadata("id:other", "wrong-rev", "other", to)),
            "id:old-id" => Fixture.Success(Fixture.Metadata("id:older", "same", "old-id", to)),
            "id:unclear" => Fixture.Success(Fixture.Metadata("id:doubt", "doubt", "unclear", "/Elsewhere/file")), _ => null };
        await f.Actor().RunAsync([await f.Cold("wrong", older: "old"), await f.Cold("old-id", older: "old"), await f.Cold("neighbour")], true, default);
        Check.Require(f.Deletes.SequenceEqual([new DeleteItem(f.Copies[0].To, "wrong-rev", "id:other")]) && f.Moves.Count == 0 && f.Relists == 1 &&
            f.Lines.Any(l => l.Contains("\twrong\t") && l.Contains(nameof(RecordKind.Refused))) && f.Row("neighbour").Base != null, "Unproved content or identity permitted replacement");
        await f.Actor().RunAsync([await f.Cold("unclear", older: "prior"), await f.Cold("beside-unclear")], true, default);
        Check.Require(f.Deletes.Count == 1 && f.Relists == 2 && f.Row("unclear").Base == null && f.Fetched.Count == 0, "An unclear copy permitted deletion");
        var self = await f.Cold("self", older: "existing");
        await f.Actor().RunAsync([self with { Row = self.Row with { Remote = self.Row.Remote! with { Id = "id:self" } } }], true, default);
        Check.Require(!f.Copies.Any(c => c.Id == "id:self") && f.Deletes.Count == 1 && f.Fetched.Count == 0, "The source itself was replaced");
        f.DeleteReply = Outcome.Lost;
        await f.Actor().RunAsync([await f.Cold("uncertain", older: "was")], true, default);
        Check.Require(f.Deletes.Count == 2 && f.Relists == 3 && f.Moves.Count == 0 && f.There.ContainsKey(f.Copies[^1].To), "An unknown delete led to a move or cleanup");
    }

    private static async Task ChangedBeforeDelete(Fixture f)
    {
        f.Copied = () => {
            f.Replace("switched");
            f.Scope = new(f.Inner with { Rules = new([new("excluded")], []) }, DriveType.Fixed);
            f.There["/Second/edited-before-delete"] = Fixture.Metadata("id:older", "edit", "user edit", "/Second/edited-before-delete");
        };
        await f.Actor().RunAsync([await f.Cold("switched", older: "was"), await f.Cold("excluded", older: "was"), await f.Cold("edited-before-delete", older: "was")], true, default);
        Check.Require(f.Deletes.Count == 4 && f.Deletes[0] == new DeleteItem("/Second/edited-before-delete", "was") && f.Moves.Count == 0 && f.Fetched.Count == 0, "A replaced or excluded pointer permitted deletion");
        foreach (var (id, path) in f.Copies) {
            var name = id["id:".Length..];
            Check.Require(f.Deletes.Contains(new(path, "copy-" + name, "id:copy-" + name)) && !f.There.ContainsKey(path) &&
                f.Lines.Count(l => l == LogLine.Effect(nameof(Op.DeleteRemote), PathNames.Name(path), "", nameof(Side.Remote), name.Length)) == 1, "Unprotected or unlogged discard: " + name);
        }
        await f.SeeInDropbox("edited-before-delete");
        Check.Require(f.Row("edited-before-delete") is { Base: null, Remote.Rev: "edit" } && !f.Lines.Any(l => l.Contains(LogLine.CopiedInDropbox)), "The edit was overwritten or the copy credited");
    }

    private static async Task StopAfterDelete(Fixture f)
    {
        using var stop = new CancellationTokenSource();
        f.Deleted = stop.Cancel;
        await Stopped(f, [await f.Cold("gap", older: "old"), await f.Cold("completed")], stop.Token);
        Check.Require(f.Row("completed").Base != null && f.Row("gap").Base == null && f.Moves.Count == 0 && f.Deletes.Count == 1 &&
            f.There.ContainsKey(f.Copies[0].To) && !f.There.ContainsKey("/Second/gap") && LocalFacts.IsPointer(f.Local("gap")) &&
            f.Lines.Count(l => l == LogLine.Effect(nameof(Op.DeleteRemote), "gap", "", nameof(Side.Remote), "old".Length)) == 1, "The stop lost a confirmed effect or removed the staged file");
    }

    private static async Task MoveProof(Fixture f)
    {
        f.Deleted = () => {
            f.Scope = new(f.Inner with { Rules = new([new("published")], []) }, DriveType.Fixed);
            f.There["/Second/arrival"] = Fixture.Metadata("id:arrival-after", "new", "new", "/Second/arrival");
            var stage = (Dictionary<string, object>)f.There[f.Copies[1].To];
            stage["content_hash"] = Fixture.Hash("edit");
        };
        await f.Actor().RunAsync([await f.Cold("arrival", older: "old"), await f.Cold("altered", older: "old"), await f.Cold("published", older: "old")], true, default);
        await f.SeeInDropbox("arrival");
        Check.Require(f.Moves.Count == 3 && f.Deletes.Count == 3 && f.Row("arrival").Remote?.Id == "id:arrival-after" && f.There.ContainsKey(f.Copies[0].To) &&
            f.Lines.Where(l => l.Contains(LogLine.CopiedInDropbox)).SequenceEqual([LogLine.Effect(nameof(Op.Upload), "published", LogLine.CopiedInDropbox, nameof(Side.Remote), null)]),
            "A new arrival was replaced, a changed copy credited, or an exclusion interrupted publication after deletion");
        await f.Start();
        using var stop = new CancellationTokenSource();
        f.Moved = stop.Cancel;
        await Stopped(f, [(await f.Cold("finished", older: "old")) with { Note = nameof(TextKey.InfoNewestPcWon) }], stop.Token);
        Check.Require(f.Row("finished") is { Base: null, LastError: nameof(TextKey.InfoNewestPcWon), Tries: 1 } &&
            f.Lines.Count(l => l.Contains(LogLine.CopiedInDropbox)) == 1, "A stop after publication lost or duplicated the result");
    }

    private static async Task FullCopyGroup(Fixture f)
    {
        Step[] steps = [await f.Cold("first-free"), await f.Cold("second-occupied", older: "before-second-occupied"),
            await f.Cold("third-free"), await f.Cold("last-occupied", older: "before-last-occupied")];
        await f.Actor().RunAsync(steps, true, default);
        Check.Require(f.Copies.Count == steps.Length && f.Launches == 1 && f.Lookups == 1 && f.Reads.Count == 0 && f.DeleteGroups == 1 && f.MoveGroups == 1 &&
            f.Moves.Count == 2 && f.Deletes.Count == 2 && f.Fetched.Count == 0, "The mixed group was split or fetched");
        foreach (var i in new[] { 1, steps.Length - 1 }) {
            var name = steps[i].Row.Path;
            Check.Require(f.Deletes.Contains(new("/Second/" + name, "before-" + name)) && f.Moves.Contains(new(f.Copies[i].To, "/Second/" + name, "id:copy-" + name)) &&
                f.Row(name) is { Base: null, Tries: 1 } && f.Row(steps[i - 1].Row.Path).Base != null, "Wrong subset index: " + name);
        }

        // Only the Dropbox request needs to be full, not the folder on disk.
        var full = Enumerable.Range(0, Routes.MaxEntries(DropboxProtocol.CopyBatch))
            .Select(i => new MoveItem("/First/batch-" + i, "/Second/batch-" + i, "id:batch-" + i)).ToArray();
        var launches = f.Launches;
        var replies = await f.Relocate(full, true, default);
        Check.Require(f.Launches == launches + 1 && replies.Count == full.Length && replies.All(r => r.Outcome == Outcome.Done), "The full copy request was split or incomplete");
    }

    private static async Task StageInFolder(Fixture f)
    {
        var pair = f.Inner with { Id = Guid.NewGuid().ToString("N"), Rules = new([], [], FirstSyncs: [new("", FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly, Scanned: true)]) };
        await f.Db.Pairs.AddAsync(pair, default);
        foreach (var name in new[] { "empty", "occupied" }) {
            var folder = new RemoteFacts(true, "id:" + name, null, null, 0, 0);
            await f.Db.Observed.ApplyRemoteAsync(pair.Id, [new(name, folder)], null, default);
            async IAsyncEnumerable<RemotePage> Children(string path) {
                await Task.Yield();
                var stage = path + "/" + Path.GetFileName(StageNames.For(f.Inner));
                var file = new RemoteFacts(false, "id:file", "rev", "hash", 1, 1);
                yield return new([new(stage, file)], "first", true);
                yield return new(name == "empty" ? [] : [new(stage + ".txt", file)], "last", false);
            }
            var provider = new ActorChecks.Provider { Children = Children, Fresh = folder, DeleteOutcome = Outcome.Done };
            await f.Actor(pair, writer: provider, reader: provider).RunAsync([new(Op.DeleteRemote, f.Row(name, pair))], true, default);
            var row = f.Db.Pairs.Find(pair.Id, PathNames.Key(name));
            Check.Require(provider.Deletes.Single().Id == folder.Id && (name == "empty" ? row == null : row?.LastError == nameof(TextKey.InfoFolderKept)),
                "A stage held its folder or a later page was ignored: " + name);
        }
    }

    // Each entry of one answer counts for itself. A copy with other content is a known answer: it is not recorded as synced and restarts nothing.
    private static async Task EachAnswer(Fixture f)
    {
        string[] names = ["good", "newer", "edited", "taken", "gone", "busy"];
        f.Answer = (id, to) => id switch {
            "id:newer" => Fixture.Success(Fixture.Metadata("id:copy-newer", "copy-newer", "other content", to)),
            "id:edited" => Fixture.Success(Fixture.Metadata("id:copy-edited", "copy-edited", "differ", to)), // As long as the file, with other content.
            "id:taken" => Fixture.Failure("""{".tag":"relocation_error","relocation_error":{".tag":"to","to":{".tag":"conflict","conflict":{".tag":"file"}}}}"""),
            "id:gone" => Fixture.Failure("""{".tag":"relocation_error","relocation_error":{".tag":"from_lookup","from_lookup":{".tag":"not_found"}}}"""),
            "id:busy" => Fixture.Failure("""{".tag":"too_many_write_operations"}"""), _ => null };
        var steps = new List<Step>();
        foreach (var name in names) steps.Add(await f.Cold(name));
        await f.Actor().RunAsync(steps, true, default);
        Check.Require(f.Copies.Count == names.Length && f.Launches == 1 && f.Relists == 0 && f.Fetched.Count == 0 && f.Uploads.Count == 0, $"{f.Copies.Count} copies in {f.Launches} batches, {f.Relists} restarts, {f.Fetched.Count} fetches");
        Check.Require(f.Row("good").Base?.RemoteId == "id:copy-good", "The good copy was not recorded");
        foreach (var name in names[1..])
            Check.Require(f.Row(name) is { Base: null, LastError: null } row && row.Tries == (name == "busy" ? 0 : 1), $"{name} got the wrong end: {f.Row(name)}");
        Check.Require(!f.Lines.Any(line => line.StartsWith("Effect\t", StringComparison.Ordinal) && !line.Contains("\tgood\t")), "An unproved copy is in the log as done");
    }

    // Only another hash proves another content. An answer without a hash, or about a folder, proves nothing: the session looks again.
    private static async Task WithoutHash(Fixture f)
    {
        f.Answer = (id, to) =>
        {
            var answer = Fixture.Metadata("id:copy-" + id["id:".Length..], "copy", id == "id:other" ? "OTHER" : id["id:".Length..], to);
            if (id == "id:silent") answer.Remove("content_hash");
            if (id == "id:kind") answer[".tag"] = "folder";
            return Fixture.Success(answer);
        };
        await f.Actor().RunAsync([await f.Cold("silent"), await f.Cold("kind"), await f.Cold("other"), await f.Cold("proved")], true, default);
        foreach (var (name, end) in new[] { ("silent", RecordKind.Lost), ("kind", RecordKind.Lost), ("other", RecordKind.Refused) })
            Check.Require(f.Row(name).Base == null && f.Lines.Any(line => line.Contains("\t" + name + "\t") && line.Contains(end.ToString())), $"{name} did not end as {end}: {f.Row(name)}");
        Check.Require(f.Relists == 1 && f.Row("proved").Base?.RemoteId == "id:copy-proved", $"{f.Relists} restarts; {f.Row("proved")}");

        // An empty hash, a broken one and the same one in capitals: each is the only doubtful answer of its request, so the restart comes from it.
        foreach (var (name, change) in new (string, Func<string, string>)[] { ("blank", _ => ""), ("clipped", hash => hash[1..]), ("capitals", hash => hash.ToUpperInvariant()) })
        {
            await f.Start();
            f.Answer = (id, to) =>
            {
                if (id != "id:" + name) return null;
                var answer = Fixture.Metadata("id:copy-" + name, "copy", name, to);
                answer["content_hash"] = change((string)answer["content_hash"]);
                return Fixture.Success(answer);
            };
            await f.Actor().RunAsync([await f.Cold(name), await f.Cold("beside-" + name)], true, default);
            Check.Require(f.Row(name).Base == null && f.Lines.Any(line => line.Contains("\t" + name + "\t") && line.Contains(nameof(RecordKind.Lost))), $"{name} did not end as lost: {f.Row(name)}");
            Check.Require(f.Relists == 1 && f.Launches == 1 && f.Row("beside-" + name).Base?.RemoteId == "id:copy-beside-" + name, $"{name}: {f.Relists} restarts, {f.Launches} batches; {f.Row("beside-" + name)}");
        }
    }

    // An answer that leaves one entry out tells nothing about any of them. After a restart the copies that were made are seen, and nothing is sent again.
    private static async Task ShortReply(Fixture f)
    {
        f.Shortened = true;
        await f.Actor().RunAsync([await f.Cold("first"), await f.Cold("second")], true, default);
        Check.Require(f.Launches == 1 && f.Relists == 1 && f.Fetched.Count == 0 && f.Row("first").Base == null && f.Row("second").Base == null,
            $"An unknown answer was taken for one: {f.Launches} batches, {f.Relists} restarts, {f.Row("first")}, {f.Row("second")}");
        foreach (var name in new[] { "first", "second" }) await f.SeeInDropbox(name);
        DecideInput Due(string name) => new(f.Row(name), null, DateTimeOffset.UtcNow, null, false, null, null, "");
        var read = await f.Actor().PrepareAsync([Decider.For(Due("first")), Decider.For(Due("second"))], default);
        await f.Actor().RunAsync([.. read.Select(p => Decider.For(Due(p.Row.Path) with { LocalHash = p.LocalHash }))], true, default);
        Check.Require(f.Copies.Count == 2 && f.Launches == 1 && f.Fetched.Count == 0 && f.Uploads.Count == 0 && f.Row("first").Base?.RemoteId == "id:copy-first" && f.Row("second").Base?.RemoteId == "id:copy-second",
            $"The copies that were made were not matched: {f.Launches} batches, {f.Uploads.Count} uploads, {f.Row("first")}, {f.Row("second")}");
    }

    // The outer pair has another version or a folder at that place, and Dropbox does not know the version any more. The other file goes alone.
    private static async Task NoProof(Fixture f)
    {
        Step[] steps = [await f.Cold("replaced"), await f.Cold("folder"), await f.Cold("sibling")];
        f.Known = (key, saved) => key == PathNames.Key("inner/replaced") ? saved! with { RemoteId = "id:stranger", RemoteRev = "rev-stranger" }
            : key == PathNames.Key("inner/folder") ? saved! with { RemoteId = "id:stranger", IsFolder = true } : saved;
        f.Forgotten.UnionWith(["rev-replaced", "rev-folder"]);
        await f.Actor().RunAsync(steps, true, default);
        Check.Require(f.Copies.SequenceEqual([("id:sibling", "/Second/sibling")]) && f.Fetched.Count == 0 && f.Uploads.Count == 0,
            $"A file without a proved source was sent or fetched: {string.Join(", ", f.Copies)}; {string.Join(", ", f.Fetched)}");
        foreach (var name in new[] { "replaced", "folder" })
            Check.Require(f.Row(name) is { Base: null, Tries: 1, LastError: nameof(TextKey.FailLocalUnreadable) }, $"The file got no ordinary notice and retry: {f.Row(name)}");
        Check.Require(f.Row("sibling").Base?.RemoteId == "id:copy-sibling", "The other file was held up");
    }

    // Dropbox breaks off its answer about one source. That says nothing about the file on the PC, which waits; the other file goes.
    private static async Task CutOffLookup(Fixture f)
    {
        f.CutOff.Add("rev:rev-broken");
        await f.Actor().RunAsync([await f.Cold("broken", known: false), await f.Cold("whole")], true, default);
        Check.Require(f.Reads.SequenceEqual(["rev:rev-broken"]) && f.Row("broken") is { Base: null, Tries: 0, LastError: null }, $"A broken answer was taken for a fault of the file: {f.Row("broken")}");
        Check.Require(f.Copies.SequenceEqual([("id:whole", "/Second/whole")]) && f.Row("whole").Base?.RemoteId == "id:copy-whole" && f.Fetched.Count == 0, "The other file was held up");
    }

    private static async Task NoWayToCopy(Fixture f)
    {
        await f.Actor(writer: new ActorChecks.Provider()).RunAsync([await f.Cold("unable", older: "old"), await f.Cold("unavailable")], true, default);
        Check.Require(f.Row("unavailable").LastError == nameof(TextKey.FailLocalUnreadable), "The free name lost its capability check");
        Check.Require(f.Row("unable") is { Base: null, Tries: 1, LastError: nameof(TextKey.FailLocalUnreadable) } && f.Fetched.Count == 0, $"The content was fetched for want of a copy: {f.Row("unable")}");
    }

    // Both pairs have the same place in Dropbox. What is there already is not copied onto itself.
    private static async Task SamePlace(Fixture f)
    {
        var same = f.Inner with { Id = Guid.NewGuid().ToString("N"), RemoteRoot = "/First/inner" };
        await f.Db.Pairs.AddAsync(same, default);
        f.There["/First/inner/equal"] = Fixture.Metadata("id:equal", "rev-equal", "equal", "/First/inner/equal");
        f.There["/First/inner/differs"] = Fixture.Metadata("id:differs", "rev-new", "other content", "/First/inner/differs");
        f.There["/First/inner/swapped"] = Fixture.Metadata("id:swapped", "rev-swapped", "swapped", "/First/inner/swapped");
        f.CutOff.Add("/First/inner/unheard");
        f.Reading = () => { if (f.Reads[^1] == "/First/inner/swapped") f.Replace("swapped"); };
        await f.Actor(same).RunAsync([await f.Cold("swapped", pair: same), await f.Cold("unheard", pair: same), await f.Cold("equal", pair: same), await f.Cold("differs", older: "old", pair: same), await f.Cold("absent", pair: same)], true, default);
        Check.Require(f.Copies.SequenceEqual([("id:absent", "/First/inner/absent")]) && f.Fetched.Count == 0 && f.Deletes.Count == 0, "A file was copied onto its own place: " + string.Join(", ", f.Copies));
        Check.Require(f.Row("equal", same).Base?.RemoteId == "id:equal" && f.Row("differs", same) is { Base: null, Tries: 1, LastError: null } && f.Row("absent", same).Base?.RemoteId == "id:copy-absent" &&
            f.Row("swapped", same) is { Base: null, Tries: 1, LastError: null } && f.Row("unheard", same) is { Base: null, Tries: 0, LastError: null },
            $"What was there was judged wrongly: {f.Row("equal", same)}, {f.Row("differs", same)}, {f.Row("absent", same)}, {f.Row("swapped", same)}, {f.Row("unheard", same)}");
    }

    // Another file takes the place of the first one while Dropbox is asked for the source of the second. Only that one is refused.
    private static async Task SourceChanged(Fixture f)
    {
        Step[] steps = [await f.Cold("exchanged"), await f.Cold("asked", known: false), await f.Cold("untouched")];
        f.Reading = () => f.Replace("exchanged");
        await f.Actor().RunAsync(steps, true, default);
        Check.Require(f.Copies.SequenceEqual([("id:asked", "/Second/asked"), ("id:untouched", "/Second/untouched")]) && f.Fetched.Count == 0, "The file that was there before was sent: " + string.Join(", ", f.Copies));
        Check.Require(f.Row("exchanged") is { Base: null, Tries: 1, LastError: null } && f.Row("untouched").Base?.RemoteId == "id:copy-untouched", $"The change ended wrongly: {f.Row("exchanged")}, {f.Row("untouched")}");
    }

    // The user leaves two files out while Dropbox is asked for the source of the second.
    private static async Task LeftOutMeanwhile(Fixture f)
    {
        Step[] steps = [await f.Cold("early"), await f.Cold("late", known: false)];
        f.Reading = () => f.Scope = new(f.Inner with { Rules = new([new("early"), new("late")], []) }, DriveType.Fixed);
        await f.Actor().RunAsync(steps, true, default);
        Check.Require(f.Reads.Count == 1 && f.Copies.Count == 0 && f.Fetched.Count == 0 && f.Row("early").Base == null && f.Row("late").Base == null, "A file left out in the meantime was sent");
    }

    // The user leaves a file out while the request waits for its turn. Nothing of that request is sent; the other file goes with the next one.
    private static async Task LeftOutBeforeSending(Fixture f)
    {
        Step[] steps = [await f.Cold("held"), await f.Cold("beside")];
        f.Waiting = () => f.Scope = new(f.Inner with { Rules = new([new("held")], []) }, DriveType.Fixed);
        await f.Actor().RunAsync(steps, true, default);
        Check.Require(f.Launches == 0 && f.Relists == 0 && f.Row("held").Base == null && f.Row("beside") is { Base: null, LastError: null }, $"A file left out before the request went was sent: {string.Join(", ", f.Copies)}");
        await f.Actor().RunAsync([new(Op.Upload, f.Row("beside"))], true, default);
        Check.Require(f.Copies.SequenceEqual([("id:beside", "/Second/beside")]) && f.Row("beside").Base?.RemoteId == "id:copy-beside", $"The other file did not go afterwards: {f.Row("beside")}");
    }

    // The copies are done when the pair stops during the uploads that follow.
    private static async Task StopBetween(Fixture f)
    {
        using var stop = new CancellationTokenSource();
        f.Uploading = () => { stop.Cancel(); stop.Token.ThrowIfCancellationRequested(); };
        await Stopped(f, [await f.Resident("waits"), await f.Cold("copied")], stop.Token);
        Check.Require(f.Copies.Count == 1 && f.Row("copied").Base?.RemoteId == "id:copy-copied" && f.Row("waits").Base == null, $"The stop lost a finished copy: {f.Row("copied")}, {f.Row("waits")}");
    }

    private static async Task StopAfterCopy(Fixture f)
    {
        using var stop = new CancellationTokenSource();
        f.Copied = stop.Cancel;
        await Stopped(f, [await f.Resident("unsent"), await f.Cold("confirmed")], stop.Token);
        Check.Require(f.Row("confirmed").Base?.RemoteId == "id:copy-confirmed" && f.Uploads.Count == 0 && f.Row("unsent").Base == null, $"The stop lost a confirmed copy or went on: {f.Row("confirmed")}");
    }

    private static async Task Stopped(Fixture f, Step[] steps, CancellationToken stop)
    {
        try { await f.Actor().RunAsync(steps, true, stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        throw new InvalidDataException("The stop did not end the batch");
    }

    // Regression, green without the copy too: with no outer pair, or one of another account, the content is fetched and sent.
    private static async Task TodaysWay(Fixture f)
    {
        Check.Require(!f.Inner.SameAccountSpace(f.Inner with { Provider = "different" }), "The service was ignored");
        Check.Require(!f.Inner.SameAccountSpace(f.Inner with { ConnectionId = "different" }), "The connection was ignored");
        Check.Require(!f.Inner.SameAccountSpace(f.Inner with { Roots = f.Inner.Roots! with { RemoteNamespaceId = "different" } }), "The namespace was ignored");
        await f.Actor(covered: false).RunAsync([await f.Cold("alone", older: "before")], true, default);
        var account = f.Inner with { Id = Guid.NewGuid().ToString("N"), ConnectionId = "another" };
        await f.Db.Pairs.AddAsync(account, default);
        await f.Actor(account).RunAsync([await f.Cold("foreign", pair: account)], true, default);
        Check.Require(f.Copies.Count == 0 && f.Lookups == 0 && f.Fetched.SequenceEqual(["rev-alone", "rev-foreign"]) &&
            f.Uploads.SequenceEqual([("/Second/alone", "before", "alone"), ("/Second/foreign", null, "foreign")]), $"An ordinary file did not go up with its content: {string.Join(", ", f.Uploads)}");
    }

    /// <summary>One inner pair in a registered outer folder, and a Dropbox that answers the copies and the reads by path or revision. A file's content is its name.</summary>
    internal sealed class Fixture : IRemoteWriter, IAccountFiles, IDisposable
    {
        internal readonly Db Db;
        internal readonly PairDef Inner;
        private readonly PairDef outer;
        private readonly HttpClient http;
        private readonly DropboxProvider dropbox;
        private readonly long connection;
        internal readonly List<(string Id, string To)> Copies = [];
        internal readonly List<DeleteItem> Deletes = [];
        internal readonly List<MoveItem> Moves = [];
        internal int DeleteGroups, MoveGroups;
        internal readonly List<(string Path, string? IfRev, string Content)> Uploads = [];
        internal readonly List<string> Reads = [], Fetched = [];
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Lines = new();
        internal readonly Dictionary<string, object> There = [];
        internal readonly HashSet<string> Forgotten = [], CutOff = [];
        internal int Launches, Lookups, Relists;
        internal bool Shortened;
        internal Outcome? DeleteReply;
        internal PathScope Scope = null!;
        internal Func<string, string, object?>? Answer;
        internal Func<string, BaseFacts?, BaseFacts?>? Known;
        internal Action? Reading, Waiting, Uploading, Copied, Deleted, Moved;

        internal Fixture(Db db, PairDef outer, string folder)
        {
            (Db, this.outer) = (db, outer);
            Inner = LocalWalkChecks.Pair(folder) with { Id = Guid.NewGuid().ToString("N"), RemoteRoot = "/Second" };
            http = new(new DropboxProviderChecks.ReplyWire(Reply));
            dropbox = DropboxProviderChecks.Provider(http);
            connection = CloudFiles.CfConnectSyncRoot(outer.LocalRoot, (request, _, version, offset, length) =>
            {
                var rev = version!.Value.Rev;
                lock (Fetched) if (!Fetched.Contains(rev)) Fetched.Add(rev);
                CloudFiles.CfExecute(request, offset, length, Encoding.UTF8.GetBytes(rev["rev-".Length..])[(int)offset..(int)(offset + length)]);
            }, _ => { }, new Loop.RepairChecks.Log());
        }
        public void Dispose()
        {
            CloudFiles.CfDisconnectSyncRoot(connection);
            http.Dispose();
        }

        internal async Task Start()
        {
            if (Db.Pairs.Find(Inner.Id) == null) await Db.Pairs.AddAsync(Inner, default);
            DeleteReply = null; Moved = null;
            Deletes.Clear(); Moves.Clear(); DeleteGroups = MoveGroups = 0; Deleted = null;
            Copies.Clear(); Uploads.Clear(); Reads.Clear(); Fetched.Clear(); Lines.Clear(); There.Clear(); Forgotten.Clear(); CutOff.Clear();
            (Launches, Lookups, Relists, Shortened) = (0, 0, 0, false);
            Scope = new(Inner, DriveType.Fixed);
            (Answer, Known, Reading, Waiting, Uploading, Copied) = (null, null, null, null, null, null);
        }

        internal Actor Actor(PairDef? pair = null, bool covered = true, IRemoteWriter? writer = null, IRemoteReader? reader = null) =>
            new(pair ?? Inner, () => pair == null ? Scope : new(pair, DriveType.Fixed), Db.Observed, Db.Base, PcUser.Device(), reader ?? dropbox, writer ?? this,
                SettingsParser.Load(), new Loop.RepairChecks.Log(Lines.Enqueue), TimeProvider.System, () => Relists++) { Covering = covered ? (outer, "inner", Agreed) : null };

        private BaseFacts?[] Agreed(string[] keys)
        {
            Lookups++;
            return Db.Pairs.Lookup(outer.Id, (find, _, load) =>
            {
                load(keys);
                return Array.ConvertAll(keys, key => Known is { } known ? known(key, find(key)?.Base) : find(key)?.Base);
            });
        }

        internal LocalFacts? Local(string name) => LocalStat.Read(Path.Combine(Inner.LocalRoot, name));
        internal ItemRow Row(string name, PairDef? pair = null) => Db.Pairs.Find((pair ?? Inner).Id, PathNames.Key(name))!;

        internal async Task<Step> Resident(string name)
        {
            File.WriteAllText(Path.Combine(Inner.LocalRoot, name), name);
            await Db.Observed.ApplyLocalAsync(Inner.Id, [new(name, Local(name))], null, default);
            return new(Op.Upload, Row(name));
        }

        internal RemoteFacts Place(string name)
        {
            var facts = new RemoteFacts(false, "id:" + name, "rev-" + name, Hash(name), name.Length, 1);
            var full = Path.Combine(Inner.LocalRoot, name);
            CloudFiles.CfCreatePlaceholders(Path.GetDirectoryName(full)!, Path.GetFileName(full), (facts.Rev!, facts.Hash!, facts.Size), DateTimeOffset.FromUnixTimeSeconds(facts.Modified));
            return facts;
        }

        // An online-only file the outer pair synced (known), and the older version that the inner pair's own place in Dropbox can have.
        internal async Task<Step> Cold(string name, bool known = true, string? older = null, PairDef? pair = null)
        {
            var facts = Place(name);
            var id = (pair ?? Inner).Id;
            await Db.Observed.ApplyLocalAsync(id, [new(name, Local(name))], null, default);
            if (older != null && pair == null) There[Inner.RemoteRoot + "/" + name] = Metadata("id:older", older, older, Inner.RemoteRoot + "/" + name);
            if (older != null) await Db.Observed.ApplyRemoteAsync(id, [new(name, new(false, "id:older", older, Hash(older), older.Length, 1))], null, default);
            if (known)
            {
                var path = "inner/" + name;
                await Db.Observed.ApplyLocalAsync(outer.Id, [new(path, Local(name))], null, default);
                await Db.Observed.ApplyRemoteAsync(outer.Id, [new(path, facts)], null, default);
                var row = Row(path, outer);
                await Db.Base.RecordAsync(outer.Id, [new(row, RecordKind.Synced, row.Local, facts, null, null, 0)], default);
            }
            return new(Op.Upload, Row(name, pair));
        }

        internal async Task<ItemRow> SyncedCold(string name, bool pinned = false)
        {
            var row = (await Cold(name)).Row;
            if (pinned) ExplorerMarks.Pin(Inner, Scope, name, true);
            var facts = Row("inner/" + name, outer).Remote;
            await Db.Base.RecordAsync(Inner.Id, [new(row, RecordKind.Synced, Local(name), facts, null, null, 0)], default);
            return Row(name);
        }

        internal void Replace(string name)
        {
            File.Delete(Path.Combine(Inner.LocalRoot, name));
            CloudFiles.CfCreatePlaceholders(Inner.LocalRoot, name, ("rev-another", Hash("another"), "another".Length), DateTimeOffset.FromUnixTimeSeconds(1));
        }
        internal async Task SeeInDropbox(string name) =>
            await Db.Observed.ApplyRemoteAsync(Inner.Id, [new(name, (await dropbox.ReadOneAsync("/Second/" + name, default)).Facts)], null, default);

        internal static string Hash(string content)
        {
            using var hash = new ContentHash();
            hash.Append(Encoding.UTF8.GetBytes(content));
            return hash.Finish();
        }
        internal static Dictionary<string, object> Metadata(string id, string rev, string content, string path) => new() { [".tag"] = "file", ["id"] = id, ["rev"] = rev,
            ["size"] = content.Length, ["content_hash"] = Hash(content), ["client_modified"] = "2025-01-01T00:00:00Z", ["path_display"] = path };
        internal static object Success(object file) => new Dictionary<string, object> { [".tag"] = "success", ["success"] = file };
        internal static object Failure(string reason) => new Dictionary<string, object> { [".tag"] = "failure", ["failure"] = JsonSerializer.Deserialize<JsonElement>(reason) };

        private object[] entries = [];
        private async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var argument = body.RootElement;
            var route = Routes.NameOf(request.RequestUri);
            switch (route)
            {
                case DropboxProtocol.GetMetadata:
                    var path = argument.GetProperty("path").GetString()!;
                    Reads.Add(path);
                    Reading?.Invoke();
                    if (CutOff.Contains(path)) return await DropboxProviderChecks.Json("""{".tag":"file","id":""");
                    var rev = path.StartsWith("rev:rev-", StringComparison.Ordinal) ? path["rev:".Length..] : null;
                    var found = rev == null ? There.GetValueOrDefault(path) : Forgotten.Contains(rev) ? null : Metadata("id:" + rev["rev-".Length..], rev, rev["rev-".Length..], "/Elsewhere/file");
                    return found != null ? await Json(found) : new(HttpStatusCode.Conflict) { Content = new StringContent("""{"error_summary":"path/not_found/","error":{".tag":"path","path":{".tag":"not_found"}}}""") };
                case DropboxProtocol.Copy:
                    Launches++;
                    var (id, to) = Asked(argument);
                    return await Json(new { metadata = Copy(id, to) });
                case DropboxProtocol.CopyBatch:
                    Launches++;
                    entries = [.. argument.GetProperty("entries").EnumerateArray().Select(Asked).Select(asked => Answer?.Invoke(asked.Id, asked.To) ?? Success(Copy(asked.Id, asked.To)))];
                    Check.Require(!argument.GetProperty("autorename").GetBoolean(), "A taken name would have got a second file");
                    return await Json(new Dictionary<string, object> { [".tag"] = "async_job_id", ["async_job_id"] = "job" });
                case DropboxProtocol.CopyBatchCheck:
                    return await Json(new Dictionary<string, object> { [".tag"] = "complete", ["entries"] = Shortened ? entries[1..] : entries });
                default: throw new InvalidDataException("Unexpected request " + route);
            }
        }
        private (string Id, string To) Asked(JsonElement entry)
        {
            var asked = (entry.GetProperty("from_path").GetString()!, entry.GetProperty("to_path").GetString()!);
            Copies.Add(asked);
            return asked;
        }
        private object Copy(string id, string to) => There[to] = Metadata("id:copy-" + id["id:".Length..], "copy-" + id["id:".Length..], id["id:".Length..], to);
        private static Task<HttpResponseMessage> Json(object value) => DropboxProviderChecks.Json(JsonSerializer.Serialize(value));

        public async Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves, bool copy, CancellationToken ct, Func<CancellationToken, Task<bool>>? confirm = null)
        {
            if (!copy) {
                MoveGroups++;
                Moves.AddRange(moves);
                var moved = moves.Select(move => {
                    if (confirm != null || There.ContainsKey(move.ToPath) || !There.TryGetValue(move.FromPath, out var source) ||
                        source is not Dictionary<string, object> file || (string)file["id"] != move.Id) return new WriteResult(Outcome.Changed, null, null, null);
                    There.Remove(move.FromPath);
                    file["path_display"] = move.ToPath;
                    There[move.ToPath] = file;
                    return new WriteResult(Outcome.Done, new(false, move.Id!, (string)file["rev"], (string)file["content_hash"], (int)file["size"], 1), null, null);
                }).ToArray();
                Moved?.Invoke();
                return moved;
            }
            Waiting?.Invoke();
            var replies = await dropbox.Relocate(moves, copy, ct, confirm);
            Copied?.Invoke();
            return replies;
        }
        public async Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct)
        {
            Uploading?.Invoke();
            var replies = new List<WriteResult>();
            foreach (var item in items)
            {
                using var content = new StreamReader(item.Content);
                Uploads.Add((item.RemotePath, item.IfRev, await content.ReadToEndAsync(ct)));
                replies.Add(new(Outcome.Done, new(false, "id:sent", "sent", Hash(Uploads[^1].Content), item.Source.Size, 1), null, null));
            }
            return replies;
        }
        public int UploadBatchMaximum => dropbox.UploadBatchMaximum;
        public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> remotePaths, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct)
        {
            DeleteGroups++;
            Deletes.AddRange(items);
            var replies = items.Select(item => {
                if (DeleteReply is { } reply) return new WriteResult(reply, null, null, null);
                if (item.Confirm != null || There.GetValueOrDefault(item.RemotePath) is not Dictionary<string, object> file ||
                    item.ParentRev != (string)file["rev"] || item.Id != null && item.Id != (string)file["id"]) return new WriteResult(Outcome.Changed, null, null, null);
                There.Remove(item.RemotePath);
                return new WriteResult(Outcome.Done, null, null, null);
            }).ToArray();
            Deleted?.Invoke();
            return Task.FromResult<IReadOnlyList<WriteResult>>(replies);
        }
        public (IRemoteReader Reader,IRemoteWriter Writer) ForHome() => throw new NotSupportedException();
        public int DeleteMaximum => throw new NotSupportedException();
        public int RelocateMaximum(bool copy) => throw new NotSupportedException();
        public string? DestinationNamespace(string path, string id) => throw new NotSupportedException();
        public Task<(string? Link, WriteResult? Failure)> Link(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<RevisionList> Revisions(string path, CancellationToken ct) => throw new NotSupportedException();
        public Task<WriteResult> Restore(string path, string? rev, CancellationToken ct) => throw new NotSupportedException();
        public Task<(Stream Body, long? Size)> Content(string path, bool zip, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> VideoLink(string path, CancellationToken ct) => throw new NotSupportedException();
    }
}
