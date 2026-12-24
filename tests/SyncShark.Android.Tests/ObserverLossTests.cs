using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SyncShark.Android.Storage;
using SyncShark.Core.Store;

namespace SyncShark.Android.Tests;

/// <summary>What one folder that the system refuses costs its pair, and what still ends the watch of a pair.</summary>
internal static class ObserverLossTests
{
    private const string Id = "pair", Leaf = "item";

    // The system's limit of watches is reached while the pair runs: only the folder made after that is left out.
    internal static async Task RefusedFolder(TestHost world)
    {
        const string kept = "kept", late = "late";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, kept));
        await world.Start(); await world.Settle();
        var walks = world.RepairCount(LogLine.InProgressOutcome);
        using (new WatchLimit(world, left: 0))
        {
            Directory.CreateDirectory(At(world, late));
            File.WriteAllText(At(world, late + "/" + Leaf), late);
            await Refused(world, late);
            File.WriteAllText(At(world, kept + "/" + Leaf), kept);
            await Until("a change beside the refused folder arrives", async () => await InDropbox(world, kept + "/" + Leaf) != null);
            await DeletionsRan(world);
            Check.Require(await InDropbox(world, late) == null && world.RepairCount(LogLine.InProgressOutcome) == walks, "One refused folder started a walk or was synced unread");
        }
        Touch(world, late);
        await world.Settle();
        Check.Require(await InDropbox(world, late + "/" + Leaf) != null && world.Store.Pairs.VisibleNotice(Id, late) == null, "The folder was not read, or kept its notice, once it could be watched");
        Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "Reading the one folder walked the pair");
    }

    // A synced folder has no watch at its new name: the old name is not deleted, and it is one move once the folder can be watched.
    internal static async Task RenamedWithoutWatch(TestHost world, bool running)
    {
        const string before = "before", after = "after";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, before));
        File.WriteAllText(At(world, before + "/" + Leaf), before);
        await world.Start(); await world.Settle();
        var original = await InDropbox(world, before + "/" + Leaf);
        await world.Stop();
        if (!running) Directory.Move(At(world, before), At(world, after));
        await world.Open();
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start();
            await Refused(world, running ? before : after);
            if (running)
            {
                var walks = world.RepairCount(LogLine.InProgressOutcome);
                Directory.Move(At(world, before), At(world, after));
                await Refused(world, after);
                Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "Renaming the refused folder walked the pair");
            }
            await DeletionsRan(world);
            Check.Require(original != null && await InDropbox(world, before + "/" + Leaf) == original, "The old name of a folder without a watch counted as deleted");
        }
        Touch(world, after);
        await world.Settle();
        Check.Require((await InDropbox(world, after + "/" + Leaf))?.Id == original!.Id && await InDropbox(world, before) == null, "The folder was not moved once it could be watched");
    }

    // What is moved into a folder without a watch is not reported there: its old name is not deleted, while an ordinary deletion still is.
    internal static async Task MovedIntoUnwatched(TestHost world, MovedItem change, bool running)
    {
        const string into = "into", source = "source", inner = source + "/" + Leaf;
        await world.Open(); await world.Add(Id);
        foreach (var name in new[] { into, source }) Directory.CreateDirectory(At(world, name));
        if (change == MovedItem.File) Directory.Delete(At(world, source));
        var (old, target) = change switch { MovedItem.File => (Leaf, into + "/" + Leaf), MovedItem.Folder => (inner, into + "/" + inner), _ => (inner, into + "/" + Leaf) };
        File.WriteAllText(At(world, old), old);
        await world.Start(); await world.Settle();
        var original = await InDropbox(world, old);
        await world.Stop();
        void Move()
        {
            if (change == MovedItem.Folder) { Directory.Move(At(world, source), At(world, into + "/" + source)); return; }
            File.Move(At(world, old), At(world, target));
            if (change == MovedItem.FileOfDeletedFolder) Directory.Delete(At(world, source));
        }
        if (!running) Move();
        await world.Open();
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start();
            await Refused(world, into);
            var walks = world.RepairCount(LogLine.InProgressOutcome);
            if (running) Move();
            await DeletionsRan(world);
            Check.Require(original != null && await InDropbox(world, old) == original, "What moved into a folder without a watch counted as deleted");
            Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "The move walked the pair");
        }
        Touch(world, into);
        await Until("the moved file arrives", async () => (await InDropbox(world, target))?.Hash == original!.Hash);
        if (change == MovedItem.FileOfDeletedFolder) return; // Its folder is kept in Dropbox for the file that waits there, so it comes back.
        await world.Settle();
        Check.Require((await InDropbox(world, target))?.Id == original!.Id && await InDropbox(world, old) == null, "The item was not moved once its new place could be read");
    }

    internal enum MovedItem { File, Folder, FileOfDeletedFolder }

    // The pair's own folder is not one folder among others: without its watch nothing is observed.
    internal static async Task RefusedRoot(TestHost world)
    {
        await world.Open(); await world.Add(Id);
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var lost = false;
        observer.ObservationLost += (_, _, _) => lost = true;
        using var limit = new WatchLimit(world, left: 0);
        try { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { } }
        catch (IOException) when (lost) { return; }
        throw new InvalidDataException("The pair went on without a watch of its own folder");
    }

    // Detaching closes the queue under a running walk.
    internal static async Task ClosedQueue(TestHost world)
    {
        await world.Open(); await world.Add(Id);
        foreach (var name in new[] { "first", "second" }) Directory.CreateDirectory(At(world, name));
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load() with { StoreBatchRows = 1 }, world.Disk.Files);
        try { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) observer.Detach(Id); }
        catch (IOException) { return; }
        throw new InvalidDataException("The walk went on after its queue was closed");
    }

    // A folder is moved while the app is closed to a place that does not let its facts be read: nothing there shows which folder it is.
    internal static async Task MovedWithoutFacts(TestHost world)
    {
        const string before = "before", closed = "closed", after = closed + "/after";
        await world.Open(); await world.Add(Id);
        foreach (var name in new[] { before, closed }) Directory.CreateDirectory(At(world, name));
        File.WriteAllText(At(world, before + "/" + Leaf), before);
        await world.Start(); await world.Settle();
        var original = await InDropbox(world, before + "/" + Leaf);
        await world.Stop();
        Directory.Move(At(world, before), At(world, after));
        await world.Open();
        await WithoutFacts(world, closed, after, async () => {
            await world.Start();
            await Refused(world, after);
            await DeletionsRan(world);
            Check.Require(original != null && await InDropbox(world, before + "/" + Leaf) == original, "The old name of a folder without facts counted as deleted");
        });
        Touch(world, after);
        await world.Settle();
        Check.Require((await InDropbox(world, after + "/" + Leaf))?.Id == original!.Id && await InDropbox(world, before) == null, "The folder was not moved once its facts could be read");
    }

    // The same while the pair runs, and a known folder whose facts are refused later.
    internal static async Task RefusedFacts(TestHost world)
    {
        const string before = "before", after = "after";
        await world.Open(); await world.Add(Id);
        var pair = world.Definition(Id);
        var store = world.Store.Observed;
        Directory.CreateDirectory(At(world, before));
        File.WriteAllText(At(world, before + "/" + Leaf), before);
        LocalSeen Seen(string path) => new(path, world.Disk.Files.Read(pair, path));
        ItemRow? Row(string path) => world.Store.Pairs.Find(Id, PathNames.Key(path));
        var folder = Seen(before);
        // Linux limits.h NAME_MAX is 255 bytes: the lookup of a longer name fails, which is no proof that nothing is there.
        string refused = new('x', 256), known = new('y', 256);
        await store.ApplyLocalAsync(Id, [folder, Seen(before + "/" + Leaf), new(known, folder.Facts! with { FileId = folder.Facts.FileId + 1 })], null, default);
        Task Record(params (string, bool)[] paths) => ObservationRecorder.ApplyAsync(store, SettingsParser.Load().StoreBatchRows, pair,
            new(pair, DriveType.Fixed), paths, new(1, 1), world.Disk.Files, path => throw new InvalidDataException("Listed " + path), default);

        await Record((known, false));
        Check.Require(Row(known)?.Local is { IsFolder: true, Size: < 0 } local && local.FileId == folder.Facts.FileId + 1, "A failed lookup forgot which folder it was");

        Directory.Move(At(world, before), At(world, after));
        await Record((before, false), (refused, true));
        Check.Require(Row(before)?.Local is { IsFolder: true, Size: < 0 } old && old.FileId == folder.Facts.FileId && Row(before + "/" + Leaf)?.Local != null,
            "A folder gone beside an arrival without facts counted as deleted");

        await Record((after, false));
        Check.Require(Row(before) is not { Local: not null } && Row(after)?.Local == folder.Facts, "The folder kept its old name after it was found at the new one");
    }

    // Another folder took the place of a synced one while its facts are refused. Its file has the name of an old one, which it replaces.
    internal static async Task ReplacedWithoutFacts(TestHost world)
    {
        const string closed = "closed", folder = closed + "/folder", same = folder + "/" + Leaf, left = folder + "/left", changed = "another content";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, folder));
        foreach (var file in new[] { same, left }) File.WriteAllText(At(world, file), Leaf);
        await world.Start(); await world.Settle();
        RemoteFacts? original = await InDropbox(world, same), kept = await InDropbox(world, left);
        await world.Stop();
        // Moved, not deleted: a deleted folder's number could be given to the new one.
        Directory.Move(At(world, folder), Path.Combine(world.Disk.Root, "replaced"));
        Directory.CreateDirectory(At(world, folder));
        File.WriteAllText(At(world, same), changed);
        await world.Open();
        await WithoutFacts(world, closed, folder, async () => {
            await world.Start();
            await Refused(world, folder);
            await DeletionsRan(world);
            Check.Require(original != null && kept != null && await InDropbox(world, same) == original && await InDropbox(world, left) == kept,
                "What a folder without facts held counted as deleted");
        });
        Touch(world, folder);
        await world.Settle();
        Check.Require(await InDropbox(world, same) is { } sent && sent.Id == original!.Id && sent.Size == changed.Length, "The file of the new folder was not sent, or the old one was deleted for it");
        Check.Require(await InDropbox(world, left) == null, "A file of the folder that was taken away was taken for one of the new folder");
    }

    // While a folder that was unread is listed, and after a listing that ends in the middle, the store holds the folder as unread with its new number.
    internal static async Task ReadAgain(TestHost world, bool arrival)
    {
        const string folder = "folder", inner = folder + "/inner", old = folder + "/old";
        await world.Open(); await world.Add(Id);
        var pair = world.Definition(Id);
        var store = world.Store.Observed;
        Directory.CreateDirectory(At(world, inner));
        LocalFacts now = world.Disk.Files.Read(pair, folder)!, before = now with { FileId = long.MaxValue };
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(Id, PathNames.Key(path))?.Local;
        void RequireUnread(string when) =>
            Check.Require(Stored(folder) is { IsFolder: true, Size: < 0 } unread && unread.FileId == now.FileId, "The folder was not unread with its new number " + when);
        // One row in each write, so what was listed before the end is stored.
        Task Record(Func<string, bool> watch) => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), [(folder, arrival)], new(1, 1), world.Disk.Files, watch, default);
        await store.ApplyLocalAsync(Id, [new(folder, before), new(old, new(false, long.MaxValue - 1, 1, 1))], null, default);
        await store.ApplyLocalAsync(Id, [new(folder, LocalFacts.Unread(true, listedId: before.FileId))], null, default);

        var ended = false;
        try
        {
            await Record(path => {
                if (path != folder) throw new IOException(path);
                RequireUnread("while it was listed");
                Check.Require(Stored(old) == null, "The old folder's file was still stored when the new folder was listed");
                return true;
            });
        }
        catch (IOException e) when (e.Message == inner) { ended = true; }
        Check.Require(ended && Stored(inner) != null, "The listing did not end in the middle");
        RequireUnread("after a listing that ended in the middle");

        await Record(_ => false);
        RequireUnread("after a refused listing");

        await Record(_ => true);
        Check.Require(Stored(folder) == now && Stored(inner) is { Size: >= 0 }, "The folder was not read after its listing succeeded");
    }

    private static string At(TestHost world, string path) => Path.Combine(world.Parent, path);
    // Reported by the folder above it, as any change of the folder itself.
    private static void Touch(TestHost world, string folder) => Directory.SetLastWriteTimeUtc(At(world, folder), DateTime.UtcNow);
    private static async Task<RemoteFacts?> InDropbox(TestHost world, string path) =>
        (await world.Accounts[Id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(Id).RemoteRoot, path), default)).Facts;

    // An unread row keeps a retry deadline, so a pair that has one never settles: wait for the outcome itself.
    private static Task Until(string outcome, Func<Task<bool>> reached) => StageLimit.Run(outcome, async ct => {
        while (!await reached()) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
    });

    private static Task Refused(TestHost world, string folder) => Until("notice of " + folder, () => Task.FromResult(
        world.Store.Pairs.Find(Id, PathNames.Key(folder))?.Local is { IsFolder: true, Size: < 0 } && world.Store.Pairs.VisibleNotice(Id, folder) != null));

    // Runs while no name in the closed folder can be looked up, item among them.
    private static async Task WithoutFacts(TestHost world, string closed, string item, Func<Task> run)
    {
        var rights = File.GetUnixFileMode(At(world, closed));
        // path_resolution(7): without search permission a folder still lists its names, but no name in it can be looked up.
        File.SetUnixFileMode(At(world, closed), UnixFileMode.UserRead);
        try
        {
            try { LocalInventory.Read(At(world, item)); throw new InvalidDataException("The fixture's storage ignores permissions"); }
            catch (UnauthorizedAccessException) { }
            var pair = world.Definition(Id);
            var listed = false;
            await foreach (var batch in LocalInventory.Walk(pair, new(pair, DriveType.Fixed), null, static (_, name, _, _) => Task.FromResult(name),
                static _ => true, SettingsParser.Load().StoreBatchRows, default))
                listed |= batch.Seen.Any(row => row.Path == item && row.Facts is { IsFolder: true, Size: < 0 });
            Check.Require(listed, "One refused look-up ended the listing of its folder");
            await run();
        }
        finally { File.SetUnixFileMode(At(world, closed), rights); }
    }

    // A later deletion reached Dropbox, so one that was wrongly due before it has too.
    private static async Task DeletionsRan(TestHost world)
    {
        const string mark = "mark";
        File.WriteAllText(At(world, mark), mark);
        await Until("mark sent", async () => await InDropbox(world, mark) != null);
        File.Delete(At(world, mark));
        await Until("mark deleted", async () => await InDropbox(world, mark) == null);
    }

    /// <summary>Uses up this app's inotify watches, except for a number left free, until disposed.</summary>
    private sealed class WatchLimit : IDisposable
    {
        // The lowest limit the kernel sets (fs/notify/inotify/inotify_user.c), so each queue takes at least that many.
        private const int Files = 8192;
        private const int NoSpace = 28; // asm-generic/errno-base.h ENOSPC: the limit of watches is reached.
        private const uint DeleteSelf = 0x400; // linux/inotify.h
        [DllImport("libc", SetLastError = true)] private static extern int inotify_init1(int flags);
        [DllImport("libc", SetLastError = true)] private static extern int inotify_add_watch(SafeFileHandle fd, string path, uint mask);
        [DllImport("libc", SetLastError = true)] private static extern int inotify_rm_watch(SafeFileHandle fd, int wd);
        private readonly List<SafeFileHandle> queues = [];

        internal WatchLimit(TestHost world, int left)
        {
            var folder = Directory.CreateDirectory(Path.Combine(world.Disk.State, "watched")).FullName;
            var files = Enumerable.Range(0, Files).Select(n => Path.Combine(folder, n.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            foreach (var file in files) File.WriteAllBytes(file, []);
            try
            {
                var taken = new Stack<(SafeFileHandle Queue, int Watch)>();
                while (Fill(files, taken)) { }
                for (; left > 0; left--)
                {
                    var (queue, watch) = taken.Pop();
                    if (inotify_rm_watch(queue, watch) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            catch { Dispose(); throw; }
        }

        // False once the limit is reached.
        private bool Fill(string[] files, Stack<(SafeFileHandle, int)> taken)
        {
            var raw = inotify_init1(0);
            if (raw < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "No queue left before the limit of watches was reached");
            var queue = new SafeFileHandle((IntPtr)raw, true);
            queues.Add(queue);
            foreach (var file in files)
            {
                var watch = inotify_add_watch(queue, file, DeleteSelf);
                if (watch >= 0) { taken.Push((queue, watch)); continue; }
                var error = Marshal.GetLastPInvokeError();
                return error == NoSpace ? false : throw new Win32Exception(error);
            }
            return true;
        }

        public void Dispose() { foreach (var queue in queues) queue.Dispose(); }
    }
}
