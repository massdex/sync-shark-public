using Android.App;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.TestDoubles;
using static SyncShark.Android.Tests.SharedStorage;

namespace SyncShark.Android.Tests;

/// <summary>Follow one file through the Android watcher, Store, planner and conditional Dropbox delete, and a folder that goes to the bin item by item.</summary>
internal static class MovedFileDeleteTests
{
    private const string Id = "pair", Source = "item", Folder = "child", Destination = Folder + "/" + Source;

    internal enum Boundary { Settled, BeforeMoveReply, PartialFeed, CompetingEdit, EditThenRename, SharedStorageShell, FolderDeletedInDropbox, FolderUnticked }

    internal static async Task Run(Instrumentation runner, Boundary boundary)
    {
        if (boundary is Boundary.FolderDeletedInDropbox or Boundary.FolderUnticked) { await EditedWhileTakenApart(runner.TargetContext!, boundary == Boundary.FolderUnticked); return; }
        using var shared = boundary == Boundary.SharedStorageShell ? new SharedStorage(runner.TargetContext!) : null;
        await using var world = new TestHost(shared ?? runner.TargetContext!);
        await Journey(world, boundary, shared == null ? null : runner);
    }

    // While the first file of a folder goes to the bin, the user edits the other one. A bin that is handed the whole folder takes that edit along, and
    // nobody ever sends it. The edit has to stay: after a deletion in Dropbox it is sent there, and after an untick it is reported.
    private static async Task EditedWhileTakenApart(Context context, bool untick)
    {
        const string a = Folder + "/a", b = Folder + "/b";
        byte[] content = [1], edit = [2, 3];
        await using var world = new TestHost(context);
        string? taken = null, edited = null;
        await world.Open(local: new WatchedBin(world.Disk.Files, path =>
        {
            if (taken != null) return;
            (taken, edited) = (path, path == a ? b : a);
            File.WriteAllBytes(Path.Combine(world.Parent, edited), edit);
        }));
        await world.Add(Id);
        Directory.CreateDirectory(Path.Combine(world.Parent, Folder));
        foreach (var file in new[] { a, b }) File.WriteAllBytes(Path.Combine(world.Parent, file), content);
        await world.Start();
        await world.Settle();
        var (cloud, root) = (world.Accounts[Id], world.Definition(Id).RemoteRoot);
        async Task<RemoteFacts?> InDropbox(string path) => (await cloud.ReadOneAsync(PathNames.Child(root, path), default)).Facts;
        Check.Require(taken == null && await InDropbox(a) != null && await InDropbox(b) != null, "The folder was not synced first");

        if (untick) await world.Save(Id, Folder, FolderStateChange.DropboxOnly);
        else cloud.User.Delete(PathNames.Child(root, Folder));
        await StageLimit.Run("the folder is taken apart", async token => {
            while (untick ? world.Definition(Id).Rules.Removals.Count != 0 : edited == null || (await InDropbox(edited))?.Size != edit.Length)
            {
                token.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        });
        await world.Settle();

        Check.Require(taken is a or b && !File.Exists(Path.Combine(world.Parent, taken)), $"The bin was given {taken}, not one file, or that file stayed");
        Check.Require(File.ReadAllBytes(Path.Combine(world.Parent, edited!)).SequenceEqual(edit), $"The edit of {edited} left the phone unsent");
        Check.Require(untick ? await InDropbox(a) != null && await InDropbox(b) != null && world.Store.Pairs.Find(Id, PathNames.Key(Folder))?.LastError == nameof(TextKey.FailRemovalLeftItems)
            : await InDropbox(taken!) == null, "Dropbox lost a kept file or got a deleted one back, or the edit that stayed is not reported");
    }

    /// <summary>The phone's own files and bin; <paramref name="taking"/> is what the user does when the bin is given an item.</summary>
    private sealed class WatchedBin(ILocalFiles files, Action<string> taking) : PortableNames(files), ILocalFiles
    {
        private readonly ILocalFiles phone = files;
        bool ILocalFiles.TakesFoldersApart => phone.TakesFoldersApart;
        Task ILocalFiles.RecycleEmptied(PairDef pair, string path, LocalFacts expected, CancellationToken ct) => phone.RecycleEmptied(pair, path, expected, ct);
        Task<(string Entry, string Path)?> ILocalFiles.Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash)
        {
            taking(path);
            return phone.Recycle(pair, path, expected, ct, newHash);
        }
    }

    private static async Task Journey(TestHost world, Boundary boundary, Instrumentation? shell)
    {
        byte[] content = [1], edit = [2, 3];
        var cloud = new FakeDropbox(TimeProvider.System);
        bool holdReply = boundary is Boundary.BeforeMoveReply or Boundary.PartialFeed;
        var writer = new MoveDeleteWriter(cloud, holdReply);
        var reader = new MoveFeedReader(cloud);
        await world.Open(provider: _ => (reader, writer)); await world.Add(Id, account: cloud);
        var source = Path.Combine(world.Parent, Source);
        long? originalInode = null;
        if (shell == null)
        {
            await SeedSource(world, source, content, boundary);
            Directory.CreateDirectory(Path.Combine(world.Parent, Folder));
            await world.Settle();
        }
        else originalInode = await PrepareSharedMove(world, shell, content);
        var root = world.Definition(Id).RemoteRoot;
        var target = Path.Combine(world.Parent, Destination);
        var original = (await cloud.ReadOneAsync(PathNames.Child(root, Source), default)).Facts!;
        // Relocate retains the fake's revision. Edit identical bytes under its move lock to supply a new revision.
        cloud.BeforeMove = from => cloud.User.Edit(from, content, original.Modified);
        if (boundary == Boundary.PartialFeed) reader.HoldAfter = PathNames.Child(root, Source);
        writer.Destination = PathNames.Child(root, Destination);
        if (shell == null) File.Move(source, target);
        else await Execute(shell, world.Parent, $"mv {Source} {Destination} && test ! -e {Source}");
        RemoteFacts moved;
        RemoteFacts? winner = null;
        try
        {
            await writer.Moved.Task.WaitAsync(Check.HangLimit);
            PairActivitySlot? slot = null;
            if (boundary == Boundary.PartialFeed)
                slot = await reader.Partial.Task.WaitAsync(Check.HangLimit);
            else if (boundary != Boundary.BeforeMoveReply) await world.Settle();
            moved = VerifyMove(world, cloud, root, original, boundary);
            if (boundary == Boundary.CompetingEdit) writer.BeforeDelete = path => winner = cloud.User.Edit(path, edit);
            if (shell == null) await DeleteAndObserve(world, target, writer, reader, moved, slot, holdReply);
            else await DeleteFromShell(world, shell, originalInode!.Value);
        }
        finally { reader.Resume.TrySetResult(); writer.Release.TrySetResult(); }
        await world.Settle();
        await world.Stop();
        VerifyDelete(world, cloud, root, moved, writer, winner, edit, boundary);
        // File.Exists can still see the same stale upper name even after a successful forced getattr.
        if (shell != null) await ExecuteLower(shell, world.Parent, $"test ! -e {Destination} && test ! -e {Source}");
    }

    private static async Task<long> PrepareSharedMove(TestHost world, Instrumentation runner, byte[] content)
    {
        const string alias = "before";
        await Execute(runner, world.Parent, $"test $(id -u) != {(global::Android.OS.Process.MyUid())} && printf seed > {alias}");
        Check.Require(await File.ReadAllTextAsync(Path.Combine(world.Parent, alias)) == "seed", "Shared seed not visible");
        await world.Start();
        await world.Settle();
        var pair = world.Definition(Id);
        var initial = world.Store.Pairs.Find(Id, PathNames.Key(alias))!.Base!;
        await Execute(runner, world.Parent, $"printf '\\001' > {alias}");
        await world.Settle();
        Check.Require((await File.ReadAllBytesAsync(Path.Combine(world.Parent, alias))).SequenceEqual(content), "Shell edit mismatch");
        await Execute(runner, world.Parent, $"mv {alias} {Source} && test ! -e {alias}");
        await world.Settle();
        var renamed = world.Store.Pairs.Find(Id, PathNames.Key(Source))!.Base!;
        var cloud = world.Accounts[Id].Snapshot(pair.RemoteRoot).Entries.Single();
        Check.Require(LocalInventory.Read(pair, alias) == null && cloud.Path == PathNames.Child(pair.RemoteRoot, Source) &&
            initial.LocalFileId is > 0 && renamed.LocalFileId == initial.LocalFileId && initial.RemoteId != null &&
            cloud.Facts is { } facts && facts.Id == initial.RemoteId && renamed.RemoteId == initial.RemoteId && facts.Size == content.Length,
            "Rename lost the edited file identity or left an old name");
        await WatchDestination(world, runner);
        return initial.LocalFileId!.Value;
    }

    private static async Task WatchDestination(TestHost world, Instrumentation runner)
    {
        var before = WatchMarks().ToHashSet();
        await Execute(runner, world.Parent, $"mkdir {Folder}");
        await world.Settle();
        // This is the only directory added to the fixture. Never assume a particular fd or watch number.
        var marks = WatchMarks().Except(before).ToArray();
        Check.Require(marks.Length == 1, "Expected exactly one new destination watch");
    }

    internal static IEnumerable<string> WatchMarks()
    {
        foreach (var file in new DirectoryInfo("/proc/self/fd").EnumerateFiles())
        {
            if (file.LinkTarget != "anon_inode:inotify") continue;
            string[] lines;
            try { lines = File.ReadAllLines("/proc/self/fdinfo/" + file.Name); }
            catch (FileNotFoundException) { continue; } // Closed since it was listed.
            foreach (var line in lines)
                if (line.StartsWith("inotify wd:", StringComparison.Ordinal)) yield return $"fd={file.Name} {line}";
        }
    }

    private static async Task DeleteFromShell(TestHost world, Instrumentation runner, long originalInode)
    {
        var pair = world.Definition(Id);
        var id = world.Store.Pairs.Find(Id, PathNames.Key(Destination))!.Base!.LocalFileId;
        Check.Require(id == originalInode && LocalInventory.Read(pair, Source) == null &&
            LocalInventory.Read(pair, Destination)?.FileId == originalInode,
            "Move left the old name or changed the local identity");
        var observer = world.Observer!;
        // Bypass the emulator's FUSE mount so unlink cannot invalidate the prewarmed upper name.
        await ExecuteLower(runner, world.Parent, $"rm {Destination} && test ! -e {Destination}");
        await observer.ReachedAsync(Id, observer.Head()).WaitAsync(Check.HangLimit);
        Check.Require(world.Store.Pairs.Find(Id, PathNames.Key(Destination)) is not { Local: not null }, "The deleted file was recorded as still there");
    }

    private static async Task DeleteAndObserve(TestHost world, string target, MoveDeleteWriter writer, MoveFeedReader reader,
        RemoteFacts moved, PairActivitySlot? slot, bool holdReply)
    {
        File.Delete(target);
        var observer = world.Observer!;
        await observer.ReachedAsync(Id, observer.Head()).WaitAsync(Check.HangLimit);
        if (!holdReply) return;

        var key = PathNames.Key(Destination);
        Check.Require(world.Store.Pairs.Find(Id, key) is { Local: null, Base: null } && !writer.DeleteStarted,
            "Delete must be recorded before the move reply installs the destination base");
        if (slot != null)
        {
            // Only now can the ordered loop finish the move and take its next snapshot.
            writer.Release.SetResult();
            await RequireRemoteHold(slot);
            var row = world.Store.Pairs.Find(Id, key);
            Check.Require(row is { Local: null } && row.Base?.RemoteRev == moved.Rev &&
                !reader.PlannedDuringPartial && !writer.DeleteStarted,
                "Partial move feed did not hold the recorded delete before planning and submission");
        }
    }

    // The public activity can still show the in-flight scan instead of this loop milestone.
    private static async Task RequireRemoteHold(PairActivitySlot slot)
    {
        using var timeout = new CancellationTokenSource(Check.HangLimit);
        while (true)
        {
            lock (slot) if (slot.Phase is { Kind: PairActivityKind.WaitForObservations, ReadSide: Side.Remote }) return;
            timeout.Token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    private static async Task SeedSource(TestHost world, string source, byte[] content, Boundary boundary)
    {
        if (boundary != Boundary.EditThenRename)
        {
            File.WriteAllBytes(source, content);
            await world.Start(); await world.Settle();
            return;
        }
        var alias = Path.Combine(world.Parent, "before");
        File.WriteAllBytes(alias, [0, 0]);
        await world.Start(); await world.Settle();
        File.WriteAllBytes(alias, content);
        await world.Settle();
        File.Move(alias, source);
        await world.Settle();
    }

    private static void VerifyDelete(TestHost world, FakeDropbox cloud, string root, RemoteFacts moved, MoveDeleteWriter writer,
        RemoteFacts? winner, byte[] edit, Boundary boundary)
    {
        var target = Path.Combine(world.Parent, Destination);
        var source = Path.Combine(world.Parent, Source);
        Check.Require(writer.Deletes.TryPeek(out var call) && call.Item.RemotePath == PathNames.Child(root, Destination) &&
            call.Item.ParentRev == moved.Rev && call.Result == (boundary == Boundary.CompetingEdit ? Outcome.Changed : Outcome.Done),
            $"DeleteRemote not submitted, used the wrong path/revision, or was refused: {call}");
        var entries = cloud.Snapshot(root).Entries;
        Check.Require(entries.Any(e => e.Path == PathNames.Child(root, Folder) && e.Facts?.IsFolder == true), "Destination directory was removed");
        if (boundary == Boundary.CompetingEdit)
            Check.Require(winner != null && winner.Id == moved.Id && winner.Rev != moved.Rev && winner.Hash != moved.Hash &&
                entries.Length == 2 && entries.Any(e => e.Path == PathNames.Child(root, Destination) && e.Facts == winner) &&
                File.ReadAllBytes(target).SequenceEqual(edit), "Refused delete did not preserve and restore the competing version");
        else
        {
            ObserverTraceTests.RequireSequence(world, [LogLine.Effect(nameof(Op.DeleteRemote), Destination, "", nameof(Side.Remote), moved.Size)]);
            Check.Require(entries.Length == 1, "Deleted remote file survived or was restored");
            if (boundary != Boundary.SharedStorageShell)
                Check.Require(!File.Exists(target) && !File.Exists(source), "Deleted local file survived or was restored");
        }
    }

    private static RemoteFacts VerifyMove(TestHost world, FakeDropbox cloud, string root, RemoteFacts original, Boundary boundary)
    {
        var entries = cloud.Snapshot(root).Entries;
        var moved = entries.Single(e => e.Path == PathNames.Child(root, Destination)).Facts!;
        Check.Require(entries.Length == 2 && !entries.Any(e => e.Path == PathNames.Child(root, Source)) &&
            moved.Id == original.Id && moved.Hash == original.Hash && moved.Rev != original.Rev &&
            (boundary is Boundary.BeforeMoveReply or Boundary.PartialFeed || world.Store.Pairs.Find(Id, PathNames.Key(Destination))?.Base?.RemoteRev == moved.Rev),
            "Move did not commit the original Dropbox identity and content at its new revision");
        return moved;
    }
}
