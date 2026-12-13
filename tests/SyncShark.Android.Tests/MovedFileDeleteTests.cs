namespace SyncShark.Android.Tests;

/// <summary>Follow one file through the Android watcher, Store, planner and conditional Dropbox delete.</summary>
internal static class MovedFileDeleteTests
{
    private const string Id = "pair", Source = "item", Folder = "child", Destination = Folder + "/" + Source;

    internal enum Boundary { Settled, BeforeMoveReply, PartialFeed, CompetingEdit, EditThenRename, MissingNotification }

    internal static async Task Run(TestHost world, Boundary boundary)
    {
        byte[] content = [1], edit = [2, 3];
        var cloud = new FakeDropbox(TimeProvider.System);
        bool holdReply = boundary is Boundary.BeforeMoveReply or Boundary.PartialFeed;
        var writer = new MoveDeleteWriter(cloud, holdReply);
        var reader = new MoveFeedReader(cloud);
        await world.Open(provider: _ => (reader, writer)); await world.Add(Id, account: cloud);
        var source = Path.Combine(world.Parent, Source);
        await SeedSource(world, source, content, boundary);
        // Created after startup: the real watcher must install a child watch without a restart.
        Directory.CreateDirectory(Path.Combine(world.Parent, Folder));
        await world.Settle();
        var root = world.Definition(Id).RemoteRoot;
        var target = Path.Combine(world.Parent, Destination);
        var original = (await cloud.ReadOneAsync(PathNames.Child(root, Source), default)).Facts!;
        // Relocate retains the fake's revision. Edit identical bytes under its move lock to supply a new revision.
        cloud.BeforeMove = from => cloud.User.Edit(from, content, original.Modified);
        if (boundary == Boundary.PartialFeed) reader.HoldAfter = PathNames.Child(root, Source);
        writer.Destination = PathNames.Child(root, Destination);
        File.Move(source, target);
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
            await DeleteAndObserve(world, target, writer, reader, moved, slot, holdReply);
        }
        finally { reader.Resume.TrySetResult(); writer.Release.TrySetResult(); }
        await world.Settle();
        ObserverTraceTests.RequireSequence(world, [LogLine.Of("Stage", "DecisionEnd", Destination, Id + " decision", nameof(Op.DeleteRemote))]);
        await world.Stop();
        VerifyDelete(world, cloud, root, moved, writer, winner, edit, boundary);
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
            Check.Require(entries.Length == 1 && !File.Exists(target) && !File.Exists(source), "Deleted file survived or was restored");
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
