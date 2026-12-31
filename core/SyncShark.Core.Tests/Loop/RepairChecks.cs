using SyncShark.Core.Act;
using SyncShark.Google;
using Drive = SyncShark.Core.Tests.Dropbox.DriveProviderChecks;
using static SyncShark.Core.Tests.Dropbox.DriveInventoryChecks;
using static SyncShark.Core.Tests.Dropbox.DropboxProviderChecks;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;

namespace SyncShark.Core.Tests.Loop;

internal static class RepairChecks
{
    internal sealed class Log(Action<string>? receive = null) : ILog { public void Line(string text) => receive?.Invoke(text); }
    internal static async Task<PairDef> Bound(string root, FakeDropbox account)
    {
        account.User.CreateFolder("/Parent");
        var (ids, _) = await SyncShark.Host.Host.ReadRootsAsync(Convergence.PcUser.Device(), root, "/Parent", account, default);
        return new("pair", "Pair", root, "/Parent", account.Provider, "account", new([], []), ids, null);
    }
    /// <summary>Waits until <c>done</c> holds, surfacing a failure of the running loop or volume pump at once.</summary>
    internal static Func<Func<bool>, Task> Until(Task pump, Task running, CancellationToken ct) => async done => {
        while (!done()) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; if (pump.IsCompleted) await pump; await Task.Yield(); }
    };
    /// <summary>The same wait under the hang limit; when it runs out, the failure says what never came.</summary>
    internal static Task Until(string awaited, Task pump, Task running, CancellationToken ct, Func<bool> done) => Check.Within(awaited, limit => Until(pump, running, limit)(done), ct);
    /// <summary>Stops this work and waits for its end. A failure of the work is thrown; that it was stopped is none.</summary>
    internal static async Task Stopped(Task work, CancellationTokenSource stop)
    {
        stop.Cancel();
        try { await Check.Within("the stopped work ended", ct => work.WaitAsync(ct)); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
    /// <summary>Whether the pair has settled: its loop is idle and none of its rows is due.</summary>
    internal static bool Quiet(PairLoop loop, Db db, PairDef pair, CancellationToken ct) =>
        loop.Status.Phase == PairPhase.Idle && DueBatch.Read(db, pair.Id, db.NowMs, int.MaxValue, ct).Batch.Rows.Count == 0;
    /// <summary>Starts the pair's loop on this volume and the volume's pump; <c>Work</c> ends when both stop.</summary>
    internal static (PairLoop Loop, Task Work, Func<Func<bool>, Task> Until) Start(PairDef pair, Db db, VolumeFeed volume, FakeDropbox cloud, ILog log,
        TimeProvider clock, CancellationToken ct, IRemoteReader? reader = null)
    {
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((reader ?? cloud, cloud)), SettingsParser.Load(), log, clock);
        var pump = volume.RunAsync(ct); var running = loop.RunAsync(ct);
        return (loop, Task.WhenAll(running, pump), Until(pump, running, ct));
    }
    /// <summary>A pair bound at the device's "pair" folder to a fresh fake account.</summary>
    internal static async Task<(PairDef Pair, FakeDropbox Cloud)> Bound(Convergence.PcUser pc, TimeProvider? clock = null)
    {
        var cloud = new FakeDropbox(clock ?? TimeProvider.System);
        return (await Bound(Directory.CreateDirectory(pc.At("pair")).FullName, cloud), cloud);
    }

    /// <summary>A new store in the device's folder that holds this pair.</summary>
    internal static async Task<Db> Stored(Convergence.PcUser pc, PairDef pair, TimeProvider? clock = null)
    {
        var db = await Db.OpenAsync(pc.At("fixture.db"), default, clock ?? TimeProvider.System);
        await db.Pairs.AddAsync(pair, default);
        return db;
    }

    private static async Task NamedRoots()
    {
        using var pc = new Convergence.PcUser();
        var (pair, cloud) = await Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("ranges.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var scope = new PathScope(pair, DriveType.Fixed); var log = new Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        const string request = "i\u0307/CAFÉ", child = request + "/child", literal = "i\u0307/cafe\u0301";
        var path = Path.Combine(pair.LocalRoot, literal);
        Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "child"), "bytes");
        var peer = cloud.User.Create("/Parent/" + child, [1]);
        var control = new LocalFacts(false, 7, 1, 1);
        await db.Observed.ApplyLocalAsync(pair.Id, [new("İ/CAFÉ/child", control)], null, default);
        ItemRow? Find(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name));
        async Task Scan()
        {
            var result = await Repair.RunAsync(pair, volume, db.Observed, cloud, false, request, log, default);
            Check.Require(result.LocalComplete && result.RemoteComplete && Find(child)?.Remote == peer && Find("İ/CAFÉ/child")?.Local == control,
                "Named scan used the folded request or crossed the range boundary");
        }
        await Scan();
        Check.Require(Find(child)?.Local is { Size: 5 }, "A selected decomposed folder was skipped");
        var parent = Path.GetDirectoryName(path)!;
        var saved = TestDoubles.AclFixture.Deny(parent, (uint)System.Security.AccessControl.FileSystemRights.ListDirectory);
        try
        {
            var failed = await Repair.RunAsync(pair, volume, db.Observed, cloud, false, request, log, default);
            Check.Require(!failed.LocalComplete && failed.RemoteComplete && Find(child)?.Local is { Size: 5 }, "A thrown intermediate open certified absence");
        }
        finally { TestDoubles.AclFixture.Restore(parent, saved); }
        await Scan();
        var selected = volume.ReadRangeRoot(pair, request, false, scope, null)!;
        Directory.Move(path, path + "-old"); Directory.CreateDirectory(path);
        try
        {
            await foreach (var _ in volume.WalkAsync(pair, scope, selected, default)) { }
            throw new InvalidDataException("A substituted folder certified an empty range");
        }
        catch (ChangedUnderneathException) { }
        foreach (var shape in new[] { "empty", "file", "missing" })
        {
            if (shape == "file") { Directory.Delete(path); File.WriteAllText(path, "file"); }
            if (shape == "missing") File.Delete(path);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(child, control)], null, default);
            await Scan();
            Check.Require(Find(child)?.Local == null && (shape switch {
                "empty" => Find(request)?.Local is { IsFolder: true }, "file" => Find(request)?.Local is { IsFolder: false, Size: 4 },
                _ => Find(request)?.Local == null }), "A terminal range did not retire just the stale side");
        }
    }

    // No pending first sync: a Retry uses the same opening scope. The fake returns one name per page.
    private static async Task TickedFolderListing()
    {
        using var pc = new Convergence.PcUser(); var (pair, cloud) = await Bound(pc);
        const string top = "/Parent/Top", mid = top + "/Mid", keep = mid + "/Keep";
        pair = pair with { Rules = new([new("top/away"), new("top/mid/away")], [new(IgnoreRule.KindName.FolderName, "ignore")]) };
        await using var db = await Stored(pc, pair); var log = new Log();
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        var away = cloud.User.CreateFolder(top + "/Away"); cloud.User.Create(top + "/Away/hidden", [1]);
        cloud.User.Create(top + "/ignore/hidden", [2]); var file = cloud.User.Create(top + "/file", [3]);
        RemoteFacts? Seen(string path) => db.Pairs.Find(pair.Id, PathNames.Key("Top/" + path))?.Remote;
        List<string> requests = [];
        async IAsyncEnumerable<RemotePage> Children(string path, bool retry, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            requests.Add(retry ? path : "one shot");
            yield return new([], "more", true);
            await foreach (var page in cloud.ChildrenAsync(path, ct, retry)) yield return page;
        }
        var reader = new PairLoopChecks.Reader(cloud) { Children = Children, Listing = (path, deleted, ct) => {
            requests.Add((deleted ? "history " : "tree ") + path); return cloud.ListAsync(path, deleted, ct); } };
        async Task Scan(string range, params string[] expected)
        {
            requests.Clear();
            var result = await Repair.RunAsync(pair, volume, db.Observed, reader, false, range, log, default);
            Check.Require(result.LocalComplete && result.RemoteComplete && requests.SequenceEqual(expected) &&
                reader.Calls[nameof(reader.ContinueAsync)] == 0 &&
                (range.Length == 0 ? result.RemoteStart == cloud.Snapshot(pair.RemoteRoot).Cursor : result.RemoteStart.Length == 0),
                $"Wrong listing or cursor for {range}: {string.Join(", ", requests)}");
        }
        Directory.CreateDirectory(pc.At("pair/Top/device"));
        await Scan("Top", top);
        Check.Require(db.Pairs.Find(pair.Id, PathNames.Key("Top/device"))?.Local?.IsFolder == true, "An empty selection skipped the PC walk");
        Check.Require(Seen("file") == file && Seen("Away") == away && Seen("Away/hidden") == null && Seen("ignore") == null,
            "The file alone lost a visible sibling or read a hidden one");
        cloud.User.CreateFolder(mid + "/Away"); var selected = cloud.User.Create(keep + "/deep/file", [4]);
        await Scan("Top", top, mid, "tree " + keep);
        Check.Require(Seen("Mid/Keep/deep/file") == selected, "The last page's ticked folder was not read");
        var other = cloud.User.Create(top + "/Second/item", [5]);
        await Scan("Top", top, "tree " + top);
        Check.Require(Seen("Second/item") == other && Seen("Mid/Keep/deep/file") == selected, "Two ticked folders lost a subtree");
        await Scan("Top/Away", "tree " + top + "/Away");
        cloud.User.Move(top + "/Away", top + "/Moved");
        await Scan("Top", top, "tree " + top);
        Check.Require(Seen("Moved") == away && db.Pairs.Find(pair.Id)!.Rules.Exclusions.Any(e => PathNames.Same(e.Path, "Top/Moved")),
            "The renamed sibling lost its exclusion");
        await Scan("", "tree " + pair.RemoteRoot);
        await Scan(RelativePaths.StoredPath(@"Top/bad\name"), "tree " + pair.RemoteRoot);
        await Scan("Top/file");
        await Scan("Top/missing");
        cloud.SeedUnreadable(mid);
        await Scan("Top/Mid");
    }

    private static async Task WithListing(Func<PairDef, FakeDropbox, Db, Log, VolumeFeed, Task> check)
    {
        using var pc = new Convergence.PcUser(); var (pair, cloud) = await Bound(pc);
        pair = pair with { Rules = new([new("Top/left")], []) };
        await using var db = await Stored(pc, pair); var log = new Log();
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        await check(pair, cloud, db, log, volume);
    }

    private static Task UnaddressableFolderListing(string name, bool unread) =>
        WithListing(async (pair, cloud, db, log, volume) =>
    {
        const string top = "/Parent/Top";
        var file = cloud.User.Create(top + "/" + name + "/file", [1]);
        if (unread) cloud.SeedUnreadable(top + "/" + name);
        string? listed = null;
        var reader = new PairLoopChecks.Reader(cloud) { Listing = (path, deleted, ct) => cloud.ListAsync(listed = path, deleted, ct) };
        var result = await Repair.RunAsync(pair, volume, db.Observed, reader, false, "Top", log, default);
        Check.Require(result.RemoteComplete && reader.Calls[nameof(reader.ChildrenAsync)] == 1 && reader.Calls[nameof(reader.ListAsync)] == 1 && listed == top &&
            db.Pairs.Find(pair.Id, PathNames.Key("Top/" + name + "/file"))?.Remote == file, $"Did not fall back above {name}");
    });

    private static Task FileListing(string name, long size, bool recursive) => WithListing(async (pair, cloud, db, log, volume) =>
    {
        const string top = "/Parent/Top";
        var file = cloud.User.Create(top + "/" + name, [1]) with { Size = size };
        RemotePage page = new([new(top + "/" + name, file)], "end", false);
        var reader = new PairLoopChecks.Reader(cloud) { Children = (_, _, _) => new[] { page }.ToAsyncEnumerable() };
        var result = await Repair.RunAsync(pair, volume, db.Observed, reader, false, "Top", log, default);
        Check.Require(result.RemoteComplete && reader.Calls[nameof(reader.ChildrenAsync)] == 1 &&
            reader.Calls[nameof(reader.ListAsync)] == (recursive ? 1 : 0), $"Wrong fallback for {name} of size {size}");
    });

    private static async Task RangeHistoryListing()
    {
        using var pc = new Convergence.PcUser(); var (pair, cloud) = await Bound(pc);
        var range = new FirstSyncRange("Top", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, DateTimeOffset.UnixEpoch);
        pair = pair with { Rules = new([new("Top/left")], [], FirstSyncs: [range, range with { Path = "Top/nested" }]) };
        await using var db = await Stored(pc, pair); var log = new Log();
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        var live = cloud.User.Create("/Parent/Top/live", [1]);
        cloud.User.Create("/Parent/Top/gone/file", [2]); cloud.User.Delete("/Parent/Top/gone");
        const string nested = "Top/nested/deleted";
        cloud.User.Create("/Parent/" + nested, [3]); cloud.User.Delete("/Parent/" + nested);
        await db.Pairs.BeginFirstSyncAsync(pair.Id, PathNames.Key("Top"), default);
        var reader = new PairLoopChecks.Reader(cloud);
        var result = await Repair.RunAsync(pair, volume, db.Observed, reader, true, "Top", log, default);
        Check.Require(result.RemoteComplete && reader.Calls[nameof(reader.ChildrenAsync)] == 0 && reader.Calls[nameof(reader.ListAsync)] == 1 &&
            db.Pairs.Find(pair.Id, PathNames.Key("Top/live"))?.Remote == live && await db.Observed.IsDeletedNameAsync(pair.Id, PathNames.Key("Top/gone/file"), default),
            "A live-only listing lost history below a deleted folder");
        Check.Require(!await db.Observed.IsDeletedNameAsync(pair.Id, PathNames.Key(nested), default), "The outer range claimed the inner deletion");
        await db.Pairs.BeginFirstSyncAsync(pair.Id, PathNames.Key("Top/nested"), default);
        var inner = await Repair.RunAsync(pair, volume, db.Observed, reader, true, "Top/nested", log, default);
        Check.Require(inner.RemoteComplete && await db.Observed.IsDeletedNameAsync(pair.Id, PathNames.Key(nested), default), "The inner range lost its deletion");
    }

    private static Task IncompleteDirectListing(string fault) =>
        WithListing(async (pair, cloud, db, log, volume) =>
    {
        var original = cloud.User.Create("/Parent/Top/file", [1]); cloud.User.CreateFolder("/Parent/Top/left");
        List<RemotePage> pages = [new([new("/Parent/Top/file", original)], "more", true)];
        if (fault != "missing end")
        {
            RemoteSeen invalid = fault == "deleted" ? new("/Parent/Top/gone", null) : new("/Parent/Top/other/file", original);
            pages.Add(new([invalid], "end", false));
        }
        var reader = new PairLoopChecks.Reader(cloud) { Children = (_, _, _) => pages.ToAsyncEnumerable() };
        var result = await Repair.RunAsync(pair, volume, db.Observed, reader, false, "Top", log, default);
        Check.Require(!result.RemoteComplete && result.Dirtied == 0 && reader.Calls[nameof(reader.ChildrenAsync)] == 1 && reader.Calls[nameof(reader.ListAsync)] == 0 &&
            db.Pairs.Find(pair.Id, PathNames.Key("Top/file")) == null, $"The direct list certified absence after {fault}");
    });

    private static Task InterruptedChildListing(string fault) =>
        WithListing(async (pair, cloud, db, log, volume) =>
    {
        var saved = cloud.User.Create("/Parent/Top/Keep/file", [1]);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new("Top/Keep/file", saved)], null, default);
        cloud.User.Edit("/Parent/Top/Keep/file", [2]);
        using var stop = new CancellationTokenSource();
        async IAsyncEnumerable<RemotePage> Interrupted(string path, bool deleted, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            if (fault == "vanished") cloud.User.Delete(path);
            await foreach (var page in cloud.ListAsync(path, deleted, ct))
            {
                yield return page with { HasMore = true };
                if (fault == "stop") stop.Cancel();
                if (fault == "full") throw new InsufficientSpaceException(new System.ComponentModel.Win32Exception(112));
            }
        }
        var reader = new PairLoopChecks.Reader(cloud) { Listing = Interrupted };
        try
        {
            var scan = await Repair.RunAsync(pair, volume, db.Observed, reader, false, "Top", log, stop.Token);
            Check.Require(fault is not ("stop" or "full") && !scan.RemoteComplete && scan.Dirtied == 0, $"The child completed after {fault}");
        }
        catch (OperationCanceledException) when (fault == "stop" && stop.IsCancellationRequested) { }
        catch (InsufficientSpaceException) when (fault == "full") { }
        Check.Require(reader.Calls[nameof(reader.ChildrenAsync)] == 1 && reader.Calls[nameof(reader.ListAsync)] == 1 &&
            db.Pairs.Find(pair.Id, PathNames.Key("Top")) == null && db.Pairs.Find(pair.Id, PathNames.Key("Top/Keep/file"))?.Remote == saved,
            $"The partial child changed an earlier observation after {fault}");
    });

    private static Task ChangeBetweenListings(bool fallback) =>
        WithListing(async (pair, cloud, db, log, volume) =>
    {
        const string top = "/Parent/Top", child = top + "/Keep", old = child + "/file", moved = top + "/moved";
        var file = cloud.User.Create(old, [1]); cloud.User.CreateFolder(top + "/left");
        if (fallback) { cloud.User.CreateFolder(top + "/Other"); cloud.User.Create(moved, [2]); }
        var saved = cloud.HeadCursor(pair.RemoteRoot);
        await db.Observed.ApplyRemoteAsync(pair.Id, [], saved, default);
        var reader = new PairLoopChecks.Reader(cloud) { Listing = (path, deleted, ct) => {
            if (fallback) cloud.User.Delete(moved); else cloud.User.Move(old, moved);
            return cloud.ListAsync(path, deleted, ct); } };
        var scan = await Repair.RunAsync(pair, volume, db.Observed, reader, false, "Top", log, default);
        Check.Require(scan.RemoteComplete && reader.Calls[nameof(reader.ChildrenAsync)] == 1 && reader.Calls[nameof(reader.ListAsync)] == 1 &&
            await db.Observed.RemoteCursorAsync(pair.Id, default) == saved, "The scan advanced the pair past a change between listings");
        using var stop = new CancellationTokenSource(Check.HangLimit);
        var feed = new RemoteFeed.RemoteFeed(pair, reader, db.Observed, new(1));
        try { await feed.RunAsync(saved, () => { if (feed.CaughtUp) stop.Cancel(); }, stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        var now = (await cloud.ReadOneAsync(moved, default)).Facts;
        Check.Require(fallback ? now == null : now!.Rev != file.Rev && now == file with { Rev = now.Rev }, "The move gave no new revision, or changed more than that");
        Check.Require(await db.Observed.RemoteCursorAsync(pair.Id, default) == cloud.HeadCursor(pair.RemoteRoot) &&
            db.Pairs.Find(pair.Id, PathNames.Key("Top/moved"))?.Remote == now &&
            db.Pairs.Find(pair.Id, PathNames.Key("Top/Keep/file"))?.Remote == (fallback ? file : null),
            "The feed missed a move out of the selected child or a deletion before fallback");
    });

    private static async Task DriveScan(string change)
    {
        using var pc = new Convergence.PcUser();
        var (local, _) = await Bound(pc);
        var scoped = change is "direct" or "rejoin" or "no position" or "one file" or "file gone";
        var pair = Drive.Pair() with { LocalRoot = local.LocalRoot,
            Roots = local.Roots! with { RemoteRootId = "parent", RemoteNamespaceId = Drive.Account },
            Rules = new([new(scoped ? "Top/left" : "A/K")], []) };
        await using var db = await Stored(pc, pair);
        var log = new Log();
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        Directory.CreateDirectory(pc.At("pair/Top/device"));
        var path = change switch { "seen then gone" => "B/x", "left out" => "A/K", "rejoin" => "Top/Keep/x",
            "one file" or "file gone" => "Top", "save" => "A/old", _ => scoped ? "Top/x" : "A/x" };
        var old = new RemoteFacts(change == "left out", Drive.Account + ":x", "old", null, 0, 0);
        var saved = change == "no position" ? null : "saved";
        await db.Observed.ApplyRemoteAsync(pair.Id, [new(path, old)], saved, default);
        var folders = new List<string>();
        var checks = new List<string>();
        var quiet = change == "save";
        using var http = new HttpClient(new ReplyWire(Reply));
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            switch (uri.Segments.Last())
            {
                case "root": return await Json(Dropbox.DriveApiChecks.Root);
                case "startPageToken": return await Json("""{"startPageToken":"walk"}""");
                case "changes":
                    checks.Add(Dropbox.SignInChecks.Query(uri)["pageToken"]);
                    if (change == "seen then gone") return await Json("""{"changes":[{"fileId":"x","removed":true}],"newStartPageToken":"end"}""");
                    return await Json(quiet ? Drive.Quiet : """{"changes":[{"fileId":"x"}],"newStartPageToken":"end"}""");
            }
            var parent = Dropbox.SignInChecks.Query(uri)["q"].Split('\'')[1];
            folders.Add(parent);
            if (change == "save" && parent == "A") await db.Pairs.SetRulesAsync(pair.Id, r => r with { Exclusions = [new("A")] }, ct);
            return await Json(Page(parent switch {
                "parent" when change == "one file" => [Item("x", "Top")],
                "parent" when change == "file gone" => [],
                "parent" when scoped => [Item("Top", "Top", Folder)],
                "parent" => [Item("A", "A", Folder), Item("B", "B", Folder)],
                "Top" when change == "rejoin" => [Item("Keep", "Keep", Folder, "Top")],
                "B" when change == "seen then gone" && !quiet => [Item("x", "x", parent: "B")],
                "B" when change == "moved" && quiet => [Item("x", "x", parent: "B")], _ => [] }));
        }
        var reader = new DriveApi(http).Bind(Drive.Account, Drive.Access, Drive.Settings, Drive.Pending, Drive.Empty)(pair).Reader;
        Task<RepairResult> Scan() => Repair.RunAsync(pair, volume, db.Observed, reader, false, scoped ? "Top" : null, log, default);
        ItemRow? Find(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name));
        if (quiet)
        {
            var result = await Scan();
            Check.Require(result.RemoteComplete && result.RemoteStart == "walk" && Find(path)?.Remote == old && checks.SequenceEqual(["walk"]) &&
                db.Pairs.Find(pair.Id)!.Rules.Exclusions.Single().Path == "A", "Save during listing was lost or counted as a Drive change");
            return;
        }
        try { await Scan(); throw new InvalidOperationException("Merged an unproved listing"); }
        catch (InventoryIncompleteException e) when (e.Message == (saved == null ? Text.Get(TextKey.FolderListIncomplete) : Drive.Changed)) { }
        Check.Require(checks.SequenceEqual(saved == null ? [] : new[] { scoped ? saved : "walk" }) &&
            Find(path)?.Remote == old && Find("Top/device") == null && Find("B") == null &&
            await db.Observed.RemoteCursorAsync(pair.Id, default) == saved && db.Pairs.Find(pair.Id)!.Rules.Exclusions.SequenceEqual(pair.Rules.Exclusions),
            "The discarded scan changed a side, rule or cursor");
        Check.Require(change switch { "rejoin" => folders.Contains("Top") && folders.Last() == "Keep",
            "one file" or "file gone" => folders.SequenceEqual(["parent"]), _ => scoped ? folders.Last() == "Top" : folders.SequenceEqual(["parent", "B", "A"]) }, "Wrong scan route");
        if (change != "moved") return;
        quiet = true;
        var fresh = await Scan();
        Check.Require(fresh.RemoteComplete && fresh.RemoteStart == "walk" && Find("B/x")?.Remote?.Id == old.Id && Find(path)?.Remote == null &&
            checks.SequenceEqual(["walk", "walk"]), "A fresh walk did not find the moved file or returned the end position");
    }

    // The reader was made while "item" was ignored. The scan goes by the rules it was opened with, although another edit comes and goes while it lists.
    private static async Task IgnoredInDrive(string change)
    {
        using var pc = new Convergence.PcUser();
        var (local, _) = await Bound(pc);
        IgnoreRule[] ignores = [new(IgnoreRule.KindName.FileName, "item")];
        var pair = Drive.Pair() with { LocalRoot = local.LocalRoot,
            Roots = local.Roots! with { RemoteRootId = "parent", RemoteNamespaceId = Drive.Account },
            Rules = new(change == "renamed" ? [new("left")] : [], change == "twins" ? ignores : []) };
        await using var db = await Stored(pc, pair);
        var log = new Log();
        await using var volume = new VolumeFeed(pair.LocalRoot, db.Observed, log);
        ItemRow? Find(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name));
        var old = new RemoteFacts(false, Drive.Account + ":one", "old", null, 4, 0);
        if (change == "renamed") await db.Observed.ApplyRemoteAsync(pair.Id, [new("left", old)], "saved", default);
        if (change == "removed")
        {
            var path = Path.Combine(pair.LocalRoot, "item");
            File.WriteAllText(path, "data");
            var file = LocalStat.Read(path)!;
            await db.Observed.ApplyLocalAsync(pair.Id, [new("item", file)], null, default);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new("item", old)], "saved", default);
            await db.Base.RecordAsync(pair.Id, [new(Find("item")!, RecordKind.Synced, file, old, null, null, 0)], default);
        }
        using var http = new HttpClient(new ReplyWire(Reply));
        async Task<HttpResponseMessage> Reply(HttpRequestMessage request, CancellationToken ct)
        {
            switch (request.RequestUri!.Segments.Last())
            {
                case "root":
                    if (change != "twins") await db.Pairs.SetRulesAsync(pair.Id, r => r with { Ignores = ignores }, ct);
                    return await Json(Dropbox.DriveApiChecks.Root);
                case "startPageToken": return await Json("""{"startPageToken":"walk"}""");
                case "changes":
                    if (change != "twins") await db.Pairs.SetRulesAsync(pair.Id, r => r with { Ignores = [] }, ct);
                    return await Json(Drive.Quiet);
                default: return await Json(Page(change == "twins" ? [Item("one", "item"), Item("two", "item")] : [Item("one", "item")]));
            }
        }
        var reader = new DriveApi(http).Bind(Drive.Account, Drive.Access, Drive.Settings, Drive.Pending, Drive.Empty)(pair with { Rules = pair.Rules with { Ignores = ignores } }).Reader;
        var scan = await Repair.RunAsync(pair, volume, db.Observed, reader, false, null, log, default);
        Check.Require(scan is { LocalComplete: true, RemoteComplete: true }, "The scan did not end");
        if (change == "twins") Check.Require(Find("item") == null && new[] { "one", "two" }.All(id => Find(RelativePaths.RefusedSpelling("item", id)) == null), "Two ignored files of one name got rows");
        else Check.Require(Find("item")?.Remote?.Id == old.Id, "A file that Drive listed counted as gone");
        if (change == "renamed") Check.Require(db.Pairs.Find(pair.Id)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual(["item"]), "A left-out file was not followed to its new name");
    }

    public static async Task Run()
    {
        await Check.All([new(nameof(TickedFolderListing), TickedFolderListing),
            ..from change in new[] { "seen then gone", "moved", "left out", "direct", "rejoin", "one file", "file gone", "no position", "save" }
              select new Check("Drive: " + change, () => DriveScan(change)),
            ..from change in new[] { "removed", "renamed", "twins" } select new Check("Ignored in Drive: " + change, () => IgnoredInDrive(change)),
            new(nameof(RangeHistoryListing), RangeHistoryListing),
            ..from moved in new[] { false, true } from cancelled in new[] { false, true }
              select new Check($"Kept stop: account moved {moved}, pair stopped {cancelled}", () => KeptStop(moved, cancelled)),
            new("Move between listings", () => ChangeBetweenListings(false)), new("Delete before fallback", () => ChangeBetweenListings(true)),
            new("Respelled folder", () => UnaddressableFolderListing(RelativePaths.StoredPath(@"bad\name"), false)),
            new("Stage folder", () => UnaddressableFolderListing(Path.GetFileName(StageNames.ForExport("folder")), false)),
            new("Unread file", () => FileListing("unread", -1, true)),
            new("Respelled file", () => FileListing(RelativePaths.StoredPath(@"bad\name"), 1, true)),
            new("Export-only file", () => FileListing("export", RemoteFacts.NonDownloadable, false)),
            new("Stage file", () => FileListing(Path.GetFileName(StageNames.ForExport("file")), 1, false)),
            new("Unread folder", () => UnaddressableFolderListing("closed", true)),
            ..from fault in new[] { "missing end", "vanished", "stop", "full" } select new Check($"Child listing: {fault}", () => InterruptedChildListing(fault)),
            ..from fault in new[] { "missing end", "deleted", "grandchild" } select new Check($"Direct listing: {fault}", () => IncompleteDirectListing(fault))]);
        await CauseBeforeStart();
        await NamedRoots();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var root = dir.CreateSubdirectory("pc").FullName;
            var account = new FakeDropbox(TimeProvider.System);
            var pair = await Bound(root, account); pair = pair with { Rules = new([], IgnoreRule.Defaults) }; var log = new Log();
            await using var db = await Db.OpenAsync(Path.Combine(dir.FullName, "fixture.db"), default);
            await db.Pairs.AddAsync(pair, default);
            await using var volume = new VolumeFeed(Path.GetPathRoot(root)!, db.Observed, log, SettingsParser.Load() with { StoreBatchRows = 1 });
            var scope = new PathScope(pair, new DriveInfo(Path.GetPathRoot(root)!).DriveType);
            account.User.CreateFolder("/Parent/listed"); Directory.CreateDirectory(Path.Combine(root, "walked"));
            var saved = new RemoteFacts(true, "id:absent", null, null, 0, 0);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new("missing", saved)], null, default);
            await FullStage(pair, volume, db, account, log);
            await FullStageJoinsSibling(pair, scope, volume, account, log);
            account.Faults.Add(new(nameof(account.ListAsync), 0, 1, FaultKind.ListingFailed));
            var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var listing = new Log(line => { if (line.StartsWith("Failed\t", StringComparison.Ordinal)) failures.Enqueue(line); });
            var r = await Repair.RunAsync(pair, volume, db.Observed, account, false, null, listing, default);
            Check.Require(failures.SequenceEqual([LogLine.Of("Failed", "ReadDropboxFailed", "", "InventoryIncompleteException: Listing interrupted", "")]), "Missing listing error");
            Check.Require(r.LocalComplete && !r.RemoteComplete, "Incomplete list was treated as complete or discarded a complete walk");
            var due = DueBatch.Read(db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch;
            Check.Require(due.Rows.Any(x => x.Path == "missing" && x.Remote == saved) && due.Rows.Any(x => x.Path == "walked" && x.Local?.IsFolder == true), "Partial Repair lost known facts");
            r = await Repair.RunAsync(pair, volume, db.Observed, account, false, null, log, default);
            Check.Require(r.LocalComplete && r.RemoteComplete && await db.Observed.LocalCursorAsync(pair.Id, default) == null && await db.Observed.RemoteCursorAsync(pair.Id, default) == null, "Repair wrote a feed cursor");
            var again = await Repair.RunAsync(pair, volume, db.Observed, account, false, null, log, default);
            Check.Require(again.Dirtied == 0, "Unchanged Repair dirtied rows");
            var docs = Directory.CreateDirectory(Path.Combine(root, "Docs"));
            File.WriteAllText(Path.Combine(docs.FullName, "Report.txt"), "fixture");
            List<int> batchSizes = [];
            await foreach (var batch in volume.WalkAsync(pair,scope,null,default))
                batchSizes.Add(batch.Seen.Count + batch.Unread.Count);
            Check.Require(batchSizes.Count >= 2 && batchSizes.All(n => n == 1),
                "Observation must use the batch size supplied to the volume");
            const string rel = "Docs/Report.txt";
            var ranged = await Repair.RunAsync(pair, volume, db.Observed, account, false, rel, log, default);
            var row = DueBatch.Read(db, pair.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Single(x => x.Key == PathNames.Key(rel));
            Check.Require(ranged.LocalComplete && row.Path == rel && row.LocalName == "Report.txt", "Range Repair recorded the key instead of the on-disk path");
            var excludedLeaf = new PathScope(pair with { Rules = new([new(rel)],[]) }, DriveType.Fixed);
            var original = Path.Combine(root,rel);
            var replaced = false;
            var observed = volume.ReadRangeRoot(pair, rel, false, excludedLeaf, (_,_,_) =>
            {
                File.Move(original,original + ".old");
                File.WriteAllText(original,"replacement");
                replaced = true;
            });
            Check.Require(replaced && observed?.Facts is { Size: < 0 },
                "A range read must report an unread item rather than certify a replacement as the listed file");
            await UnplacedArrival(pair,db,scope,log);
            await DeniedLink(pair,db,scope,log);
            await PendingLink(pair,db,scope,log);
            var deniedFolder=Directory.CreateDirectory(Path.Combine(root,"denied-list"));
            var originalAcl=TestDoubles.AclFixture.Deny(deniedFolder.FullName,(uint)System.Security.AccessControl.FileSystemRights.ListDirectory);
            try
            {
                Check.Require(LocalStat.Read(deniedFolder.FullName) is { IsFolder:true, Size:0 },"Fixture must allow metadata-only opens");
                Check.Require(volume.ReadRangeRoot(pair,deniedFolder.Name,false,scope,null)?.Facts is { IsFolder:true, Size:<0 },
                    "Range observation cannot certify a directory the listed-child open refuses");
                Check.Require(volume.ReadRangeRoot(pair,deniedFolder.Name,false,scope,null)!.Facts!.FileId == LocalStat.Read(deniedFolder.FullName)!.FileId,
                    "The refused top of a scanned range lost its file number");
            }
            finally { TestDoubles.AclFixture.Restore(deniedFolder.FullName,originalAcl); }
            await LostBinding();
            await IgnoredFailure(pair, db, volume, account, log);
            foreach (var side in new[] { Side.Local, Side.Remote }) await CarriedChild(pair, db, scope, account, log, side);
            await FailedWalkEndsRepair(pair, db, account);
            await RejectedRefreshStopsPair(pair, db, volume, log);
        }
        finally { dir.Delete(true); }
    }

    // Each Repair start is preceded by one cause line for the same range, written by the run that consumes the cause.
    private static async Task CauseBeforeStart()
    {
        using var pc = new Convergence.PcUser(); var (pair, cloud) = await Bound(pc);
        await using var db = await Db.OpenAsync(pc.At("fixture.db"), default); await db.Pairs.AddAsync(pair, default);
        var order = new System.Collections.Concurrent.ConcurrentQueue<string[]>();
        var log = new Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Stage", nameof(PairLoop.RequestRepair) or nameof(TextKey.StageRepair), ..] fields) order.Enqueue(fields); });
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        using var stop = new CancellationTokenSource();
        var (loop, work, until) = Start(pair, db, volume, cloud, log, TimeProvider.System, stop.Token);
        try { await Check.Within("the first Repair ended", ct => until(() => { ct.ThrowIfCancellationRequested(); return loop.Status.LastRepairEnd != null; })); }
        finally { await Stopped(work, stop); }
        var lines = order.ToArray(); var starts = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i] is not [_, nameof(TextKey.StageRepair), var range, _, LogLine.InProgressOutcome]) continue;
            starts++;
            Check.Require(i > 0 && lines[i - 1] is [_, nameof(PairLoop.RequestRepair), var caused, _, _] && caused == range && (i < 2 || lines[i - 2][1] != nameof(PairLoop.RequestRepair)),
                "A Repair started without exactly one cause line for its range just before it");
        }
        // A fresh pair has no saved PC position: that is why its first Repair runs.
        Check.Require(starts != 0 && lines[0] is [_, nameof(PairLoop.RequestRepair), "", var cause, LogLine.Automatic] &&
            cause == Text.Get(TextKey.RepairCauseDetail, (TextArg.Reason, nameof(IObservedStore.LocalCursorAsync)), (TextArg.Value, "")),
            "The first Repair of a fresh pair did not log its missing PC position as its cause");
    }

    private sealed class ArrivalPage(JournalPosition start, JournalPosition head, params UsnRecord[] records) : IVolumeJournal
    {
        public (ulong,JournalPosition) Retained(string root) => (start.NextUsn,head);
        public async Task<NtfsUsnPage> ReadAsync(string root,JournalPosition from,JournalPosition? end,int bytes,CancellationToken ct)
        {
            if (from==start) return new(NtfsUsnPageStatus.Complete,head.NextUsn,null,records);
            await Task.Delay(Timeout.Infinite,ct);
            throw new InvalidOperationException();
        }
    }

    private static async Task UnplacedArrival(PairDef pair,Db db,PathScope scope,ILog log)
    {
        var file=Path.Combine(pair.LocalRoot,"vanished"); File.WriteAllText(file,"fixture");
        var id=unchecked((ulong)LocalStat.Read(file)!.FileId); File.Delete(file);
        var parent=DriveIdentity.Read(pair.LocalRoot).Identity.FileId;
        JournalPosition start=new(1,1),head=start with {NextUsn=2};
        const string sibling="placed-sibling";
        var siblingPath=Path.Combine(pair.LocalRoot,sibling); File.WriteAllText(siblingPath,"fixture");
        var siblingId=unchecked((ulong)LocalStat.Read(siblingPath)!.FileId);
        head=head with {NextUsn=head.NextUsn+1};
        var journal=new ArrivalPage(start,head,new(siblingId,parent,start.NextUsn,0x80000100,0,sibling),
            new(id,parent,start.NextUsn+1,0x80000100,0,null)); // USN_REASON_FILE_CREATE | USN_REASON_CLOSE
        await ReadPage(pair,db,scope,log,journal,start,head,async (volume,repair,ct) => {
            // An arrival whose file id no longer exists was deleted before it was read: nothing to sync, no Repair.
            var placed=await db.Observed.PathsByLocalIdAsync(pair.Id,[unchecked((long)siblingId)],ct);
            Check.Require(placed.Contains(unchecked((long)siblingId)) && volume.CaughtUp(pair.Id,head) && repair()==null,
                "An arrival deleted before it was read must be acknowledged with its page, without Repair");
        });
    }

    // Attaches the pair to a volume that reads only this journal page, waits until the page is consumed, then checks the result.
    private static async Task ReadPage(PairDef pair,Db db,PathScope scope,ILog log,IVolumeJournal journal,JournalPosition start,JournalPosition head,
        Func<VolumeFeed,Func<(string Cause,int? Native)?>,CancellationToken,Task> check)
    {
        await using var volume=new VolumeFeed(pair.LocalRoot,db.Observed,log,journal);
        using var stop=new CancellationTokenSource(); (string,int?)? repair=null;
        await volume.AttachAsync(pair,()=>scope,start,()=>{},(cause,native)=>repair=(cause,native),stop.Token);
        var reached=volume.ReachedAsync(pair.Id,head); var pump=volume.RunAsync(stop.Token);
        try { await Host.HostWaits.Comes("the journal page was read",reached,pump); await check(volume,()=>repair,stop.Token); }
        finally { await Stopped(pump,stop); }
    }

    private static async Task DeniedLink(PairDef pair,Db db,PathScope scope,ILog log)
    {
        var outside=Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(pair.LocalRoot)!,"outside"));
        var outsideId=DriveIdentity.Read(outside.FullName).Identity.FileId;
        var rootId=DriveIdentity.Read(pair.LocalRoot).Identity.FileId;
        foreach (bool related in new[]{false,true})
        {
            var leaf=Path.Combine(related ? pair.LocalRoot : outside.FullName,"denied-link");
            File.WriteAllText(leaf,"fixture"); var id=unchecked((ulong)LocalStat.Read(leaf)!.FileId);
            var expected=DriveIdentity.Read(pair.LocalRoot).Identity;
            var acl=TestDoubles.AclFixture.Deny(leaf,TestDoubles.AclFixture.MetadataAccess);
            try
            {
                try { IdentityPaths.NamesById(pair.LocalRoot,expected,id,true,default); throw new InvalidDataException("Identity lookup was not denied"); }
                catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode==5) { }
                JournalPosition start=new(1,1),head=start with {NextUsn=2};
                var page=new ArrivalPage(start,head,new UsnRecord(id,related ? rootId : outsideId,start.NextUsn,0x10000,0,"denied-link")); // USN_REASON_HARD_LINK_CHANGE
                await ReadPage(pair,db,scope,log,page,start,head,(volume,repair,_) => {
                    // A denied lookup is one unread item, like a locked file: the page is consumed and no Repair is requested.
                    using var read=db.Connect(); var local=read.Find(pair.Id,PathNames.Key("denied-link"))?.Local;
                    Check.Require(volume.CaughtUp(pair.Id,head) && repair()==null && (related ? local is { Size:<0 } : local==null),
                        "A denied identity lookup must mark its item unread without Repair");
                    return Task.CompletedTask;
                });
            }
            finally { TestDoubles.AclFixture.Restore(leaf,acl); }
            if (!related) continue;
            // The file's next change reads it again and records its facts, which ends its unread notice.
            JournalPosition next=new(1,2),after=next with {NextUsn=3};
            var change=new ArrivalPage(next,after,new UsnRecord(id,rootId,next.NextUsn,0x80000002,0,"denied-link")); // USN_REASON_DATA_EXTEND | USN_REASON_CLOSE
            await ReadPage(pair,db,scope,log,change,next,after,(volume,repair,_) => {
                using var read=db.Connect();
                Check.Require(repair()==null && read.Find(pair.Id,PathNames.Key("denied-link"))?.Local is { Size:7 },
                    "The next change of an unread item must record it as readable");
                return Task.CompletedTask;
            });
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,int kind,ref byte deleteFile,int length);

    // A hard-link name pending delete under the legacy semantics stays listed while the link count already drops it, so the
    // by-ID name lookup reports the file changed underneath. That is one file's failure: its places are unread, the rest of the
    // page still advances, and a later placeable record for the same file reads it again.
    private static async Task PendingLink(PairDef pair,Db db,PathScope scope,ILog log)
    {
        var file=Path.Combine(pair.LocalRoot,"pending-link"); var alias=Path.Combine(pair.LocalRoot,"pending-alias"); var other=Path.Combine(pair.LocalRoot,"pending-other");
        const string sibling="pending-sibling"; var siblingPath=Path.Combine(pair.LocalRoot,sibling);
        File.WriteAllText(file,"fixture"); File.WriteAllText(siblingPath,"fixture"); Tests.LocalFeed.IdentityPathsChecks.Link(alias,file); Tests.LocalFeed.IdentityPathsChecks.Link(other,file);
        var facts=LocalStat.Read(file)!; var id=unchecked((ulong)facts.FileId); var siblingId=unchecked((ulong)LocalStat.Read(siblingPath)!.FileId);
        var rootId=DriveIdentity.Read(pair.LocalRoot).Identity.FileId;
        await db.Observed.ApplyLocalAsync(pair.Id,[new("pending-link",facts),new("pending-other",facts)],null,default); // Two synced names bound to the file id.
        using (var pending=File.OpenHandle(alias,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete,FileOptions.DeleteOnClose))
        {
            byte delete=1;
            if (!SetFileInformationByHandle(pending,4,ref delete,1)) throw new System.ComponentModel.Win32Exception(); // FileDispositionInfo
            try { IdentityPaths.NamesById(pair.LocalRoot,DriveIdentity.Read(pair.LocalRoot).Identity,id,true,default); throw new InvalidDataException("Pending link did not change the name lookup"); }
            catch (ChangedUnderneathException) { }
            JournalPosition start=new(1,1),head=start with {NextUsn=3};
            // USN_REASON_HARD_LINK_CHANGE for the file, then an unrelated arrival (USN_REASON_FILE_CREATE) on the same page.
            var page=new ArrivalPage(start,head,new UsnRecord(id,rootId,start.NextUsn,0x10000,0,"pending-alias"),new UsnRecord(siblingId,rootId,start.NextUsn+1,0x80000100,0,sibling)); // USN_REASON_FILE_CREATE | USN_REASON_CLOSE
            await ReadPage(pair,db,scope,log,page,start,head,(volume,repair,_) => {
                using var read=db.Connect();
                Check.Require(volume.CaughtUp(pair.Id,head) && repair()==null && read.Find(pair.Id,PathNames.Key("pending-link"))?.Local is { Size:<0 } &&
                    read.Find(pair.Id,PathNames.Key(sibling))?.Local is { Size:7 }, "A changed hard-link lookup must mark its file unread and still advance the page, without Repair");
                return Task.CompletedTask;
            });
            JournalPosition next=new(1,3),after=next with {NextUsn=5};
            // The same failed lookup, then an ordinary named write (USN_REASON_DATA_EXTEND) of the same file later on the page.
            var later=new ArrivalPage(next,after,new UsnRecord(id,rootId,next.NextUsn,0x10000,0,"pending-link"),new UsnRecord(id,rootId,next.NextUsn+1,0x80000002,0,"pending-link")); // USN_REASON_DATA_EXTEND | USN_REASON_CLOSE
            await ReadPage(pair,db,scope,log,later,next,after,(volume,repair,_) => {
                using var read=db.Connect();
                Check.Require(volume.CaughtUp(pair.Id,after) && repair()==null && read.Find(pair.Id,PathNames.Key("pending-link"))?.Local is { Size:7 },
                    "A later placeable change on the same page must read the file again and clear its unread mark");
                Check.Require(read.Find(pair.Id,PathNames.Key("pending-other"))?.Local is { Size:7 },
                    "The next change through one name must also read the file's other known name after a failed lookup");
                return Task.CompletedTask;
            });
        }
    }

    public class PreparedStore : System.Reflection.DispatchProxy
    {
        internal IRepairSession Session = null!;
        protected override object Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method?.Name == nameof(IObservedStore.OpenRepairAsync) ? Task.FromResult(Session) : throw new NotSupportedException();
    }

    private static async Task FullStage(PairDef pair, VolumeFeed volume, Db db, FakeDropbox cloud, ILog log)
    {
        foreach (var table in new[] { "seen_local", "seen_remote" })
        {
            using var c = db.Connect();
            var store = System.Reflection.DispatchProxy.Create<IObservedStore, PreparedStore>();
            ((PreparedStore)(object)store).Session = ((ObservedStore)db.Observed).OpenRepair(c, pair.Id, false, null);
            using (var cmd = c.Connection.CreateCommand())
            {
                // Cap only this TEMP database at its current size; the next observed row needs an overflow page.
                cmd.CommandText = "PRAGMA temp.page_size";
                var pageBytes = (long)cmd.ExecuteScalar()!;
                cmd.CommandText = $"CREATE TEMP TABLE fill(data); CREATE TEMP TRIGGER fill_stage BEFORE INSERT ON {table} BEGIN INSERT INTO fill VALUES(zeroblob({pageBytes})); END; PRAGMA temp.max_page_count=1";
                cmd.ExecuteNonQuery();
            }
            try { await Repair.RunAsync(pair, volume, store, cloud, false, null, log, default); throw new InvalidDataException("Full stage returned a partial Repair"); }
            catch (InsufficientSpaceException e) when (e.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: SQLitePCL.raw.SQLITE_FULL }) { }
        }
    }

    private sealed class BlockedStage(Side full, PathScope scope) : IRepairSession
    {
        public PathScope Scope => scope;
        private readonly TaskCompletionSource siblingEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private bool siblingExited;

        private async Task Stage(Side side, CancellationToken ct)
        {
            if (side == full) {
                await siblingEntered.Task.WaitAsync(ct);
                throw new InsufficientSpaceException(new System.ComponentModel.Win32Exception(112));
            }
            using var registration = ct.Register(() => Cancelled.TrySetResult());
            siblingEntered.TrySetResult();
            await Release.Task; // Cancellation starts cleanup; the scan has not returned yet.
            siblingExited = true;
            ct.ThrowIfCancellationRequested();
        }
        public Task AddLocalAsync(IReadOnlyList<LocalSeen> rows, CancellationToken ct) => Stage(Side.Local, ct);
        public Task AddRemoteAsync(IReadOnlyList<RemoteSeen> rows, CancellationToken ct) => Stage(Side.Remote, ct);
        public Task AddDeletedNamesAsync(IReadOnlyList<string> keys, CancellationToken ct) => throw new NotSupportedException();
        public Task<int> MergeAsync(bool local, bool remote, CancellationToken ct, JournalPosition? start = null) => throw new InvalidDataException("Full stage reached merge");
        public ValueTask DisposeAsync() {
            Check.Require(siblingExited, "Repair disposed staging before the sibling exited");
            return ValueTask.CompletedTask;
        }
    }

    private static async Task FullStageJoinsSibling(PairDef pair, PathScope scope, VolumeFeed volume, FakeDropbox cloud, ILog log)
    {
        foreach (var side in new[] { Side.Local, Side.Remote }) {
            var activity=PairActivitySlot.Current.Value=new(); var stage = new BlockedStage(side, scope);
            var store = System.Reflection.DispatchProxy.Create<IObservedStore, PreparedStore>();
            ((PreparedStore)(object)store).Session = stage;
            using var stop = new CancellationTokenSource();
            var run = Repair.RunAsync(pair, volume, store, cloud, false, null, log, stop.Token); // The failing scan, not the caller, must cancel the sibling.
            try {
                await Host.HostWaits.Comes("the failed scan cancelled its sibling", stage.Cancelled.Task, run);
                lock(activity) Check.Require(activity.RepairFolder==pair.LocalRoot && (side==Side.Local?activity.RemoteReadToken:activity.LocalReadToken)>0,"Remaining reader lost its scan flag");
                Check.Require(!run.IsCompleted, "Repair returned after a failed scan while its sibling was still held");
                stage.Release.TrySetResult();
                try { await Host.HostWaits.Comes("the Repair ended after its sibling", run); throw new InvalidDataException("Staging failure was lost"); }
                catch (InsufficientSpaceException) { }
                lock(activity) Check.Require(activity.LocalReadToken==0 && activity.RemoteReadToken==0 && activity.RepairFolder==null,"Repair leaked scan facts after failure");
            } finally {
                // After a failure above, the Repair may still wait for a sibling that never started. That failure is the one to report, not how the Repair ends.
                stage.Release.TrySetResult(); stop.Cancel();
                await Check.Within("the stopped Repair ended", ct => Task.WhenAny(run).WaitAsync(ct));
            }
        }
    }

    internal static async Task LostBinding()
    {
        var clock = new FakeTimeProvider();
        using var pc = new Convergence.PcUser(clock);
        var (pair, account) = await Bound(pc, clock);
        pair = pair with { Id = ResourceNames.NewId() };
        await using var db = await Stored(pc, pair, clock);
        var log = new Log();
        var lost = false;
        await using var volume = new PairLoopChecks.JournalFree(new VolumeFeed(pair.LocalRoot, db.Observed, log), db.Observed, range => {
            if (range != null) return;
            Check.Require(CloudFiles.Binding(pair.LocalRoot, pair.Id) == true, "The walk had no registration to lose");
            CloudFiles.Unregister(pair.Id);
            lost = true;
        }) { Walks = 1, WalksEveryStart = false };
        const string name = "gone";
        var previous = new LocalFacts(false, 1, 1, DateTime.UnixEpoch.Ticks, FileAttributes.Offline);
        await db.Observed.ApplyLocalAsync(pair.Id, [new(name, previous)], volume.Head(), default);
        var walk = await Repair.RunAsync(pair, volume, db.Observed, account, false, name, log, default, stillLinked: () => false);
        Check.Require(!walk.LocalComplete && walk.RemoteComplete && await db.Observed.LocalAsync(pair.Id, name, default) == previous,
            "A ranged walk admitted an absence after the registration disappeared");

        // The missing Dropbox cursor starts a whole scan. Lose the registration after the last local batch, before merge.
        using var stop = new CancellationTokenSource();
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((account, account)), SettingsParser.Load(), log, clock,
            () => { if (lost) stop.Cancel(); return (true, CloudFiles.Binding(pair.LocalRoot, pair.Id)); }, (_, _) => Task.CompletedTask);
        CloudFiles.Register(pair);
        var run = loop.RunAsync(stop.Token);
        try
        {
            await Until("the lost registration ended the scan", Task.CompletedTask, run, stop.Token,
                () => loop.Activity?.Kind == PairActivityKind.WaitForRetry || loop.Status.LastRepairEnd != null);
            var reason = Text.Get(TextKey.ReadLocalFailed, (TextArg.Path, pair.LocalRoot), (TextArg.Message, "")).TrimEnd();
            Check.Require(lost && loop.Status.LastRepairEnd == null && loop.Activity?.WaitReason == reason &&
                await db.Observed.LocalAsync(pair.Id, name, default) == previous, "The lost registration did not hold back the whole walk");
            await Until("the session scheduled its retry", Task.CompletedTask, run, default, clock.AdvanceToNextTimer);
            await Host.HostWaits.Until("the session retried the binding", () => stop.IsCancellationRequested);
        }
        finally
        {
            try { await Stopped(run, stop); }
            finally { if (!lost) CloudFiles.Unregister(pair.Id); }
        }
    }

    // Pre-upgrade observations exist even though today's intake would ignore the file.
    private static void SeedLock(Db db, PairDef pair, string path, int size = 1)
    {
        using var c = db.Connect(); using var cmd = c.Connection.CreateCommand();
        cmd.CommandText = "INSERT INTO item(pair_id,key,path,local_exists,local_file_id,local_size,local_mtime,remote_exists,remote_id,remote_size,remote_modified,base_exists,last_error) VALUES($p,$k,$path,1,1,$size,0,1,'id',1,0,1,$error)";
        cmd.Parameters.AddWithValue("$p", pair.Id); cmd.Parameters.AddWithValue("$k", PathNames.Key(path));
        cmd.Parameters.AddWithValue("$path", path); cmd.Parameters.AddWithValue("$size", size); cmd.Parameters.AddWithValue("$error", nameof(TextKey.FailLocalInUse)); cmd.ExecuteNonQuery();
    }

    private static async Task IgnoredFailure(PairDef pair, Db db, VolumeFeed volume, FakeDropbox account, ILog log)
    {
        const string path = "~$locked";
        using var held = new FileStream(Path.Combine(pair.LocalRoot, path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        held.WriteByte(1); SeedLock(db, pair, path);
        const string protectedPath = "unread/~$locked", unreadPath = "~$unread";
        SeedLock(db, pair, unreadPath, size: -1);
        SeedLock(db, pair, protectedPath); account.User.CreateFolder("/Parent/unread"); account.SeedUnreadable("/Parent/unread");
        account.User.CreateFolder("/Parent/.~gone"); account.User.Delete("/Parent/.~gone");
        // Deleted names belong to the pending whole-pair range that owns them.
        await db.Pairs.SetRulesAsync(pair.Id, r => r with { FirstSyncs = [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)] }, default);
        await db.Pairs.BeginFirstSyncAsync(pair.Id, "", default);
        await Repair.RunAsync(pair, volume, db.Observed, account, true, null, log, default);
        Check.Require(await db.Observed.IsDeletedNameAsync(pair.Id, PathNames.Key(".~gone"), default), "First Repair lost a possible folder tombstone");
        using var c = db.Connect();
        Check.Require(c.Find(pair.Id, PathNames.Key(path)) is { LastError: null } && held.Length == 1 &&
            c.Find(pair.Id, PathNames.Key(protectedPath))?.LastError == nameof(TextKey.FailLocalInUse), "Repair did not retire the ignored file failure without touching the file");
        Check.Require(c.Find(pair.Id, PathNames.Key(unreadPath)) is { LastError: null, Local.Size: -1 }, "Repair kept the notice of an ignored file that could not be read");
    }

    private static async Task CarriedChild(PairDef pair, Db db, PathScope scope, FakeDropbox account, ILog log, Side destination)
    {
        var name = destination == Side.Local ? ".~archive" : "folder"; var key = PathNames.Key(name); var child = name + "/~$draft";
        var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, name));
        var local = LocalStat.Read(folder.FullName)!; var remote = account.User.CreateFolder("/Parent/" + name);
        await db.Observed.ApplyLocalAsync(pair.Id, [new(name, local)], null, default);
        await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, remote)], null, default);
        using (var c = db.Connect()) await db.Base.RecordAsync(pair.Id, [new(c.Find(pair.Id, key)!, RecordKind.Synced, local, remote, null, null, 0)], default);
        SeedLock(db, pair, child);
        if (destination == Side.Local) {
            File.WriteAllText(Path.Combine(pair.LocalRoot, child), "a"); account.User.Delete("/Parent/" + name);
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, null)], null, default);
        } else {
            folder.Delete(); account.User.Create("/Parent/" + child, [1]);
            await db.Observed.ApplyLocalAsync(pair.Id, [new(name, null)], null, default);
        }
        var actor = new SyncShark.Core.Act.Actor(pair, () => scope, db.Observed, db.Base, Convergence.PcUser.Device(), account, account, SettingsParser.Load(), log, TimeProvider.System, () => {});
        using var read = db.Connect();
        await actor.RunAsync([new(destination == Side.Local ? Op.DeleteLocal : Op.DeleteRemote, read.Find(pair.Id, key)!)], true, default);
        Check.Require(!Directory.Exists(folder.FullName) && (await account.ReadOneAsync("/Parent/" + name, default)).Facts == null && read.Find(pair.Id, PathNames.Key(child)) == null, "Folder delete must carry its previously synced lock file: " + destination);
    }

    // The reply to an upload is lost, so the session is to begin again. Then the download beside it finds a full disk, or that the account has moved,
    // and the pair says so all the same. A pair that is being stopped itself says nothing.
    private static async Task KeptStop(bool moved, bool cancelled)
    {
        await using var f = await SyncedPair.Synced("sent", "fetched");
        File.WriteAllBytes(f.At("sent"), [2, 2]);
        await f.Observe(f.Seen("sent"));
        var news = f.cloud.User.Edit("/Parent/fetched", [3, 3, 3]);
        await f.ObserveDropbox();
        f.cloud.Faults.Add(new(nameof(f.cloud.UploadAsync), 0, 1, FaultKind.LostAfterWrite));
        var started = new TaskCompletionSource<PairLoop>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stop = new CancellationTokenSource();
        var reader = new PairLoopChecks.Reader(f.cloud);
        reader.BeforeDownloadAsync = async _ =>
        {
            reader.BeforeDownloadAsync = null;
            var loop = await started.Task;
            await Host.HostWaits.Until("the session was to begin again", () => !loop.Status.ObservationAttached);
            if (cancelled) stop.Cancel();
            throw moved ? new RemoteReadStoppedException(TextKey.AccountMoved, Text.Get(TextKey.AccountMoved)) : new System.ComponentModel.Win32Exception(112);
        };
        await StopDuringDownloadsCheck.Session(f, reader, f.pc.Files, stop, async (loop, running, ct) =>
        {
            started.SetResult(loop);
            bool Fetched() => f.Row("fetched")?.Base?.RemoteRev == news.Rev;
            var waits = false;
            await Host.HostWaits.Until("the pair stopped, waited or went on", () =>
            {
                waits = loop.Status.Phase == PairPhase.DiskFull && loop.Activity?.Kind == PairActivityKind.WaitForRetry;
                return waits || running.IsCompleted || Fetched();
            });
            var problem = f.db.Pairs.Find(f.pair.Id)!.LastError;
            Check.Require(problem == (moved && !cancelled ? nameof(TextKey.AccountMoved) : null), "The pair ended with the problem " + (problem ?? "none"));
            Check.Require(waits == !(moved || cancelled), $"The pair waited for room on the disk: {waits}, fetched: {Fetched()}");
            if (waits) await Until("the file came once there was room", Task.CompletedTask, running, ct, Fetched);
            else Check.Require(running.IsCompleted && !Fetched(), "The pair went on");
        });
    }

    private static async Task RejectedRefreshStopsPair(PairDef pair, Db db, VolumeFeed volume, ILog log)
    {
        var vault = new Dropbox.CredentialStoreChecks.Vault().Store();
        var id = SyncShark.Dropbox.Connections.CreateConnectionId("fixture");
        vault.Save(id, "fixture");
        int calls = 0;
        using var http = new HttpClient(new Dropbox.DropboxProviderChecks.ReplyWire((_, _) => {
            calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest) { Content = new StringContent("""{"error":"invalid_grant"}""") });
        }));
        var api = Dropbox.DropboxProviderChecks.BoundApi(http, TimeProvider.System);
        var token = SyncShark.Dropbox.SignIn.AccessTokenSource(api, vault, id, "fixture", "root", "home");
        var scoped = api.CreateAccountScope(log, token, "root");
        var provider = new SyncShark.Dropbox.DropboxProvider(scoped, new SyncShark.Dropbox.Dispatcher(scoped));
        await Check.Within("the pair stopped", new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((provider, provider)), SettingsParser.Load(), log, TimeProvider.System).RunAsync);
        var notice = false;
        await foreach (var n in db.Notices.NoticesAsync(pair.Id, default)) notice |= n.Path == null && n.Error == nameof(TextKey.AccountMissing);
        Check.Require(calls == 1 && notice, "Rejected refresh did not stop with an account notice");
    }

    private static async Task FailedWalkEndsRepair(PairDef pair, Db db, FakeDropbox account)
    {
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        var log = new Log(line => {
            lines.Enqueue(line);
            // Observe the complete failed attempt, then stop before the retry on the frozen clock.
            if (line.Split(LogLine.FieldSeparator) is ["Wait", nameof(PairLoop), ..] or ["Failed", ..]) stop.Cancel();
        });
        // The pair's bound roots are valid; only the local journal-head read has no volume.
        await using var volume = new VolumeFeed(string.Empty, db.Observed, log);
        var loop = new PairLoop(pair, db, volume, Convergence.PcUser.Device(), _ => new((account, account)), SettingsParser.Load(), log, new FakeTimeProvider());
        try { await Check.Within("the end of the failed walk", loop.RunAsync, stop.Token); } catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        var records = lines.Select(line => line.Split(LogLine.FieldSeparator)).ToArray();
        try { volume.Head(); throw new InvalidDataException("Expected the empty volume to reject a journal read"); }
        catch (ArgumentException cause)
        {
            Check.Require(records.Any(r => r is ["Wait", nameof(TextKey.ReadLocalFailed), "", var detail, nameof(Outcome.Transient)] &&
                detail == LogLine.EscapeField(cause.Message)), "Repair lost the local walk failure");
        }
        var repair = records.Where(r => r[0] == "Stage" && r[1] == nameof(TextKey.StageRepair)).ToArray();
        Check.Require(repair.Length == 2 && repair[0][2] == "" && repair[1][2] == repair[0][2] &&
            repair[0][^1] == LogLine.InProgressOutcome && repair[1][^1] == LogLine.EndedOutcome &&
            repair[1][3].Contains("; local=0; remote=1;", StringComparison.Ordinal) && records.All(r => r[0] != "Failed"),
            "A failed walk must end the Repair with local=0, without a pair-stop record");
    }

}
