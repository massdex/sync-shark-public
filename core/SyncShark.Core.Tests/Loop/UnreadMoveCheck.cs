using System.Reflection;
using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using Told = SyncShark.Core.Tests.Loop.BusyPairEndCheck.Told;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced folder or file is moved to a place that cannot be read: what was at its old place is not deleted in Dropbox, whatever happens there.</summary>
internal static class UnreadMoveCheck
{
    private const string File = "A/f";

    public static Task Run() => Check.All([.. new Func<Task>[] { MovedUnlisted, MovedUnreadable, MovedBelowNew, MovedAppClosed, UnreadBeforeMove, ParentDeleted, HeldBelowDeletedFolder, LeftOutBelowDeletedFolder, OldNameTaken, OldNameTakenAppClosed, NewItemListedThenTurnThenUnreadPlace, NumberKept, NumberKeptByRepair, FileUnreadable, NoNewPlace }
        .Select(check => new Check(check.Method.Name, check)),
        .. from pair in Enum.GetValues<Meanwhile>() from unread in new[] { false, true } from scanned in new[] { false, true } where pair == Meanwhile.Held || !scanned
          select new Check($"{nameof(ReplacedBehindPage)}, {pair}, the new place cannot be read {unread}, behind a scan {scanned}", () => ReplacedBehindPage(pair, unread, scanned))]);

    private static Task MovedUnlisted() => Moved("B", (uint)FileSystemRights.ListDirectory);
    private static Task MovedUnreadable() => Moved("B", TestDoubles.AclFixture.MetadataAccess);
    private static Task MovedBelowNew() => Moved("N/B", (uint)FileSystemRights.ListDirectory, "CreateRemoteFolder N");

    // A synced folder is moved and cannot be read at its new place: the old one is not deleted, and is moved once the new one was listed.
    private static async Task Moved(string target, uint denied, params string[] unread)
    {
        await using var f = await SyncedPair.Synced(File);
        var original = await f.InDropbox(File);
        byte[]? rights = null;
        await f.Journal(async observed =>
        {
            try { await observed(); await f.Turns(); await f.RequireSent(unread, File); }
            finally { TestDoubles.AclFixture.Restore(f.At(target), rights!); }
            await observed(); await f.Turns();
        }, () => rights = MoveAndDeny(f, target, denied));
        await f.RequireSent(["MoveRemote " + target]);
        await RequireMoved(f, target, original);
    }

    // The folder is unread already before the move, and unread again at its new place.
    private static async Task UnreadBeforeMove()
    {
        await using var f = await SyncedPair.Synced(File);
        var original = await f.InDropbox(File);
        byte[]? open = null, unlisted = null;
        await f.Journal(async observed =>
        {
            try
            {
                await observed();
                Check.Require(f.Row("A")!.Local is { Size: -1, FileId: not 0 }, "The folder was not observed as unread before the move");
                TestDoubles.AclFixture.Restore(f.At("A"), unlisted!); // Without its attributes it could not be moved; it still cannot be listed.
                await observed();
                Directory.Move(f.At("A"), f.At("B"));
                await observed(); await f.Turns(); await f.RequireSent([], File);
            }
            finally { TestDoubles.AclFixture.Restore(f.At(Directory.Exists(f.At("B")) ? "B" : "A"), open!); }
            await observed(); await f.Turns();
        }, () =>
        {
            open = TestDoubles.AclFixture.Deny(f.At("A"), (uint)FileSystemRights.ListDirectory);
            unlisted = TestDoubles.AclFixture.Deny(f.At("A"), TestDoubles.AclFixture.MetadataAccess);
        });
        await f.RequireSent(["MoveRemote B"]);
        await RequireMoved(f, "B", original);
    }

    // A folder goes out of its parent to a place that cannot be read, and the parent is deleted: the parent stays in Dropbox with what it
    // still holds there. The new place is a new name, or the name of another synced folder that is gone.
    private static async Task ParentDeleted()
    {
        foreach (var known in new[] { false, true })
        {
            await using var f = await SyncedPair.Synced(known ? ["P/A/f", "X/g"] : ["P/A/f"]);
            var original = (await f.InDropbox("P/A/f"))!;
            byte[]? rights = null;
            await f.Journal(async observed =>
            {
                try
                {
                    await observed(); await f.Turns();
                    Check.Require((await f.InDropbox("P/A/f"))?.Id == original.Id, "The moved file was deleted in Dropbox with the old parent: " + string.Join(", ", f.sent));
                }
                finally { TestDoubles.AclFixture.Restore(f.At("X"), rights!); }
                await observed(); await f.Turns();
            }, () =>
            {
                if (known) Directory.Delete(f.At("X"), true);
                Directory.Move(f.At("P/A"), f.At("X")); Directory.Delete(f.At("P"));
                rights = TestDoubles.AclFixture.Deny(f.At("X"), (uint)FileSystemRights.ListDirectory);
            });
            Check.Require((await f.InDropbox("X/f"))?.Id == original.Id, "The moved file lost its history in Dropbox: " + string.Join(", ", f.sent));
        }
    }

    // Android stores the old name itself as unread when the new place does not even give a number. The deleted folder above it is not made again on
    // the device, because its listing would end that hold and the subfolder would be deleted in Dropbox.
    private static async Task HeldBelowDeletedFolder()
    {
        await using var f = await SyncedPair.Synced("P/A/f", "P/g");
        var original = (await f.InDropbox("P/A/f"))!;
        var number = f.Row("P/A")!.Local!.FileId;
        Directory.Move(f.At("P/A"), f.At("X")); Directory.Delete(f.At("P"), true);
        await f.Observe(new("P", null), new("P/A", LocalFacts.Unread(true, listedId: number)), new("X", LocalFacts.Unread(true)));
        await f.Turns();
        await f.RequireSent(["DeleteRemote P/g"], "P/A/f");
        Check.Require(!Directory.Exists(f.At("P")) && f.Row("P") is { Local: null, Base: not null, LastError: null }, $"The deleted folder was kept: {f.Row("P")}");
        await f.Observe(new("P/A", null), f.Seen("X"), f.Seen("X/f")); await f.Settled();
        await f.RequireSent(["MoveRemote X", "DeleteRemote P"], "X/f");
        Check.Require((await f.InDropbox("X/f"))!.Id == original.Id && await f.InDropbox("P") == null, "The moved file lost its history in Dropbox");
    }

    // A left-out item holds nothing up, also when it cannot be read: the folder is kept at once, with its notice.
    private static async Task LeftOutBelowDeletedFolder()
    {
        await using var f = await SyncedPair.Synced("P/A/f", "P/g");
        await f.Exclude("P/A");
        var number = f.Row("P/A")!.Local!.FileId;
        Directory.Delete(f.At("P"), true);
        await f.Observe(new("P", null), new("P/A", LocalFacts.Unread(true, listedId: number)));
        await f.Turns();
        await f.RequireSent(["DeleteRemote P/g", "CreateLocalFolder P"], "P/A/f");
        Check.Require(f.Row("P")!.LastError == nameof(TextKey.InfoFolderKept), $"The kept folder has the notice {f.Row("P")!.LastError}");
    }

    // The same while the app was closed: a whole Repair finds the folder at its new place.
    private static async Task MovedAppClosed()
    {
        await using var f = await SyncedPair.Synced(File);
        var original = await f.InDropbox(File);
        var rights = MoveAndDeny(f, "B", (uint)FileSystemRights.ListDirectory);
        try { await UnreadIdentityCheck.Listed(f); await f.Turns(); await f.RequireSent([], File); }
        finally { TestDoubles.AclFixture.Restore(f.At("B"), rights); }
        await UnreadIdentityCheck.Listed(f); await f.Turns();
        await f.RequireSent(["MoveRemote B"]);
        await RequireMoved(f, "B", original);
    }

    // Another folder or a file takes the old name, before or after the move is observed: what the moved folder held is still not deleted.
    private static async Task OldNameTaken()
    {
        foreach (var folder in new[] { true, false })
            foreach (var afterMove in new[] { false, true })
            {
                await using var f = await SyncedPair.Synced(File);
                var original = await f.InDropbox(File);
                byte[]? rights = null;
                await f.Journal(async observed =>
                {
                    try
                    {
                        if (afterMove) { await observed(); await f.Turns(); await f.RequireSent([], File); TakeOldName(f, folder); }
                        await observed(); await f.Turns(); await f.RequireSent([], File);
                    }
                    finally { TestDoubles.AclFixture.Restore(f.At("B"), rights!); }
                    await observed(); await f.Turns();
                }, () => { rights = MoveAndDeny(f, "B", (uint)FileSystemRights.ListDirectory); if (!afterMove) TakeOldName(f, folder); });
                await RequireFileMoved(f, original);
            }
    }

    private static async Task OldNameTakenAppClosed()
    {
        foreach (var folder in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced(File);
            var original = await f.InDropbox(File);
            var rights = MoveAndDeny(f, "B", (uint)FileSystemRights.ListDirectory); TakeOldName(f, folder);
            try { await UnreadIdentityCheck.Listed(f); await f.Turns(); await f.RequireSent([], File); }
            finally { TestDoubles.AclFixture.Restore(f.At("B"), rights); }
            await UnreadIdentityCheck.Listed(f); await f.Turns();
            await RequireFileMoved(f, original);
        }
    }

    // While the Repair of a start lists the PC, a folder goes to a place that was listed already and cannot be read, and another folder or a file
    // takes its name. The pair then knows the new item, runs turns, and learns of the unread place only from the change journal.
    private static async Task NewItemListedThenTurnThenUnreadPlace()
    {
        foreach (var folder in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced("N/x", File);
            var original = (await f.InDropbox(File))!;
            await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
            byte[]? rights = null;
            var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var log = new RepairChecks.Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Effect", var op, var path, ..]) sent.Enqueue(op + " " + path); });
            await using var volume = new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, log);
            var observer = DispatchProxy.Create<ILocalObserver, Listing>();
            var listing = (Listing)(object)observer; listing.Volume = volume;
            listing.Moved = () => { rights = MoveAndDeny(f, "N/B", (uint)FileSystemRights.ListDirectory); TakeOldName(f, folder); };
            var loop = new PairLoop(f.pair, f.db, observer, Convergence.PcUser.Device(), _ => new((f.cloud, f.cloud)), SettingsParser.Load(), log, TimeProvider.System);
            using var stop = new CancellationTokenSource();
            var running = loop.RunAsync(stop.Token); Task pump = Task.CompletedTask;
            Task Until(string what, Func<Task<bool>> done) => Check.Within(what, async ct =>
            {
                while (!await done()) { ct.ThrowIfCancellationRequested(); if (running.IsCompleted) await running; await Task.Yield(); }
            }, default, () => string.Join(", ", sent));
            // A file from Dropbox ends each turn; the second one shows that the turn of the first is over.
            async Task Turn(string name)
            {
                foreach (var file in new[] { name + "1", name + "2" })
                {
                    f.cloud.User.Create("/Parent/" + file, [3]);
                    await Until(file + " is synced", () => Task.FromResult(f.Row(file)?.Base != null));
                }
            }
            async Task RequireKept(string when) => Check.Require(await f.InDropbox(File) == original && !sent.Any(s => s.StartsWith("Delete", StringComparison.Ordinal)),
                $"{when}, the moved file was deleted in Dropbox; new {(folder ? "folder" : "file")} at the old name; sent {string.Join(", ", sent)}");
            try
            {
                await Turn("before");
                Check.Require(f.Row("A")!.Local is { } taken && taken.IsFolder == folder && f.Row("N/B") == null, "The pair did not see the new item alone");
                await RequireKept("Before the change journal was read");
                pump = volume.RunAsync(stop.Token);
                await Until("the unread place is seen", () => Task.FromResult(f.Row("N/B")?.Local is { Size: -1 }));
                await Turn("after");
                await RequireKept("After the unread place was seen");
                TestDoubles.AclFixture.Restore(f.At("N/B"), rights!); rights = null;
                await Until("the file is moved", async () => (await f.InDropbox("N/B/f"))?.Id == original.Id);
            }
            finally
            {
                if (rights != null) TestDoubles.AclFixture.Restore(f.At("N/B"), rights);
                await RepairChecks.Stopped(Task.WhenAll(running, pump), stop);
            }
            Console.WriteLine($"New {(folder ? "folder" : "file")} listed, turn, unread place: {string.Join(", ", sent)}");
        }
    }

    /// <summary>What the pair does while the reader is at the page: a deletion waits for the end of that page; a download runs until the page is stored;
    /// or one that was planned by an end before the page runs until the listing is stored, and the page is not ended yet.</summary>
    private enum Meanwhile { Held, Downloading, DownloadingBefore }

    // P is renamed and gets its name back. Before the reader lists P for that page, P/A goes to B and a new folder takes its name: the listing finds the new folder,
    // and only the page behind it tells of the move.
    private static async Task ReplacedBehindPage(Meanwhile meanwhile, bool unread, bool scanned)
    {
        await using var f = await SyncedPair.Synced("P/A/f", "B/x", "D/y", "S/z");
        var id = (await f.InDropbox("P/A/f"))!.Id;
        var drive = Path.GetPathRoot(f.pair.LocalRoot)!; var journal = new OneTurnEndCheck.PagedJournal(drive); var start = journal.Now; var page = start;
        void Rename() { Directory.Move(f.At("P"), f.At("P2")); Directory.Move(f.At("P2"), f.At("P")); page = journal.Now; journal.Tell(meanwhile == Meanwhile.DownloadingBefore ? start : page, start); }
        if (scanned) { journal.Tell(start, start); await MovedIntoRangeCheck.SyncAgain(f, "S", OneSidePolicy.KeepEverything); } else Rename();
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously), decided = new(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[]? rights = null; JournalPosition? last = null, waited = null;
        Action? replace = () =>
        {
            Directory.Move(f.At("P/A"), f.At("B/A")); Directory.CreateDirectory(f.At("P/A"));
            if (unread) rights = TestDoubles.AclFixture.Deny(f.At("B/A"), (uint)FileSystemRights.ListDirectory);
            var end = journal.Now; journal.Tell(end, page); Volatile.Write(ref last, end);
        };
        var store = Told.Of<IObservedStore>(f.db.Observed, (name, args, real) =>
        {
            if (meanwhile != Meanwhile.DownloadingBefore || name != nameof(IObservedStore.ApplyLocalAsync) || args[2] == null || Volatile.Read(ref last) == null || decided.Task.IsCompleted) return real();
            release.TrySetResult(); return Told.After<PathScope>(decided.Task, real, (CancellationToken)args[^1]!); // The listing is stored, and the page ends here.
        });
        await using var volume = new VolumeFeed(drive, store, new RepairChecks.Log(), journal);
        var observer = Told.Of(BusyPairEndCheck.Asked(volume, end => Volatile.Write(ref waited, end), scanned ? Rename : null), (name, args, real) =>
        {
            if (name == nameof(ILocalObserver.AttachAsync) && args[1] is Func<PathScope> scope) args[1] = () => { Interlocked.Exchange(ref replace, null)?.Invoke(); return scope(); }; // The first name of a page asks for the rules.
            return real();
        });
        var reader = Told.Of<IRemoteReader>(f.cloud, (name, args, real) =>
        {
            if (name != nameof(IRemoteReader.DownloadAsync) || !((string)args[0]!).EndsWith("/during", StringComparison.Ordinal)) return real();
            entered.TrySetResult(); return Told.After<Stream>(release.Task, real, (CancellationToken)args[2]!);
        });
        try
        {
            await OneTurnEndCheck.Reading(volume, () => OneTurnEndCheck.Running(f, observer, start, reader, f.cloud, async (loop, sent, until) =>
            {
                bool There(string path = "") => f.cloud.Snapshot(f.pair.RemoteRoot).Entries.Any(e => e.Facts?.Id == id && e.Path.EndsWith(path, StringComparison.Ordinal));
                void RequireThere() => Check.Require(There(), "The file of a folder that was moved on the PC was deleted in Dropbox: " + string.Join(", ", sent));
                await until("the pair is idle", () => loop.Status.Phase == PairPhase.Idle);
                if (meanwhile == Meanwhile.Held) { f.cloud.User.Delete("/Parent/D"); await until("a deletion waits for the end of the page", () => Volatile.Read(ref waited) == page); }
                else { f.cloud.User.Create("/Parent/during", [3]); await until("the download runs", () => entered.Task.IsCompleted); }
                journal.Tell(page, page);
                if (meanwhile == Meanwhile.Downloading) { await until("the page is stored", () => volume.CaughtUp(f.pair.Id, page)); release.SetResult(); }
                await until("the turn behind the listing is over", () => !There() || Volatile.Read(ref last) is { } end && Volatile.Read(ref waited) == end);
                RequireThere();
                Check.Require(f.Row("P/A")?.Local is { IsFolder: true } && f.Row("B/A") == null, "Setup: the pair does not know the new folder alone");
                decided.SetResult(); journal.Tell(last, last!);
                await until("the move is read", () => volume.CaughtUp(f.pair.Id, last!));
                if (unread)
                {
                    foreach (var later in new[] { "later1", "later2" }) { f.cloud.User.Create("/Parent/" + later, [4]); await until(later + " is synced", () => f.Row(later)?.Base != null); } // The second one shows that the turn of the first is over.
                    RequireThere();
                    TestDoubles.AclFixture.Restore(f.At("B/A"), rights!); rights = null;
                    var now = journal.Now; journal.Tell(now, now);
                }
                await until("the file is moved in Dropbox", () => There("/B/A/f") || !There());
                RequireThere();
            }));
        }
        finally { if (rights != null) TestDoubles.AclFixture.Restore(f.At("B/A"), rights); }
    }

    /// <summary>The PC's observer, whose first listing passed the folder N before something was moved into it.</summary>
    public class Listing : DispatchProxy
    {
        internal VolumeFeed Volume = null!;
        internal Action? Moved;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(Volume, BindingFlags.DoNotWrapExceptions, null, args, null);
            return result is IAsyncEnumerable<WalkBatch> walk && Interlocked.Exchange(ref Moved, null) is { } move ? Late(walk, move) : result;
        }
        private static async IAsyncEnumerable<WalkBatch> Late(IAsyncEnumerable<WalkBatch> walk, Action move)
        {
            move();
            static LocalSeen[] Earlier(IEnumerable<LocalSeen> rows) => [.. rows.Where(r => !PathNames.IsSelfOrUnderKey(PathNames.Key(r.Path), PathNames.Key("N/B")))];
            await foreach (var batch in walk) yield return batch with { Seen = Earlier(batch.Seen), Unread = Earlier(batch.Unread) };
        }
    }

    internal static void TakeOldName(SyncedPair f, bool folder)
    {
        if (folder) Directory.CreateDirectory(f.At("A")); else System.IO.File.WriteAllBytes(f.At("A"), [2]);
    }

    private static async Task RequireFileMoved(SyncedPair f, RemoteFacts? original) =>
        Check.Require((await f.InDropbox("B/f"))?.Id == original!.Id, "The file did not keep its history in Dropbox: " + string.Join(", ", f.sent));

    // A later look at the moved folder does not even give its number: the old place is still not deleted.
    private static Task NumberKept() => NumberKept(f => f.Observe(new LocalSeen("B", LocalFacts.Unread(true))));
    private static Task NumberKeptByRepair() => NumberKept(async f =>
    {
        await using var session = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, null, default);
        await session.AddLocalAsync([new("B", LocalFacts.Unread(true))], default);
        await session.MergeAsync(true, false, default);
    });

    private static async Task NumberKept(Func<SyncedPair, Task> look)
    {
        await using var f = await SyncedPair.Synced(File);
        var number = f.Row("A")!.Local!.FileId;
        Directory.Move(f.At("A"), f.At("B"));
        await f.Observe(new("A", null), new("B", LocalFacts.Unread(true, listedId: number)));
        await look(f);
        await f.Turns();
        await f.RequireSent([], File);
    }

    // A file is moved, its old folder stays or is deleted, and the file cannot be read at its new place until later.
    private static async Task FileUnreadable()
    {
        foreach (var parentDeleted in new[] { false, true })
        {
            await using var f = await SyncedPair.Synced(File);
            var original = await f.InDropbox(File);
            var number = f.Row(File)!.Local!.FileId;
            System.IO.File.Move(f.At(File), f.At("g"));
            if (parentDeleted) Directory.Delete(f.At("A"));
            // Told to the store as the reader tells it: the change journal names a file nobody may look at only to an administrator.
            await f.Observe([new(File, null), .. parentDeleted ? [new LocalSeen("A", null)] : Array.Empty<LocalSeen>(), new("g", LocalFacts.Unread(false) with { FileId = number })]);
            await f.Denied("g", TestDoubles.AclFixture.MetadataAccess, async () =>
            {
                await f.Turns();
                Check.Require(f.Row("g")!.Local is { IsFolder: false, Size: -1, FileId: not 0 }, "The moved file was not observed as unread");
                await f.RequireSent([], File);
            });
            await f.Observe(f.Seen("g")); await f.Turns();
            Check.Require((await f.InDropbox("g"))?.Id == original!.Id && await f.InDropbox(File) == null, "The file did not keep its history in Dropbox: " + string.Join(", ", f.sent));
            Check.Require(f.Row("g") is { Local: not null, Base: not null }, "The moved file is not settled on both sides");
            if (!parentDeleted) await f.RequireSent(["MoveRemote g"], "A");
        }
    }

    // Only an unread item of the same kind whose number is known can be the one that left. Any other holds no deletion back.
    private static async Task NoNewPlace()
    {
        foreach (var (path, folder) in new[] { ("A", true), ("g", false) })
            foreach (var known in new[] { true, false })
            {
                await using var f = await SyncedPair.Synced(File, "g");
                var row = f.Row(path)!; var number = known ? row.Local!.FileId : 0;
                await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Synced, row.Local! with { FileId = number }, row.Remote, null, null, 0)], default);
                if (folder) Directory.Delete(f.At(path), true); else System.IO.File.Delete(f.At(path));
                await f.Observe(new(path, null), new("B", LocalFacts.Unread(known ? !folder : folder, listedId: number)));
                await f.Turns();
                Check.Require(await f.InDropbox(path) == null, $"The deletion of {path} was held back by an unread item {(known ? "of the other kind" : "without a number")}");
            }
    }

    private static byte[] MoveAndDeny(SyncedPair f, string target, uint mask)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(f.At(target))!);
        Directory.Move(f.At("A"), f.At(target));
        return TestDoubles.AclFixture.Deny(f.At(target), mask);
    }

    private static async Task RequireMoved(SyncedPair f, string target, RemoteFacts? original)
    {
        Check.Require(await f.InDropbox(target + "/f") is { } now && now.Id == original!.Id && await f.InDropbox("A") == null, "The file did not keep its history in Dropbox");
        Check.Require(f.Row(target + "/f") is { Local: not null, Base: not null }, "The moved file is not settled on both sides");
    }
}
