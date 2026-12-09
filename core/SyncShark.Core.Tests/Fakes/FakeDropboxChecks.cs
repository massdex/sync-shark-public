namespace SyncShark.Core.Tests.Fakes;

internal static class FakeDropboxChecks
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static UploadItem Upload(string path, byte value, string? rev = null) =>
        new(new MemoryStream([value]), path, rev, new(false, 0, 1, DateTimeOffset.UnixEpoch.UtcTicks));

    public static async Task Run()
    {
        var replacement=new FakeDropbox(TimeProvider.System);replacement.User.Create("/dir/leaf",[1]);
        var cursor=await Cursor(replacement);replacement.ReplaceFolder("/dir",[2],null);
        var page=await replacement.ContinueAsync(cursor,Ct);
        Check.Require(page.Entries is [{Facts.IsFolder:false,Path:"/dir"}] && !page.HasMore,"Folder replacement must publish only the file entry");
        await TreeAndHistory();
        await ListingAndMoves();
        await WriteFaults();
        await LostCheckpoint();
        await Limits();
    }

    private static async Task TreeAndHistory()
    {
        var db = new FakeDropbox(TimeProvider.System);
        var bytes = new byte[] { 3 };
        Check.Require(db.Clock == null, "Unmeasured clock supplied a measurement");
        var original = db.User.Create("/Folder/File", bytes);
        bytes[0]++;
        var edited = db.User.Edit("/folder/file", bytes, original.Modified);
        using var hash = db.NewHash(); hash.Append(bytes);
        Check.Require(edited.Id == original.Id && edited.Rev != original.Rev && edited.Hash == hash.Finish() && edited.Modified == original.Modified, "Edit lost identity or content");
        using var prior = await db.DownloadAsync("/Folder/File", original.Rev!, Ct);
        Check.Require(prior.ReadByte() == 3 && (await db.ReadOneAsync("/FOLDER/FILE", Ct)).Path == "/Folder/File", "Case-preserving lookup or revision bytes changed");
        var folders = await db.CreateFoldersAsync(["/Folder", "/Folder/File"], Ct);
        Check.Require(folders[0].Outcome == Outcome.Done && folders[0].Facts!.Id == (await db.RootIdAsync("/folder", Ct)).FolderId && folders[1].Outcome == Outcome.Changed, "Folder idempotence or collision");
        var uploads = await db.UploadAsync([Upload("/folder/file", 5), Upload("/folder/file", 5, original.Rev), Upload("/folder/file/child", 6), Upload("/folder/file", 7, edited.Rev)], Ct);
        Check.Require(uploads.Select(r => r.Outcome).SequenceEqual([Outcome.Changed, Outcome.Changed, Outcome.Permanent, Outcome.Done]) && uploads[3].Facts!.Modified == 0, "Conditional ordered upload");
        using var closed = new MemoryStream(); closed.Close();
        var failed = await db.UploadAsync([Upload("/unread", 1) with { Content = closed }], Ct);
        Check.Require(failed[0].Outcome == Outcome.Transient && (await db.ReadOneAsync("/unread", Ct)).Facts == null, "Unread source committed");
        Check.Require((await db.DeleteAsync([new("/folder/file", edited.Rev)], Ct))[0].Outcome == Outcome.Changed, "Stale delete succeeded");
        Check.Require((await db.DeleteAsync([new("/folder", null)], Ct))[0].Outcome == Outcome.Done, "Subtree deletion refused");
        var deletion = await db.LastDeletionAsync("/folder/file", Ct);
        using var retained = db.OpenRevision(edited.Rev!);
        Check.Require(deletion is { IsDeleted: true, DeletedAt: not null } && deletion.LastHash == uploads[3].Facts!.Hash && db.History.Count == 3 && retained.ReadByte() == bytes[0], "Deletion lost a version");
    }

    private static async Task<string> Cursor(FakeDropbox db, string root = "")
    {
        await foreach (var p in db.ListAsync(root, false, Ct)) if (!p.HasMore) return p.Cursor;
        throw new InvalidDataException("Missing terminal page");
    }

    private static async Task ListingAndMoves()
    {
        var db = new FakeDropbox(TimeProvider.System) { MoveFileLimit = 1 };
        db.User.Create("/Root/A", [1]); db.User.Create("/Root/B", [2]);
        await Cursor(db, "/root"); // Setup calls precede arming.
        var seeded = new DeletionRecord(true, DateTimeOffset.UnixEpoch, db.Snapshot("/root").Entries[0].Facts!.Hash);
        db.SeedDeletion("/Root/Gone", seeded);
        Check.Require(await db.LastDeletionAsync("/root/gone", Ct) == seeded && db.Snapshot("/root", true).Entries.Any(e => e == new RemoteSeen("/Root/Gone", null)), "Seeded history missing");
        db.Faults.Add(new(nameof(db.ListAsync), 0, 1, FaultKind.ListingFailed));
        var snapshot = db.Snapshot("/root");
        Check.Require(snapshot.Entries.Length == 2 && db.Faults.PendingCount == 1, "Harness snapshot consumed fault or included tombstone");
        await using (var pages = db.ListAsync("/root", false, Ct).GetAsyncEnumerator())
        {
            Check.Require(await pages.MoveNextAsync() && pages.Current.HasMore, "Listing failed before its first page");
            await Throws<InventoryIncompleteException>(async () => { await pages.MoveNextAsync(); });
        }
        db.SeedUnreadable("/Root/B");
        var unreadable = await db.ReadOneAsync("/root/b", Ct);
        Check.Require(unreadable.Facts is { Size: -1, IsFolder: false } && db.Snapshot("/root").Entries.Contains(unreadable), "Unreadable file lost presence, spelling or kind");
        var cursor = await Cursor(db, "/root");
        db.User.Move("/Root/A", "/Root/a");
        var renamed = await db.ContinueAsync(cursor, Ct);
        Check.Require(!renamed.HasMore && renamed.Entries.Count == 0 && (await db.ReadOneAsync("/Root/A", Ct)).Path == "/Root/a" && db.Snapshot("/root").Entries.Any(e => e.Path == "/Root/a"), "Manual case rename must change the listing without a continuation entry");
        cursor = renamed.Cursor;
        using (var cancel = new CancellationTokenSource())
        {
            var idle = db.WaitForChangeAsync(cursor, cancel.Token);
            Check.Require(!idle.IsCompleted, "Idle longpoll woke"); cancel.Cancel();
            await Throws<OperationCanceledException>(() => idle);
        }
        var waiting = db.WaitForChangeAsync(cursor, Ct);
        Check.Require((await db.MoveAsync([new("/root/a", "/root/A")], Ct))[0].Outcome == Outcome.Done && await waiting, "Case move did not wake the reader");
        string hop = PathNames.CaseRenamePath("/root/a", SettingsParser.Load().CaseRenameSuffix);
        db.User.Create("/Outside", [9]);
        List<RemoteSeen> changes = [];
        RemotePage page;
        do { page = await db.ContinueAsync(cursor, Ct); changes.AddRange(page.Entries); cursor = page.Cursor; } while (page.HasMore);
        Check.Require(changes.Count == 4 && changes[0].Facts == null && changes[1].Path == hop && changes[2] == new RemoteSeen(hop, null) && changes[3].Path == "/root/A", "Two case hops or cursor root filtering incorrect");
        var reset = new FakeDropbox(TimeProvider.System); var empty = await Cursor(reset);
        reset.Faults.Add(new(nameof(reset.ContinueAsync), 0, 1, FaultKind.CursorReset));
        await Throws<ListingCursorResetException>(() => reset.ContinueAsync(empty, Ct));
        Check.Require(!(await reset.ContinueAsync(empty, Ct)).HasMore, "Cursor reset not one-shot");
        Check.Require((await db.MoveAsync([new("/root", "/other")], Ct))[0].Outcome == Outcome.Permanent, "Oversize folder move succeeded");
        db.Faults.Add(new(nameof(db.MoveAsync), 0, 1, FaultKind.TooManyFiles));
        Check.Require((await db.MoveAsync([new("/root/A", "/next")], Ct))[0].Outcome == Outcome.Permanent, "Scripted move limit ignored");
        db.User.Delete("/Root/B"); db.User.Move("/root", "/other");
        Check.Require((await db.LastDeletionAsync("/root/A", Ct)) is { IsDeleted: true, DeletedAt: null, LastHash: not null } && (await db.ReadOneAsync("/other/A", Ct)).Facts != null, "Moved child history");
        List<RemoteSeen> deleted = [];
        await foreach (var p in db.ListAsync("", true, Ct)) deleted.AddRange(p.Entries.Where(e => e.Facts == null));
        Check.Require(deleted.Any(r => PathNames.Same(r.Path, "/Root/B")), "Tombstone missing from acquisition");
    }

    private static async Task WriteFaults()
    {
        foreach (var kind in new[] { FaultKind.LostBeforeWrite, FaultKind.LostAfterWrite })
        {
            var db = new FakeDropbox(TimeProvider.System); bool after = kind == FaultKind.LostAfterWrite;
            foreach (string call in new[] { nameof(db.CreateFoldersAsync), nameof(db.UploadAsync), nameof(db.MoveAsync), nameof(db.DeleteAsync) })
                db.Faults.Add(new(call, 0, 1, kind));
            var folder = (await db.CreateFoldersAsync(["/F", "/G"], Ct));
            Check.Require(folder[0].Outcome == Outcome.Lost && folder[1].Outcome == Outcome.Done && ((await db.ReadOneAsync("/F", Ct)).Facts != null) == after, "Folder reply/effect mismatch");
            Check.Require((await db.UploadAsync([Upload("/U", 1)], Ct))[0].Outcome == Outcome.Lost && ((await db.ReadOneAsync("/U", Ct)).Facts != null) == after, "Upload reply/effect mismatch");
            var source = db.User.Create("/M", [2]);
            Check.Require((await db.MoveAsync([new("/M", "/m")], Ct))[0].Outcome == Outcome.Lost, "Lost move was acknowledged");
            var hop = PathNames.CaseRenamePath("/M", SettingsParser.Load().CaseRenameSuffix);
            Check.Require(((await db.ReadOneAsync(hop, Ct)).Facts == source) == after && ((await db.ReadOneAsync("/M", Ct)).Facts == null) == after, "Lost first hop state");
            var victim = db.User.Create("/D", [3]);
            Check.Require((await db.DeleteAsync([new("/D", victim.Rev)], Ct))[0].Outcome == Outcome.Lost && ((await db.ReadOneAsync("/D", Ct)).Facts == null) == after, "Delete reply/effect mismatch");
            db.Faults.Add(new(nameof(db.UploadAsync), 1, 1, FaultKind.Changed));
            var batch = await db.UploadAsync([Upload("/One", 4), Upload("/Two", 5)], Ct);
            Check.Require(batch[0].Outcome == Outcome.Done && batch[1].Outcome == Outcome.Changed && (await db.ReadOneAsync("/Two", Ct)).Facts != null, "Racing user edit was not retained");
        }
    }

    private static async Task LostCheckpoint()
    {
        var db = new FakeDropbox(TimeProvider.System);
        var old = db.User.Create("/A", [1]);
        await db.MoveAsync([], Ct);
        var key = new Fault(nameof(db.MoveAsync), 0, 1, FaultKind.LostAfterWrite);
        db.Faults.Add(key);
        using var stop = new CancellationTokenSource();
        db.AfterLostWrite = fired =>
        {
            Check.Require(fired == key, "Wrong crash checkpoint");
            db.User.Create("/A", [2]); stop.Cancel();
        };
        await Throws<OperationCanceledException>(() => db.MoveAsync([new("/A", "/B"), new("/A", "/C")], stop.Token));
        Check.Require((await db.ReadOneAsync("/B", Ct)).Facts == old && (await db.ReadOneAsync("/A", Ct)).Facts?.Id != old.Id && (await db.ReadOneAsync("/C", Ct)).Facts == null, "Lost reply checkpoint did not isolate batch prefix");
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private static async Task Limits()
    {
        foreach (var kind in new[] { FaultKind.RateLimited, FaultKind.NamespaceBusy })
        {
            var clock = new Clock(); var db = new FakeDropbox(clock) { RetryAfter = TimeSpan.FromHours(1), Clock = (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)) };
            Check.Require(db.Clock == (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3)), "Clock discarded uncertainty");
            db.Faults.Add(new(nameof(db.UploadAsync), 1, 1, kind));
            var rejected = await db.UploadAsync([Upload("/U", 1), Upload("/V", 2), Upload("/W", 3)], Ct);
            Check.Require(rejected.Count == 3 && rejected.All(r => r.Outcome == Outcome.Transient && r.Wait == db.RetryAfter) && db.Snapshot("").Entries.Length == 0 && db.Faults.PendingCount == 0, "Limited batch committed a member or blocked harness inspection");
            using var stop = new CancellationTokenSource();
            var read = db.ReadOneAsync("/U", stop.Token); var write = db.UploadAsync([Upload("/V", 2)], stop.Token);
            Check.Require(read.IsCompletedSuccessfully == (kind == FaultKind.NamespaceBusy) && !write.IsCompleted, "Wrong limiter scope");
            stop.Cancel(); await Throws<OperationCanceledException>(() => write);
            if (kind == FaultKind.RateLimited) await Throws<OperationCanceledException>(() => read);
            clock.Now += db.RetryAfter;
            Check.Require((await db.UploadAsync([Upload("/U", 1)], Ct))[0].Outcome == Outcome.Done, "Healed write did not proceed");
            db.Faults.Add(new(nameof(db.RootIdAsync), 0, 1, FaultKind.RateLimited));
            using var cancel = new CancellationTokenSource(); var blocked = db.RootIdAsync("", cancel.Token);
            Check.Require(!blocked.IsCompleted, "Read rate limit ignored"); cancel.Cancel(); await Throws<OperationCanceledException>(() => blocked);
        }
    }
    private static async Task Throws<T>(Func<Task> action) where T : Exception
    {
        try { await action(); } catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}");
    }
}
