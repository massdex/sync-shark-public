using Android.App;
using Android.Systems;
using SyncShark.Android.Storage;
using static SyncShark.Android.Tests.SharedStorage;

namespace SyncShark.Android.Tests;

/// <summary>Follow one file through the Android watcher, Store, planner and conditional Dropbox delete.</summary>
internal static class MovedFileDeleteTests
{
    private const string Id = "pair", Source = "item", Folder = "child", Destination = Folder + "/" + Source;

    internal enum Boundary { Settled, BeforeMoveReply, PartialFeed, CompetingEdit, EditThenRename, MissingNotification, SharedStorageShell }

    internal static async Task Run(Instrumentation runner, Boundary boundary)
    {
        using var shared = boundary == Boundary.SharedStorageShell ? new SharedStorage(runner.TargetContext!) : null;
        await using var world = new TestHost(shared ?? runner.TargetContext!);
        await Journey(world, boundary, shared == null ? null : runner);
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
            await writer.Moved.Task.WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            PairActivitySlot? slot = null;
            if (boundary == Boundary.PartialFeed)
                slot = await reader.Partial.Task.WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
            else if (boundary != Boundary.BeforeMoveReply) await world.Settle();
            moved = VerifyMove(world, cloud, root, original, boundary);
            if (boundary == Boundary.CompetingEdit) writer.BeforeDelete = path => winner = cloud.User.Edit(path, edit);
            if (boundary == Boundary.MissingNotification)
            {
                await WithoutTerminalWatch(world, cloud, root, target, moved, writer);
                return;
            }
            if (shell == null) await DeleteAndObserve(world, target, writer, reader, moved, slot, holdReply);
            else await DeleteFromShell(world, shell, target, originalInode!.Value);
        }
        finally { reader.Resume.TrySetResult(); writer.Release.TrySetResult(); }
        await world.Settle();
        ObserverTraceTests.RequireSequence(world, [LogLine.Of("Stage", "DecisionEnd", Destination, Id + " decision", nameof(Op.DeleteRemote))]);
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
        using var stat = Os.Lstat(Path.Combine(world.Parent, Folder))!;
        Report(runner, $"destination lstat st_dev={stat.StDev} st_ino={stat.StIno:x}; new watches={marks.Length}");
        foreach (var mark in marks) Report(runner, "destination fdinfo " + mark);
        foreach (var line in File.ReadLines("/proc/self/mountinfo"))
            Report(runner, "app mountinfo " + line);
        Check.Require(marks.Length == 1, "Expected exactly one new destination watch");
    }

    private static IEnumerable<string> WatchMarks()
    {
        foreach (var file in new DirectoryInfo("/proc/self/fd").EnumerateFiles())
        {
            if (file.LinkTarget != "anon_inode:inotify") continue;
            foreach (var line in File.ReadLines("/proc/self/fdinfo/" + file.Name))
                if (line.StartsWith("inotify wd:", StringComparison.Ordinal)) yield return $"fd={file.Name} {line}";
        }
    }

    private static async Task DeleteFromShell(TestHost world, Instrumentation runner, string target, long originalInode)
    {
        var pair = world.Definition(Id);
        var id = world.Store.Pairs.Find(Id, PathNames.Key(Destination))!.Base!.LocalFileId;
        Check.Require(id == originalInode && LocalInventory.Read(pair, Source) == null &&
            LocalInventory.Read(pair, Destination)?.FileId == originalInode,
            "Move left the old name or changed the local identity");
        var observer = world.Observer!;
        var probe = new DeleteTrace(target);
        observer.SetTrace(pair, new(Id, probe, SettingsParser.Load().StoreBatchRows));
        // Bypass the emulator's FUSE mount so unlink cannot invalidate the prewarmed upper name.
        await ExecuteLower(runner, world.Parent, $"rm {Destination} && test ! -e {Destination}");
        await observer.ReachedAsync(Id, observer.Head()).WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        Report(runner, $"Observed Delete={probe.Observed}; first Recorded={probe.Recorded}; lstat after Recorded: {probe.Sample}");
        Check.Require(probe.Observed && probe.Recorded == "Absent", "Expected Observed Delete then first Recorded Absent");
    }

    private sealed class DeleteTrace(string target) : ILog
    {
        internal bool Observed { get; private set; }
        internal string? Recorded { get; private set; }
        internal string? Sample { get; private set; }

        /// <summary>Sample the destination only after the first recorded result following its deletion.</summary>
        public void Line(string text)
        {
            var entry = global::SyncShark.Cli.Shared.RunEvent.Parse(text);
            if (entry.Path != Destination || entry.Detail != Id + " watcher") return;
            if (entry.What == "Observed" && entry.Outcome == "Delete") Observed = true;
            if (!Observed || Recorded != null || entry.What != "Recorded") return;
            Recorded = entry.Outcome;
            // Never prime the lookup before the recorder's own read. This is a separate post-commit sample.
            try
            {
                using var stat = Os.Lstat(target)!;
                Sample = $"success errno=n/a st_dev={stat.StDev} st_ino={stat.StIno:x}";
            }
            catch (ErrnoException error) { Sample = $"failed errno={error.Errno}"; }
        }
    }

    private static async Task DeleteAndObserve(TestHost world, string target, MoveDeleteWriter writer, MoveFeedReader reader,
        RemoteFacts moved, PairActivitySlot? slot, bool holdReply)
    {
        File.Delete(target);
        var observer = world.Observer!;
        await observer.ReachedAsync(Id, observer.Head()).WaitAsync(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
        ObserverTraceTests.RequireSequence(world, [LogLine.Of("Stage", "Observed", Destination, Id + " watcher", "Delete"),
            LogLine.Of("Stage", "Recorded", Destination, Id + " watcher", "Absent")]);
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

    private static async Task WithoutTerminalWatch(TestHost world, FakeDropbox cloud, string root, string target,
        RemoteFacts moved, MoveDeleteWriter writer)
    {
        // Detach only after all move evidence settled. Keep the engine running; no restart walk may heal the control.
        world.Observer!.Detach(Id);
        File.Delete(target);
        Check.Require(world.Store.Pairs.Find(Id, PathNames.Key(Destination))?.Local != null && writer.Deletes.IsEmpty &&
            (await cloud.ReadOneAsync(PathNames.Child(root, Destination), default)).Facts == moved,
            "Without the terminal watch, the destination row and remote file should remain");
    }

    // The public activity can still show the in-flight scan instead of this loop milestone.
    private static async Task RequireRemoteHold(PairActivitySlot slot)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(EngineSettings.QuietSeconds));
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
