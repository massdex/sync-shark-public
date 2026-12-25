using System.Security.AccessControl;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder that syncs again and cannot be scanned on the PC is skipped with its notice: the rest of the pair syncs, and the folder syncs once it can be read.</summary>
internal static class RefusedRangeCheck
{
    private const string Above = "closed", Folder = Above + "/again";

    public static Task Run() => Check.All([new(nameof(FolderAboveUnseen), FolderAboveUnseen), new(nameof(FolderAboveSeen), FolderAboveSeen),
        new(nameof(FolderItself), FolderItself), new(nameof(PlaceGoesBack), PlaceGoesBack), new(nameof(JournalUnreadOnce), JournalUnreadOnce), new(nameof(PairRootRefused), PairRootRefused)]);

    // Nothing told the pair that the folder above cannot be opened: only the scan finds out.
    private static Task FolderAboveUnseen() => Refused(Above, false);
    // The change journal told it: the folder above is unread too, and has tries of its own that scan nothing.
    private static Task FolderAboveSeen() => Refused(Above, true);
    // The folder that syncs again cannot be opened itself, while the folder above lists it. Its number is all by which the journal finds it later.
    private static Task FolderItself() => Refused(Folder, false);

    // The folder, or the one above it, cannot be opened. One scan finds that out; however much time passes, only a Retry or a new start of the pair scans again. Meanwhile
    // unrelated files sync on both sides.
    private static async Task Refused(string refused, bool seen)
    {
        await using var f = await Opened.Open(refused, seen);
        async Task Skipped(int scans, string after)
        {
            await f.Comes($"the folder was skipped after {after}", () => f.scans >= scans && f.Row?.Tries > 0);
            PressedRetryCheck.PassMonth(f.clock); f.Change(after);
            await f.Comes($"later changes synced after {after}", () => f.Synced(after));
            Check.Require(f.scans == scans && f.reader.Calls[nameof(f.reader.ListAsync)] == scans, $"After {after} and a month the refused folder had {f.scans} scans and {f.reader.Calls[nameof(f.reader.ListAsync)]} Dropbox listings, not {scans}");
        }
        using (f.refusal)
        {
            await Skipped(1, "start");
            Check.Require(f.Loop.Status.ObservationAttached && f.sessions == 1, "The refused folder ended the session of the pair");
            Check.Require((await f.db.Pairs.RetryAsync(f.pair.Id, Folder, default)).Unread != null, "The notice of the refused folder offered no Retry");
            f.Loop.Signal(); // The due row alone brings its scan, also without the press.
            await Skipped(2, "Retry");
            await f.Restart();
            await Skipped(3, "restart");
            Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: false }] && f.db.Pairs.VisibleNotice(f.pair.Id, Folder)?.LastError == nameof(TextKey.FailLocalUnreadable),
                "The refused folder counts as scanned or has no notice");
            Check.Require(File.Exists(f.At(Folder + "/pc")) && f.InDropbox(Folder + "/dropbox") && !f.InDropbox(Folder + "/pc"), "Something in the refused folder was synced or deleted");
        }
        await f.Comes("the folder synced once a change let it be read", () => f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0);
        Check.Require(f.InDropbox(Folder + "/pc") && File.Exists(f.At(Folder + "/dropbox")) && f.db.Pairs.VisibleNotice(f.pair.Id, Folder) == null,
            "The folder did not sync, or kept its notice, after it could be read again");
    }

    // The observer records changes while the folder is scanned. The unread state is older than those, so the stored place in the journal goes back to where
    // the scan began: after a stop right then, the changes are read again.
    private static async Task PlaceGoesBack()
    {
        await using var f = await Scanned.Open();
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], new JournalPosition(0, 5), default);
        var rights = AclFixture.Deny(f.pc.At("pair/" + Above), (uint)FileSystemRights.ListDirectory);
        RepairResult result;
        try { result = await f.Scan(); } finally { AclFixture.Restore(f.pc.At("pair/" + Above), rights); }
        Check.Require(result is { LocalComplete: false, RemoteComplete: true, Unread: true } && f.Unread, $"The refused folder is not stored as unread: {result}");
        var place = await f.db.Observed.LocalCursorAsync(f.pair.Id, default);
        Check.Require(result.LocalStart == new JournalPosition(0, 0) && place == result.LocalStart, $"The scan began at {result.LocalStart}, and the journal goes on from {place}");
    }

    // The end of the change journal cannot be read when the scan begins, and can be read right after: the folder itself was not refused.
    private static async Task JournalUnreadOnce()
    {
        await using var f = await Scanned.Open();
        f.volume.EndUnread = true;
        var result = await f.Scan();
        Check.Require(!f.volume.EndUnread && result is { LocalComplete: false, RemoteComplete: true, Unread: false } && !f.Unread, $"A journal that could not be read was taken for the folder's own failure: {result}");
    }

    /// <summary>One scan of the folder without a loop. The change journal's end can be read again once a scan failed.</summary>
    private sealed class Scanned : IAsyncDisposable
    {
        internal readonly PcUser pc = new();
        internal PairDef pair = null!; internal Db db = null!; internal PairLoopChecks.JournalFree volume = null!;
        private FakeDropbox cloud = null!; private RepairChecks.Log log = null!;
        internal static async Task<Scanned> Open()
        {
            var f = new Scanned();
            (f.pair, f.cloud) = await RepairChecks.Bound(f.pc);
            Directory.CreateDirectory(f.pc.At("pair/" + Folder)); f.cloud.User.CreateFolder("/Parent/" + Above); f.cloud.User.CreateFolder("/Parent/" + Folder);
            f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default); await f.db.Pairs.AddAsync(f.pair, default);
            f.log = new(line => { if (line.Split(LogLine.FieldSeparator) is ["Wait", nameof(TextKey.ReadLocalFailed), ..]) f.volume.EndUnread = false; });
            f.volume = new(new VolumeFeed(Path.GetPathRoot(f.pair.LocalRoot)!, f.db.Observed, f.log), f.db.Observed, _ => { }) { Walks = 1 };
            return f;
        }
        internal bool Unread => db.Pairs.Find(pair.Id, PathNames.Key(Folder))?.Local is { Size: < 0 };
        internal Task<RepairResult> Scan() => Repair.RunAsync(pair, volume, db.Observed, cloud, false, Folder, log, default);
        public async ValueTask DisposeAsync() { await volume.DisposeAsync(); await db.DisposeAsync(); pc.Dispose(); }
    }

    // The pair's own folder is no skipped folder: the session ends and is tried again.
    private static async Task PairRootRefused()
    {
        await using var f = await Opened.Open(refused: "", seen: true);
        using (f.refusal)
        {
            await f.Comes("the session was tried again", () => f.sessions >= 2);
            Check.Require(f.Row?.Local is not { Size: < 0 } && f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: false }], $"A pair folder that cannot be read was taken for the folder's own failure: PC={f.Row?.Local}, first syncs {string.Join(", ", f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs)}, {f.sessions} sessions, {f.scans} scans");
        }
        await f.Comes("the folder synced", () => f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0);
    }

    /// <summary>A pair whose loop and change journal run, with a folder that syncs again and holds one file on each side.</summary>
    private sealed class Opened : RunningPair
    {
        internal PairLoopChecks.Reader reader = null!;
        internal int scans, sessions;

        internal static async Task<Opened> Open(string refused, bool seen)
        {
            var f = new Opened();
            (f.pair, f.cloud) = await RepairChecks.Bound(f.pc, f.clock);
            Directory.CreateDirectory(f.At(Folder)); File.WriteAllBytes(f.At(Folder + "/pc"), [1]);
            f.cloud.User.CreateFolder("/Parent/" + Above); f.cloud.User.CreateFolder("/Parent/" + Folder); f.cloud.User.Create("/Parent/" + Folder + "/dropbox", [2]);
            f.pair = f.pair with { Rules = f.pair.Rules with { FirstSynced = true, FirstSyncs = [new(Folder, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] } };
            f.db = await Db.OpenAsync(f.pc.At("fixture.db"), default, f.clock); await f.db.Pairs.AddAsync(f.pair, default);
            f.log = new(line => { if (line.Split(LogLine.FieldSeparator) is ["Stage", nameof(TextKey.StageRepair), _, _, LogLine.InProgressOutcome]) Interlocked.Increment(ref f.scans); });
            f.Build();
            if (!seen) f.refusal = new(f.At(refused));
            await f.db.Observed.ApplyLocalAsync(f.pair.Id, [], f.volume.Head(), default);
            f.refusal ??= new(f.At(refused));
            await f.db.Observed.ApplyRemoteAsync(f.pair.Id, [], f.cloud.Snapshot(f.pair.RemoteRoot).Cursor, default);
            return f;
        }
        protected override PairLoop NewLoop()
        {
            reader ??= new(cloud);
            return new(pair, db, volume, Convergence.PcUser.Device(), _ => { Interlocked.Increment(ref sessions); return new((reader, cloud)); }, SettingsParser.Load(), log, clock);
        }

        internal string At(string path) => pc.At(path.Length == 0 ? "pair" : "pair/" + path);
        internal ItemRow? Row => db.Pairs.Find(pair.Id, PathNames.Key(Folder));
        internal bool InDropbox(string path) => cloud.ReadOneAsync("/Parent/" + path, default).GetAwaiter().GetResult().Facts != null;
        internal void Change(string name) { File.WriteAllBytes(At(name + "-pc"), [3]); cloud.User.Create($"/Parent/{name}-dropbox", [4]); }
        internal bool Synced(string name) => InDropbox(name + "-pc") && File.Exists(At(name + "-dropbox"));

        internal Rights? refusal;
        internal sealed class Rights(string path) : IDisposable
        {
            private readonly byte[] before = AclFixture.Deny(path, (uint)FileSystemRights.ListDirectory);
            public void Dispose() => AclFixture.Restore(path, before);
        }

        /// <summary>Waits until the loop comes to a state, ending each of its retry waits at once. The first wait starts the loop.</summary>
        internal Task Comes(string awaited, Func<bool> done)
        {
            if (pump == Task.CompletedTask) { pump = volume.RunAsync(stop.Token); running = Task.Run(() => Loop.RunAsync(stop.Token)); }
            return PairLoopChecks.Comes(Loop, clock, stop, Task.WhenAny(running, pump).Unwrap(), awaited, done);
        }
    }
}
