using System.Reflection;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder is moved or replaced on the PC while its pair is busy with a download: after every write of the reader Dropbox still holds each file.</summary>
internal static class HalfListedCheck
{
    private static readonly string[] Names = ["a", "b", "c"];

    public static Task Run() => Check.All(
        new("online-only folder moved, one file edited in Dropbox", () => Busy("new", edited: true, online: true)),
        new("folder moved, one file edited in Dropbox", () => Busy("new", edited: true, online: false)),
        new("folder replaced", () => Busy("old", edited: false, online: false)),
        new("folder moved", () => Busy("new", edited: false, online: false)));

    // The download keeps the loop in one turn, so its next turns decide with the journal position from before the change.
    private static async Task Busy(string place, bool edited, bool online)
    {
        var clock = new FakeTimeProvider(); var turns = new TurnClock(clock);
        using var pc = new PcUser(turns);
        if (online && !PlaceholdersChecks.RegistrationAvailable(pc.Root, nameof(HalfListedCheck))) return;
        var (pair, cloud) = await RepairChecks.Bound(pc, clock);
        pair = pair with { Id = ResourceNames.NewId(), };
        string Remote(string name) => pair.RemoteRoot + "/" + name;
        cloud.User.CreateFolder(Remote("old"));
        var ids = Names.ToDictionary(name => name, name => cloud.User.Create(Remote("old/" + name), [1]).Id);

        using var stop = new CancellationTokenSource(Check.HangLimit); var ct = stop.Token;
        await using var db = await RepairChecks.Stored(pc, pair, clock);
        var done = new System.Collections.Concurrent.ConcurrentQueue<string>();
        string? lost = null; var armed = false;
        // Every file of the folder is in Dropbox under one of its names; the edited one with its last content.
        void Kept(string when)
        {
            var held = cloud.Snapshot(pair.RemoteRoot).Entries.Where(e => e.Facts is { IsFolder: false }).ToLookup(e => e.Facts!.Id, e => e.Facts!.Size);
            foreach (var name in Names)
                if (!held[ids[name]].Contains(edited && name == "c" && Volatile.Read(ref armed) ? 2 : 1)) Interlocked.CompareExchange(ref lost, $"{name} was not in Dropbox {when}", null);
        }
        var log = new RepairChecks.Log(line => { if (line.Split(LogLine.FieldSeparator) is ["Effect", var op, var path, ..]) { done.Enqueue($"{op} {path}"); Kept($"after {op} {path}"); } });
        var store = DispatchProxy.Create<IObservedStore, RenamedFolderCheck.AfterWrite>(); var writes = (RenamedFolderCheck.AfterWrite)(object)store;
        writes.Store = db.Observed; writes.Written = _ => Task.CompletedTask;
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, store, log, SettingsParser.Load() with { StoreBatchRows = 1 });
        var reader = DispatchProxy.Create<IRemoteReader, Versions>(); ((Versions)(object)reader).Cloud = cloud;
        var root = online ? new SyncRoot(pair, log) : null;
        var loop = new PairLoop(pair, db, volume, pc.Files, _ => new((reader, cloud)), SettingsParser.Load(), log, turns, root == null ? null : () => root.State(true), root == null ? null : root.SetBound);
        if (root != null) root.Entry = loop;
        var work = Task.WhenAll(loop.RunAsync(ct), volume.RunAsync(ct));
        async Task Until(Func<bool> done) { while (!done()) { ct.ThrowIfCancellationRequested(); if (work.IsCompleted) await work; await Task.Yield(); } }
        ItemRow? Row(string path) => db.Pairs.Find(pair.Id, PathNames.Key(path));
        try
        {
            await Until(() => RepairChecks.Quiet(loop, db, pair, ct) && Names.All(name => Row("old/" + name)?.Base != null));
            if (online) { loop.Pin("old", pinned: false); await Until(() => RepairChecks.Quiet(loop, db, pair, ct) && Names.All(name => LocalFacts.IsPointer(Row("old/" + name)!.Local))); }
            var downloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // A new file: a download over a file on the PC would renew the journal position.
            ((Versions)(object)reader).Before = () => { downloading.TrySetResult(); finish.Task.WaitAsync(ct).GetAwaiter().GetResult(); };
            cloud.User.Create(Remote("busy"), [9]);
            await downloading.Task.WaitAsync(ct);
            // The file that Dropbox changed goes along with its folder.
            if (edited) { cloud.User.Edit(Remote("old/c"), [2, 3]); await Until(() => Row("old/c")?.Remote?.Size == 2); }
            // Records of other programs can lie before the loop's position; until the reader has passed it, every deletion waits anyway.
            await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct);
            Volatile.Write(ref armed, true); done.Clear();
            var points = 0;
            writes.Written = async _ =>
            {
                points++; ((Versions)(object)reader).Before = null; finish.TrySetResult();
                // The first can be the turn that ends the download; the others start and end after it.
                for (var i = 0; i < 3; i++) { var last = turns.Count; loop.Signal(); await Until(() => turns.Count > last); }
                Kept($"after write {points}");
            };
            if (place == "old")
            {
                Directory.CreateDirectory(pc.At("other")); foreach (var name in Names) File.WriteAllBytes(pc.At("other/" + name), [1]);
                // Both moves precede observation here. If the reader sees the gap, Dropbox files can be deleted and uploaded again with new histories.
                var afterMove = writes.Written;
                writes.Written = _ =>
                {
                    writes.Written = afterMove;
                    Kept("after the attribute change");
                    Directory.Move(pc.At("pair/old"), pc.At("aside")); Directory.Move(pc.At("other"), pc.At("pair/old"));
                    return Task.CompletedTask;
                };
                var old = pc.At("pair/old");
                File.SetAttributes(old, File.GetAttributes(old) ^ FileAttributes.NotContentIndexed);
                await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct);
            }
            else Directory.Move(pc.At("pair/old"), pc.At("pair/new"));
            await volume.ReachedAsync(pair.Id, volume.Head()).WaitAsync(ct);
            Check.Require(points > 0, "The reader wrote nothing of the change");
            writes.Written = _ => Task.CompletedTask;
            string? At(string name) => cloud.Snapshot(pair.RemoteRoot).Entries.SingleOrDefault(e => e.Facts?.Id == ids[name])?.Path;
            string State() => $"{points} writes, done [{string.Join(", ", done)}], PC [{string.Join(", ", PcUser.Local(pair.LocalRoot).Select(e => $"{e.Path}:{e.Access}:{e.Bytes?.Length}"))}], " +
                $"Dropbox [{string.Join(", ", cloud.Snapshot(pair.RemoteRoot).Entries.Select(e => $"{e.Path}:{e.Facts!.Id}:{e.Facts.Size}"))}], notices [{string.Join(", ", db.Notices.NoticesAsync(pair.Id, default).ToBlockingEnumerable().Select(n => n.Path + " " + n.Error))}]";
            // Every file keeps its number at the new name; the edit is there in Dropbox and arrives on the PC.
            bool Settled() => Names.All(name => At(name) == Remote(place + "/" + name)) &&
                TreeCompare.Remote(cloud, pair.RemoteRoot).Tree.Any(e => e.Path == place + "/c" && (edited ? e.Bytes is [2, 3] : e.Bytes is [1])) && (!edited || Row(place + "/c")?.Local?.Size == 2);
            try
            {
                await Until(() =>
                {
                    if (lost != null || Settled() && RepairChecks.Quiet(loop, db, pair, ct)) return true;
                    clock.AdvanceToNextTimer();
                    return false;
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new TimeoutException("The folder did not settle: " + State()); }
            Console.WriteLine($"{place}, edited {edited}, online-only {online}: {State()}");
            Check.Require(lost == null, lost + ": " + State());
            Check.Require(Names.All(name => File.Exists(pc.At($"pair/{place}/{name}"))), "The PC lost a file of the folder: " + State());
            var onPc = pc.At($"pair/{place}/c"); byte[] content = edited ? [2, 3] : [1];
            if (online)
            {
                // Its attributes and its own record tell the version; reading the file would fetch it.
                using var pointer = LocalNative.Open(onPc, LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
                var (version, resident) = CloudFiles.CfGetPlaceholderInfo(pointer);
                var listed = cloud.Snapshot(pair.RemoteRoot).Entries.Single(e => e.Facts?.Id == ids["c"]).Facts!;
                Check.Require(LocalFacts.IsPointer(LocalStat.Read(onPc)) && resident == 0 && version == (listed.Rev!, listed.Hash!, listed.Size),
                    $"The online-only file was fetched or names another version: {version}, {resident} bytes on the PC, Dropbox has {listed}. " + State());
            }
            else Check.Require(File.ReadAllBytes(onPc).SequenceEqual(content), "The PC does not hold the last content: " + State());
        }
        finally
        {
            writes.Written = _ => Task.CompletedTask; stop.Cancel();
            try { await work; } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            root?.Disconnect();
            if (root != null && SyncRoot.Binding(pair) == true) root.Unregister();
        }
    }

    /// <summary>The account's reader; it gives a version by its revision, as Dropbox does, also when no file has it any more.</summary>
    public class Versions : DispatchProxy
    {
        internal FakeDropbox Cloud = null!;
        internal volatile Action? Before;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IRemoteReader.DownloadAsync)) return method.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
            Before?.Invoke();
            return Task.FromResult(Cloud.OpenRevision((string)args![1]!));
        }
    }

    // The loop reads the time in every turn, also in one that only waits; the store and the check use the inner clock.
    private sealed class TurnClock(FakeTimeProvider inner) : TimeProvider
    {
        private long count;
        internal long Count => Interlocked.Read(ref count);
        public override DateTimeOffset GetUtcNow() { Interlocked.Increment(ref count); return inner.GetUtcNow(); }
        public override long TimestampFrequency => inner.TimestampFrequency;
        public override long GetTimestamp() => inner.GetTimestamp();
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => inner.CreateTimer(callback, state, dueTime, period);
    }
}
