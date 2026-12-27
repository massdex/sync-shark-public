using SyncShark.Cases.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Trips is renamed to Holidays here while Dropbox holds changes in it that this device does not have yet: it stays one folder,
/// unless the move would hide a change or let it be taken for deleted.</summary>
internal static class RenamedWithChangesCheck
{
    private static readonly byte[] Same = [1], Edited = [2, 3];
    private static readonly string[] Usual = ["Trips/a", "Trips/b", "Trips/Day1/c", "Album/p"];

    // What happens in Dropbox and here before the rename, and what the store alone is told of Dropbox after it. Paper is a new document in
    // Dropbox, which lists it as one that cannot be downloaded, with its number or without. Late: Dropbox changes, and it is observed, once the
    // move was decided and before Dropbox does it.
    private sealed record Case(string Name, Action<SyncedPair> Dropbox, Action<SyncedPair>? Here = null, RemoteSeen? Told = null, Func<PairRules, PairRules>? Rules = null, string? Paper = null, bool Numbered = false, bool Late = false);

    private static void Edit(SyncedPair f, string path) => f.cloud.User.Edit("/Parent/" + path, Edited);
    private static void Add(SyncedPair f, string path) => f.cloud.User.Create("/Parent/" + path, Edited);
    private static void Fold(SyncedPair f, string path) => f.cloud.User.CreateFolder("/Parent/" + path);
    private static void Gone(SyncedPair f, string path) { if (Directory.Exists(f.At(path))) Directory.Delete(f.At(path), true); else File.Delete(f.At(path)); }

    // The files under Holidays on both sides in the end; a name with a star holds the content of Dropbox.
    private static readonly (Case Case, string[] Files)[] One =
    [
        (new("edit", f => Edit(f, "Trips/a")), ["a*", "b", "Day1/c"]),
        (new("edit in a subfolder", f => Edit(f, "Trips/Day1/c")), ["a", "b", "Day1/c*"]),
        (new("photo", f => Add(f, "Trips/new")), ["a", "b", "Day1/c", "new*"]),
        (new("photo once the move is decided", f => Add(f, "Trips/new"), Late: true), ["a", "b", "Day1/c", "new*"]),
        (new("photo in Day1", f => Add(f, "Trips/Day1/new")), ["a", "b", "Day1/c", "Day1/new*"]),
        (new("photo in a new folder in Day1", f => { Fold(f, "Trips/Day1/s"); Add(f, "Trips/Day1/s/new"); }), ["a", "b", "Day1/c", "Day1/s/new*"]),
        (new("Paper", _ => { }, Paper: "Trips/doc"), ["a", "b", "Day1/c"]),
        (new("Paper with a number", _ => { }, Paper: "Trips/doc", Numbered: true), ["a", "b", "Day1/c"]),
        (new("all at once", f => { Edit(f, "Trips/a"); Fold(f, "Trips/s"); Add(f, "Trips/s/new"); }, Paper: "Trips/doc"), ["a*", "b", "Day1/c", "s/new*"]),
        // What is deleted here goes from Dropbox too, and does not split the folder as long as the change is elsewhere.
        (new("b deleted here, edit elsewhere", f => Edit(f, "Trips/Day1/c"), f => Gone(f, "Trips/b")), ["a", "Day1/c*"]),
        (new("b deleted here, photo elsewhere", f => Add(f, "Trips/Day1/new"), f => Gone(f, "Trips/b")), ["a", "Day1/c", "Day1/new*"]),
        (new("Day1 deleted here, photo beside it", f => Add(f, "Trips/new"), f => Gone(f, "Trips/Day1")), ["a", "b", "new*"]),
    ];

    // Each differs from a case above by one obstacle; the change of Dropbox keeps its place, its number and its content.
    private static readonly (Case Case, string Kept)[] Split =
    [
        (new("photo in Day1, deleted here", f => Add(f, "Trips/Day1/new"), f => Gone(f, "Trips/Day1")), "Trips/Day1/new"),
        (new("photo in a new folder in Day1, deleted here", f => { Fold(f, "Trips/Day1/s"); Add(f, "Trips/Day1/s/new"); }, f => Gone(f, "Trips/Day1")), "Trips/Day1/s/new"),
        (new("edit in Day1, deleted here", f => Edit(f, "Trips/Day1/c"), f => Gone(f, "Trips/Day1")), "Trips/Day1/c"),
        (new("Paper in Day1, deleted here", _ => { }, f => Gone(f, "Trips/Day1"), Paper: "Trips/Day1/doc"), "Trips/Day1/doc"),
        (new("edited file deleted here", f => Edit(f, "Trips/a"), f => Gone(f, "Trips/a")), "Trips/a"),
        (new("edited file moved into Day1 here", f => Edit(f, "Trips/a"), f => File.Move(f.At("Trips/a"), f.At("Trips/Day1/a"))), "Trips/a"),
        (new("a new item not read", f => Add(f, "Trips/new"), Told: new("Trips/other", new(false, "id:other", "r", "h", -1, 0))), "Trips/new"),
        (new("a file replaced", f => { Add(f, "Trips/new"); f.cloud.User.Delete("/Parent/Trips/b"); f.cloud.User.Create("/Parent/Trips/b", Edited); }), "Trips/new"),
        (new("new name left out", f => Add(f, "Trips/new"), Rules: r => r with { Exclusions = [new("Holidays/new")] }), "Trips/new"),
        (new("first sync in the old folder", f => Add(f, "Trips/new"), Rules: r => r with { FirstSyncs = [Range("Trips/later")] }), "Trips/new"),
        (new("first sync in the new folder", f => Add(f, "Trips/new"), Rules: r => r with { FirstSyncs = [Range("Holidays/later")] }), "Trips/new"),
        (new("removal in the old folder", f => Add(f, "Trips/new"), Rules: r => r with { Removals = [new("Trips/later", Side.Local, "1")] }), "Trips/new"),
        (new("removal in the new folder", f => Add(f, "Trips/new"), Rules: r => r with { Removals = [new("Holidays/later", Side.Local, "1")] }), "Trips/new"),
    ];

    private static FirstSyncRange Range(string path) => new(path, FirstRunPolicy.NewestWins, OneSidePolicy.CopyOnly, Scanned: true);

    public static Task Run() => Check.All([
        new("download after rename", () => RenamedParent(false)), new("restore after rename", () => RenamedParent(true)),
        .. One.Select(x => new Check("one folder: " + x.Case.Name, () => Stays(x.Case, x.Files))),
        .. Split.Select(x => new Check("item by item: " + x.Case.Name, () => Splits(x.Case, x.Kept))),
        new(nameof(MovedIn), MovedIn), new(nameof(RenamedInDropbox), RenamedInDropbox), new(nameof(MutedAddition), MutedAddition),
        new(nameof(DeletedOnceReported), DeletedOnceReported), new(nameof(OneNotice), OneNotice), new(nameof(NoNotice), NoNotice),
        new(nameof(AnotherFolder), AnotherFolder), new(nameof(LostAnswer), LostAnswer)]);

    private static async Task RenamedParent(bool restore)
    {
        const string path = "Trips/a";
        await using var f = await SyncedPair.Synced(path);
        var source = f.cloud.User.Edit("/Parent/" + path, Edited);
        var expected = f.Row(path)!.Local!;
        (string Entry, string Path)? copy = null;
        if (restore)
        {
            File.WriteAllBytes(f.At("copy"), Edited);
            copy = await f.Files.Recycle(f.pair, "copy", f.Files.Read(f.pair, "copy")!, default);
        }
        Directory.Move(f.At("Trips"), f.At("Holidays"));
        try { await Install(expected); throw new InvalidDataException("Replaced a file that moved"); }
        catch (ChangedUnderneathException) { }
        Check.Require(!Directory.Exists(f.At("Trips")) && File.ReadAllBytes(f.At("Holidays/a")).SequenceEqual(Same), "A replacement brought the old folder back or changed the moved file");
        await Install(null);
        Check.Require(File.ReadAllBytes(f.At(path)).SequenceEqual(Edited), "A new file did not get its folder");

        async Task Install(LocalFacts? local)
        {
            if (restore)
                Check.Require(await f.Files.TryRestore(f.pair, path, source, local, copy!.Value, f.cloud.NewHash, () => Task.FromResult(true), default) != null, "The bin copy was lost");
            else
            {
                using var hash = f.cloud.NewHash();
                using var body = new MemoryStream(Edited);
                await f.Files.Place(f.pair, path, source, local, body, hash, () => Task.FromResult(true), default);
            }
        }
    }

    // Everything on the disk is observed in one go, with what is no longer there.
    private static async Task See(SyncedPair f)
    {
        var known = await f.db.Observed.SubtreeAsync(f.pair.Id, "", default).Select(r => r.Path).ToArrayAsync();
        var there = Directory.EnumerateFileSystemEntries(f.At(""), "*", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(f.At(""), p).Replace('\\', '/'));
        await f.Observe([.. known.Concat(there).Distinct().Where(p => p.Length != 0).Select(f.Seen)]);
    }

    // The pair with the change of Dropbox and the rename both observed, and nothing decided yet; with the number of Trips in Dropbox.
    private static async Task<(SyncedPair Pair, string Id)> Renamed(Case c, string? distinct = null)
    {
        var f = await SyncedPair.Synced(path => path == distinct ? Edited : Same, Usual);
        var id = (await f.InDropbox("Trips"))!.Id;
        if (c.Late) f.cloud.BeforeMove = _ => { f.cloud.BeforeMove = null; c.Dropbox(f); f.ObserveDropbox().GetAwaiter().GetResult(); };
        else c.Dropbox(f);
        if (c.Paper is { } paper)
        {
            var doc = f.cloud.User.Create("/Parent/" + paper, Edited).Id;
            f.Listed = facts => facts.Id == doc ? new(false, c.Numbered ? doc : "", null, null, RemoteFacts.NonDownloadable, 0) : facts;
            f.Reader = new PairLoopChecks.Reader(f.cloud);
        }
        await f.ObserveDropbox();
        if (c.Told is { } told) await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [told], null, default);
        if (c.Rules is { } rules) await f.db.Pairs.SetRulesAsync(f.pair.Id, rules, default);
        c.Here?.Invoke(f); Directory.Move(f.At("Trips"), f.At("Holidays"));
        await See(f);
        return (f, id);
    }

    private static string Story(SyncedPair f) => $"Done [{string.Join(", ", f.sent)}], Dropbox [{string.Join(", ", f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Select(e => e.Path + ":" + e.Facts?.Id))}]";
    private static async Task RequireWhole(SyncedPair f, string id, bool whole)
    {
        Console.WriteLine(Story(f));
        Check.Require(((await f.InDropbox("Holidays"))?.Id == id) == whole, (whole ? "The folder did not move as one. " : "The folder moved over a change it hides. ") + Story(f));
        if (whole) Check.Require(await f.InDropbox("Trips") == null && f.Row("Trips") == null && f.sent.Count(s => s.StartsWith(nameof(Op.MoveRemote), StringComparison.Ordinal)) == 1, "The old folder is still there. " + Story(f));
    }

    // What the store holds below this name, asked with the key it stores.
    private static ValueTask<ItemRow[]> Below(SyncedPair f, string folder) => f.db.Observed.SubtreeAsync(f.pair.Id, PathNames.Key(folder), default).ToArrayAsync();

    private static ValueTask<int> Waits(SyncedPair f, string path) => f.db.Observed.DirtyKeysAsync(f.pair.Id, default).CountAsync(d => d.Key == PathNames.Key(path));
    // Asked after each turn: a document that was listed at this place before the turn is settled by it. One that waits for a next try, even
    // without a word, and settles then looks the same in the end.
    private static async Task RequireNoWait(SyncedPair f, string path) =>
        Check.Require(f.Row(path)?.Remote == null || await Waits(f, path) == 0, $"The Paper document waits after a turn: {f.Row(path)}. {Story(f)}");

    // The document has its number and its place in Dropbox, and here nothing was done or tried in vain with it, or waits: every download that
    // Dropbox was asked for is one of another file that arrived.
    private static async Task RequirePaper(SyncedPair f, string path, string id)
    {
        var notices = await f.db.Notices.NoticesAsync(f.pair.Id, default).Where(n => n.Path == path).CountAsync();
        var waits = await Waits(f, path);
        var asked = ((PairLoopChecks.Reader)f.Reader!).Calls[nameof(IRemoteReader.DownloadAsync)];
        Check.Require((await f.InDropbox(path))?.Id == id && f.Row(path) is { Remote.Size: RemoteFacts.NonDownloadable, Local: null, Base: null, Tries: 0, LastError: null } && notices == 0 && waits == 0 &&
            asked == f.sent.Count(s => s.StartsWith(nameof(Op.Download) + " ", StringComparison.Ordinal)) &&
            !File.Exists(f.At(path)) && !f.sent.Concat(f.failed).Any(s => s.EndsWith("/doc", StringComparison.Ordinal)), $"The Paper document: {f.Row(path)}, {notices} notices, waiting {waits}, downloads asked for {asked}, failed [{string.Join(", ", f.failed)}]. {Story(f)}");
    }

    private static async Task Stays(Case c, string[] files)
    {
        var (f, id) = await Renamed(c);
        await using var _ = f;
        var paper = c.Paper == null ? null : (await f.InDropbox(c.Paper))!.Id;
        var before = await Below(f, "Trips");
        Check.Require(before.Any(r => r is { Path: "Trips/b", Base: not null }), "The store was asked for a name it does not hold");
        // What was synced, also when it is deleted here, and nothing else has a last sync at the new name.
        var synced = before.Where(r => r.Base != null).Select(r => "Holidays" + r.Path["Trips".Length..]).ToHashSet();
        // Dropbox's next listing would clear what the record of the move left at the old name, and bring what it had invented at the new one.
        var recorded = false;
        f.AfterTurn = async () =>
        {
            if (paper != null) await RequireNoWait(f, "Holidays/doc");
            if (recorded || !f.sent.Any(s => s.StartsWith(nameof(Op.MoveRemote), StringComparison.Ordinal))) return;
            recorded = true;
            ItemRow[] old = await Below(f, "Trips"), moved = await Below(f, "Holidays");
            Check.Require(old.Length == 0, $"The store still holds [{string.Join(", ", old.Select(r => r.Path))}] under the old name");
            Check.Require(synced.SetEquals(moved.Where(r => r.Base != null).Select(r => r.Path)) && !moved.Any(r => r is { Base: null, Remote: not null }), $"The store holds [{string.Join(", ", moved.Select(r => $"{r.Path}:{r.Remote?.Id}, synced {r.Base != null}"))}] before Dropbox reported it");
        };
        await f.Settled();
        Check.Require(recorded, "The move was not recorded. " + Story(f));
        await RequireWhole(f, id, true);
        TreeEntry[] expected = [.. files.Select(p => new TreeEntry("Holidays/" + p.TrimEnd('*'), p.EndsWith('*') ? Edited : Same)), new("Album/p", Same)];
        expected = [.. expected.SelectMany(e => PathNames.Ancestors(e.Path)).Distinct().Select(folder => new TreeEntry(folder, null)), .. expected];
        TreeCompare.Equal(expected, Convergence.PcUser.Local(f.pair.LocalRoot), "PC. " + Story(f));
        if (paper != null) { expected = [.. expected, new("Holidays/doc", Edited)]; await RequirePaper(f, "Holidays/doc", paper); }
        TreeCompare.Equal(expected, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox. " + Story(f));
    }

    private static async Task Splits(Case c, string kept)
    {
        var (f, id) = await Renamed(c);
        await using var _ = f;
        var change = await f.InDropbox(kept);
        if (c.Paper != null) f.AfterTurn = () => RequireNoWait(f, kept);
        await f.Turns();
        await RequireWhole(f, id, false);
        var now = await f.InDropbox(kept);
        Check.Require(change != null && now?.Id == change.Id && now.Hash == change.Hash, "A change in Dropbox was lost. " + Story(f));
        if (c.Paper != null) await RequirePaper(f, kept, change!.Id);
    }

    // An independent move keeps just the photo in Trips. A rename on both sides keeps both names of the same file.
    private static Task MovedIn() => SplitNames("Album/p", "Trips/p", [new("Holidays/a", Same)]);
    private static Task RenamedInDropbox() => SplitNames("Trips/a", "Trips/z", [new("Holidays/a", Edited), new("Album/p", Same)]);

    private static async Task SplitNames(string from, string to, TreeEntry[] other)
    {
        var (f, id) = await Renamed(new("", p => p.cloud.User.Move("/Parent/" + from, "/Parent/" + to)), from);
        await using var _ = f;
        var moved = (await f.InDropbox(to))!.Id;
        // Moving or downloading the file recreates its parent. These turns have no local feed to report it.
        f.AfterTurn = () => f.Observe(f.Seen(PathNames.Parent(to)));
        await f.Settled();
        await RequireWhole(f, id, false);
        Check.Require((await f.InDropbox(to))?.Id == moved && f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Count(e => e.Facts?.Id == moved) == 1,
            "The file moved in Dropbox lost its identity or its place. " + Story(f));
        TreeEntry[] expected = [new("Album", null), new("Trips", null), new(to, Edited), new("Holidays", null), new("Holidays/Day1", null),
            new("Holidays/b", Same), new("Holidays/Day1/c", Same), .. other];
        TreeCompare.Equal(expected, Convergence.PcUser.Local(f.pair.LocalRoot), "PC. " + Story(f));
        TreeCompare.Equal(expected, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox. " + Story(f));
    }

    // Hidden notices are no exclusion: the photo goes along, and its new name does not hide the notices of whatever has it.
    private static async Task MutedAddition()
    {
        var (f, id) = await Renamed(new("", p => Add(p, "Trips/new")));
        await using var _ = f;
        await f.db.Pairs.IgnoreAsync(f.pair.Id, "Trips/new", default, mute: true);
        await f.Settled();
        await RequireWhole(f, id, true);
        Check.Require(f.Row("Trips/new") == null && File.Exists(f.At("Holidays/new")), "The hidden photo did not go along. " + Story(f));
    }

    // One notice at the new name. It stays, and stays hidden once it is ignored, while the folder is only decided again.
    private static async Task OneNotice()
    {
        var (f, id) = await Renamed(new("", p => { Edit(p, "Trips/a"); Edit(p, "Trips/b"); }));
        await using var _ = f;
        await f.Settled();
        await RequireWhole(f, id, true);
        var told = SavedNotice.Of(nameof(TextKey.InfoFolderMovedEdited), "Trips");
        foreach (var hidden in new[] { false, true })
        {
            if (hidden) await f.db.Pairs.IgnoreAsync(f.pair.Id, "Holidays", default);
            for (var again = 0; again < 2; again++)
            {
                Directory.SetLastWriteTimeUtc(f.At("Holidays"), Directory.GetLastWriteTimeUtc(f.At("Holidays")).AddMinutes(1));
                await See(f); await f.Turns();
                var shown = await f.db.Notices.NoticesAsync(f.pair.Id, default).Select(n => n.Path + " " + n.Error).ToArrayAsync();
                Check.Require(f.Row("Holidays")!.LastError == told && shown.SequenceEqual(hidden ? [] : ["Holidays " + nameof(TextKey.InfoFolderMovedEdited)]), $"Hidden {hidden}: {f.Row("Holidays")!.LastError}, shown [{string.Join(", ", shown)}]");
            }
        }
    }

    // The notice belongs to the folder that moved. The folder above it is left out and syncs again: the same folder keeps the notice, hidden
    // or not, and another one at its name, on both sides or here alone, never gets it.
    private static async Task AnotherFolder()
    {
        foreach (var hidden in new[] { false, true })
            foreach (var (here, there) in new[] { (false, false), (true, true), (true, false) })
            {
                await using var f = await SyncedPair.Synced("P/Trips/a", "P/Trips/b");
                Edit(f, "P/Trips/a"); await f.ObserveDropbox();
                Directory.Move(f.At("P/Trips"), f.At("P/Holidays")); await See(f);
                await f.Settled();
                var told = SavedNotice.Of(nameof(TextKey.InfoFolderMovedEdited), "P/Trips"); var first = f.Row("P/Holidays")!;
                Check.Require(first.LastError == told, "The folder did not get its notice. " + Story(f));
                if (hidden) await f.db.Pairs.IgnoreAsync(f.pair.Id, "P/Holidays", default);
                if (here) { Gone(f, "P/Holidays"); Directory.CreateDirectory(f.At("P/Holidays")); f.cloud.User.Delete("/Parent/P/Holidays"); }
                if (there) Fold(f, "P/Holidays");
                await MovedIntoRangeCheck.Listed(f, await MovedIntoRangeCheck.SyncAgain(f, "P", here ? OneSidePolicy.KeepEverything : OneSidePolicy.RespectDeletes));
                await f.Settled();
                var now = f.Row("P/Holidays")!;
                Check.Require(now.Base is { } synced && synced.LocalFileId == now.Local?.FileId && synced.RemoteId == now.Remote?.Id && (synced.RemoteId != first.Base!.RemoteId) == here, $"The folder did not sync again: {now}. {Story(f)}");
                var shown = await f.db.Notices.NoticesAsync(f.pair.Id, default).CountAsync(n => n.Path == "P/Holidays");
                var ignored = await f.db.Notices.NoticesAsync(f.pair.Id, default, ignored: true).CountAsync(n => n.Path == "P/Holidays");
                Check.Require(now.LastError == (here ? null : told) && (shown, ignored) == (here ? (0, 0) : hidden ? (0, 1) : (1, 0)), $"Hidden {hidden}, another folder {here}, in Dropbox too {there}: {now.LastError}, shown {shown}, ignored {ignored}");
            }
    }

    // Dropbox moved the folder and its answer was lost, so nothing is carried to the new name: the file edited there earlier meets the newer one
    // here, which wins with its notice, and the edit is an older version of the same file in Dropbox.
    private static async Task LostAnswer()
    {
        RemoteFacts? edit = null;
        var (f, id) = await Renamed(new("", p => edit = p.cloud.User.Edit("/Parent/Trips/a", Edited, DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds())));
        await using var _ = f;
        f.cloud.Faults.Add(new(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.LostAfterWrite));
        var lost = false;
        f.AfterTurn = async () =>
        {
            if (lost || f.cloud.Faults.PendingCount != 0) return;
            lost = true;
            Check.Require((await f.InDropbox("Holidays"))?.Id == id && f.Row("Trips")?.Base != null && !(await Below(f, "Holidays")).Any(r => r.Base != null), "The lost answer was recorded as a move. " + Story(f));
        };
        await f.Settled();
        Check.Require(lost, "No answer was lost. " + Story(f));
        TreeEntry[] expected = [new("Album", null), new("Holidays", null), new("Holidays/Day1", null), new("Holidays/a", Same), new("Holidays/b", Same), new("Holidays/Day1/c", Same), new("Album/p", Same)];
        TreeCompare.Equal(expected, Convergence.PcUser.Local(f.pair.LocalRoot), "PC. " + Story(f));
        TreeCompare.Equal(expected, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox. " + Story(f));
        var notices = await f.db.Notices.NoticesAsync(f.pair.Id, default).Select(n => n.Path + " " + n.Error).ToArrayAsync();
        Check.Require(notices.Contains("Holidays/a " + nameof(TextKey.InfoNewestPcWon)) && !notices.Any(n => n.EndsWith(nameof(TextKey.InfoFolderMovedEdited), StringComparison.Ordinal)), $"Notices [{string.Join(", ", notices)}]");
        var now = (await f.InDropbox("Holidays/a"))!;
        var older = edit!; using var kept = new MemoryStream(); f.cloud.OpenRevision(older.Rev!).CopyTo(kept);
        Check.Require(now.Id == older.Id && now.Rev != older.Rev && kept.ToArray().SequenceEqual(Edited), "The edit cannot be read back from the history of the file. " + Story(f));
    }

    // No notice for a new photo or for a file whose notices are hidden.
    private static async Task NoNotice()
    {
        foreach (var why in new[] { "photo", "hidden" })
        {
            var (f, id) = await Renamed(new("", p => { if (why == "photo") Add(p, "Trips/new"); else Edit(p, "Trips/a"); }));
            await using var _ = f;
            if (why == "hidden") await f.db.Pairs.IgnoreAsync(f.pair.Id, "Trips/a", default, mute: true);
            await f.Turns();
            Check.Require((await f.InDropbox("Holidays"))?.Id == id && SavedNotice.Read(f.Row("Holidays")!.LastError).Reason != nameof(TextKey.InfoFolderMovedEdited), $"{why}: {f.Row("Holidays")!.LastError}. {Story(f)}");
        }
    }

    // Holidays is deleted here after Dropbox reported what moved and before all of it is recorded here: nothing Dropbox changed goes with it.
    private static async Task DeletedOnceReported()
    {
        var (f, id) = await Renamed(new("", p => { Edit(p, "Trips/a"); Add(p, "Trips/new"); }));
        await using var _ = f;
        await f.StopAfter("Download Holidays/a");
        Directory.Delete(f.At("Holidays"), true); await See(f);
        await f.Turns();
        Check.Require((await f.InDropbox("Holidays/a"))?.Size == Edited.Length && (await f.InDropbox("Holidays/new"))?.Size == Edited.Length, "A change of Dropbox was deleted. " + Story(f));
    }
}
