using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Core.Tests.Loop;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Core.Tests.Host;

/// <summary>Moves within sync keep their status; files leaving sync arrive with their contents or stay where they were.</summary>
internal static class OnlineOnlyMoveChecks
{
    private static readonly byte[] Body = [1, 2, 3];
    // What the app log says after the question; the contents are named only when a download ran.
    private const string Passed = "Rename Allowed", Refusal = "Rename Refused", Filled = Passed + ", Contents Done", NotFilled = Refusal + ", Contents Failed";

    public static async Task Run()
    {
        using (var probe = new PcUser())
            if (!PlaceholdersChecks.RegistrationAvailable(probe.Root, nameof(OnlineOnlyMoveChecks))) return;
        await Check.All(
            new(nameof(Leaves), Leaves), new(nameof(Refused), Refused), new(nameof(Passes), Passes), new(nameof(Unknown), Unknown),
            new(nameof(Edited), Edited), new(nameof(Cancelled), Cancelled), new(nameof(SavedRules), SavedRules), new(nameof(OtherAccount), OtherAccount),
            new(nameof(Closing), Closing), new(nameof(Synced), Synced),
            new("PC move", () => TickAfterMove("a", "right/a")),
            new("Dropbox move", () => TickAfterMove("a", "right/a", remote: true)),
            new("PC rename", () => TickAfterMove("a", "left/b")),
            new("Dropbox rename", () => TickAfterMove("a", "left/b", remote: true)),
            new("PC capitals", () => TickAfterMove("a", "left/A")),
            new("Full file move", () => TickAfterMove("full", "right/full", full: true)),
            new("Folder move", () => TickAfterMove("folder", "right/folder", folder: true)),
            new("Label of another revision", () => Sign(v => v with { Rev = "older" }, true)),
            new("Label of another hash", () => Sign(v => v with { Hash = new string('a', 64) }, false)),
            new("Label of another size", () => Sign(v => v with { Size = v.Size + 1 }, false)),
            new("Changed since the look", () => Sign(v => v, false, changed: true)),
            new("Old content after Dropbox delete", () => OldContent(edited: false)),
            new("Old content after Dropbox edit", () => OldContent(edited: true)),
            new("Old content after Dropbox move and delete", () => OldContent(edited: false, moved: true)),
            new("Old content after Dropbox move and edit", () => OldContent(edited: true, moved: true)),
            new("Old content after Dropbox edit of a half-downloaded file", () => OldContent(edited: true, half: true)),
            new(nameof(ClosedFile), ClosedFile), new(nameof(ClosedTree), ClosedTree), new(nameof(LiveTree), LiveTree), new(nameof(FailedFill), FailedFill),
            new("Deleted parent", () => DeletedParent("box/a")), new("Deleted parent offline", () => DeletedParent("box/a", offline: true)),
            new("Deleted grandparents", () => DeletedParent("box/sub/a")), new("Deleted parent after live folder move", () => DeletedParent("box/sub/a", live: true)),
            new("Deleted parent beside moved file", DeletedParentBesideMoved), new("Deleted moved parent with deleted child", DeletedParentMoved),
            new("Deleted parent denied lookup below", DeniedLookupBelow),
            new(nameof(NoRoom), NoRoom), new(nameof(RealDelete), RealDelete), new(nameof(EmptyTree), EmptyTree), new(nameof(DeniedLookup), DeniedLookup),
            new(nameof(SwappedNames), SwappedNames), new(nameof(FileBehindLink), FileBehindLink), new(nameof(TreeBehindLink), TreeBehindLink));
    }

    // The loop never runs, as in a paused pair, and the answer itself deletes nothing in Dropbox.
    private static async Task Leaves()
    {
        await using var f = await Fixture.Open();
        foreach (var (name, target) in new[] { ("a", "out/a"), ("b", "b.skip"), ("c", "skipped/c") })
        {
            f.Cold(name, Body);
            var before = f.Downloads;
            await f.Move(name, target, Filled);
            Check.Require(!File.Exists(f.At(name)) && f.Downloads == before + 1, $"{target} did not arrive after exactly one download");
            f.RequireFull(target, Body);
            Check.Require(f.InDropbox(name), $"The answer for {target} deleted the file in Dropbox");
        }
        // A file without bytes still has to lose its online-only mark.
        f.Cold("empty", []);
        await f.Move("empty", "out/empty", Filled);
        f.RequireFull("out/empty", []);
        await f.RequireAnswers();
    }

    private static async Task Refused()
    {
        await using var f = await Fixture.Open();
        foreach (var (name, broken) in new (string, Func<FileVersion, FileVersion>)[] {
            ("missing-revision", v => v with { Rev = "none" }), ("wrong-hash", v => v with { Hash = new string('a', 64) }), ("cut-short", v => v with { Size = v.Size + 1 }) })
        {
            f.Cold(name, Body, broken);
            await Stays(name);
        }
        foreach (var (name, failure) in new (string, Exception)[] { ("offline", new IOException("offline")), ("disk-full", new Win32Exception(112)) }) // ERROR_DISK_FULL
        {
            f.Cold(name, Body);
            f.Reader.BeforeDownloadAsync = _ => throw failure;
            await Stays(name);
            f.Reader.BeforeDownloadAsync = null;
            await f.Move(name, "out/" + name, Filled);
            f.RequireFull("out/" + name, Body);
        }
        await f.RequireAnswers();
        async Task Stays(string name)
        {
            var before = f.Downloads;
            await f.Move(name, "out/" + name, NotFilled);
            Check.Require(f.Downloads == before + 1, $"{name}: the download was not tried exactly once");
            Check.Require(f.IsCold(name) && !File.Exists(f.At("out/" + name)) && f.InDropbox(name), $"{name}: the refused file did not stay as it was");
        }
    }

    // None of these may cost a download, an opened file or a refusal.
    private static async Task Passes()
    {
        await using var f = await Fixture.Open();
        f.Full("full", Body);
        // Its writer shares it with no reader: a look into it would fail, and the answer would name that error.
        using (File.Open(f.At("full"), FileMode.Open, FileAccess.ReadWrite, FileShare.Delete)) await f.Move("full", "out/full", Passed);
        f.Cold("stays", Body);
        await f.Move("stays", "stayed", Passed);
        Check.Require(f.IsCold("stayed"), "An online-only file that stays in sync was downloaded");
        // Not covered: a whole folder goes as it is. Windows asks about one that is marked, as every synced folder is.
        Directory.CreateDirectory(f.At("folder")); f.Cold("folder/inside", Body); f.Mark("folder", null);
        await f.Move("folder", "out/folder", Passed);
        Check.Require(f.IsCold("out/folder/inside"), "A folder was downloaded");
        // The app itself asks for it there, also once it carries Explorer's mark for what is left out.
        ExplorerMarks.ReconcilePin(f.Pair, "out/folder/inside", f.Id("out/folder/inside"), true, f.Log);
        Check.Require(f.IsMarked("out/folder/inside"), "The file at the left-out place has no excluded mark");
        var (_, filled, held, error) = Actor.LeaveSync(f.Pair, "out/folder/inside", f.Id("out/folder/inside"), () => true, default);
        using (held) Check.Require(filled == true && error == null, $"A marked file at a left-out place was not filled: {error}");
        f.RequireFull("out/folder/inside", Body);
        f.Full("leaves", Body);
        await f.Move("leaves", "../outside", Passed);

        var stage = Path.GetFileName(StageNames.For(f.Pair));
        f.Full("full-2", Body); f.Cold("cold", Body); f.Cold("out/cold", Body); f.Cold(stage, Body);
        using var ended = new CancellationTokenSource(); ended.Cancel();
        foreach (var ct in new[] { CancellationToken.None, ended.Token })
            foreach (var (from, to) in new[] { ("full-2", "out/full-2"), ("cold", "still-synced"), ("out/cold", "out/again"), ("out/cold", "synced"),
                ("cold", "out/" + stage), (stage, "out/x") })
                Check.Require(f.Ask(from, to, ct) is (true, null, false, null), $"{from} to {to} was refused or opened, cancelled {ct.IsCancellationRequested}");
        Check.Require(f.Ask("cold", "out/x", ended.Token) is (false, null, true, OperationCanceledException), "An online-only file left sync although nothing may be downloaded any more");

        // What lies in a bin is not meant, also under an ignored name. Only a pair at the root of a drive has a bin inside.
        var drive = new PathScope(f.Pair with { LocalRoot = Path.GetPathRoot(f.Pair.LocalRoot)! }, DriveType.Fixed);
        var binned = ResourceNames.WindowsBinFolder + "/b.skip";
        Check.Require(drive.Excludes(binned, null, false) && !drive.ExcludesOutsideBin(binned, false) && !drive.ExcludesOutsideBin("a", false) &&
            new[] { "OUT/a", "b.skip", "skipped/c" }.All(path => drive.ExcludesOutsideBin(path, false)), "A bin counts as left out, or a left-out or ignored name does not");
        await f.RequireAnswers();
        Check.Require(f.Downloads == 1 && f.IsCold("cold"), "A move that needs no contents downloaded them");
    }

    // Nothing is known of the file yet, so the move goes on; another file is never filled for it.
    private static async Task Unknown()
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body); f.Cold("other", Body);
        foreach (var (what, name, id) in new[] { ("a missing file", "gone", 1L), ("a missing folder", "none/a", 1L), ("a file in place of a folder", "a/b", 1L), ("another file at the name", "a", f.Id("other")) })
            Check.Require(f.Ask(name, "out/a", default, id) is (true, null, false, not null), $"{what} held the move up or passed without its reason");
        Check.Require(f.Downloads == 0 && f.IsCold("a") && f.IsCold("other"), "A file that was not asked about was downloaded");
    }

    // Between the listing and the opening another program fills the file and changes its size: it is full, and that is enough, also once the move is cancelled.
    // An edit while the file is being filled cannot be put before the answer by any event here; it is tried by hand.
    private static async Task Edited()
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body);
        var edit = -1;
        using var ended = new CancellationTokenSource(); ended.Cancel();
        var (allowed, filled, held, error) = Actor.LeaveSync(f.Pair, "a", f.Id("a"), () => { edit = f.Command("echo more>>\"%SS_TEST_FROM%\"", "a", "a").GetAwaiter().GetResult(); return true; }, ended.Token);
        using (held) Check.Require(allowed && filled == null && held != null && error == null, $"A full edit of another size was refused or downloaded again: {error}");
        Check.Require(edit == 0 && f.Downloads == 1 && new FileInfo(f.At("a")).Length > Body.Length, "The edit was not made, or was lost");
    }

    // The fetch does not end with the move that waits for it: all of it arrives, and the move is refused all the same.
    private static async Task Cancelled()
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body);
        using var stop = new CancellationTokenSource();
        f.Reader.BeforeDownloadAsync = _ => { stop.Cancel(); return Task.CompletedTask; };
        Check.Require(f.Ask("a", "out/a", stop.Token) is (false, true, true, OperationCanceledException), "A move that was cancelled during its download went through");
        Check.Require(f.Downloads == 1 && f.InDropbox("a"), "The download did not run once, or Dropbox's copy went");
        f.RequireFull("a", Body);
    }

    // The loop has read none of these changes. They are looked up once, before the download.
    private static async Task SavedRules()
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body);
        await f.Db.Pairs.SetRulesAsync(f.Pair.Id, r => r with { Exclusions = [.. r.Exclusions, new("later")] }, default);
        Directory.CreateDirectory(f.At("later"));
        await f.Move("a", "later/a", Filled);
        f.RequireFull("later/a", Body);
        f.Cold("b", Body);
        // A change of the pair during the download does not decide the move a second time.
        f.Reader.BeforeDownloadAsync = _ => f.Db.Pairs.RemoveAsync(f.Pair.Id, default);
        await f.Move("b", "later/b", Filled);
        f.RequireFull("later/b", Body);
        f.Reader.BeforeDownloadAsync = null;
        f.Cold("c", Body); f.Full("d", Body);
        var before = f.Downloads;
        await f.Move("c", "later/c", Refusal);
        Check.Require(f.IsCold("c") && f.Downloads == before, "The file of a pair that is gone was downloaded");
        await f.Move("d", "later/d", Passed); // A full file needs no saved pair.
        await f.RequireAnswers();
    }

    private static async Task OtherAccount()
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body);
        await f.Db.Pairs.AcceptRootsAsync(f.Pair with { ConnectionId = "other" }, f.Pair.Roots!, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), default);
        await f.Move("a", "out/a", Refusal);
        Check.Require(f.IsCold("a") && f.Downloads == 0, "The file was fetched although the saved pair has another account");
        await f.RequireAnswers();
    }

    // The end of the connection waits for the move it cancelled; what is asked meanwhile is answered without a download. Then all of it once more.
    private static async Task Closing()
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body); f.Full("b", Body); f.Cold("c", Body); f.Cold("d", Body);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously), closing = new(TaskCreationOptions.RunContinuationsAsynchronously),
            release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Reader.BeforeDownloadAsync = async ct =>
        {
            using var told = ct.Register(() => closing.TrySetResult());
            started.TrySetResult();
            await release.Task;
        };
        var held = f.Move("a", "out/a", NotFilled);
        Task? ending = null;
        try
        {
            await Check.Within("the download started", started.Task.WaitAsync);
            ending = Task.Run(f.Root.Disconnect);
            await Check.Within("the download was cancelled", closing.Task.WaitAsync);
            await f.Move("b", "out/b", Passed);
            await f.Move("c", "out/c", Refusal);
            await f.Move("d", "e", Passed);
            Check.Require(f.IsCold("c") && f.IsCold("e"), "A file was downloaded for a move while the connection closed");
            Check.Require(!ending.IsCompleted && f.Downloads == 1, "The connection ended before the answer, or something else was downloaded");
        }
        finally { release.TrySetResult(); }
        await held;
        Check.Require(f.IsCold("a"), "The cancelled download filled the file");
        await Check.Within("the connection ended", ending!.WaitAsync);
        f.Reader.BeforeDownloadAsync = null;
        f.Root.Connect();
        await f.Move("a", "out/a", Filled);
        f.RequireFull("out/a", Body);
        var log = await f.RequireAnswers();
        // Its question, its answer and the word on its contents stand before the end of the connection that waited for them.
        Check.Require(log.TakeWhile(line => line.What != nameof(SyncRoot.Disconnect)).Count(line => line.From == f.Logged("a")) == 3, "The connection ended before the move had its answer");
    }

    // With the loop running: Dropbox's copy goes once the file has moved, and not when the move was refused.
    private static async Task Synced()
    {
        await using var f = await Fixture.Open(r => r with { NewFilesOnlineOnly = true });
        await using var volume = new VolumeFeed(Path.GetPathRoot(f.Pair.LocalRoot)!, f.Db.Observed, f.Log);
        var loop = f.Loop = f.NewLoop(volume);
        using var stop = new CancellationTokenSource();
        var pump = volume.RunAsync(stop.Token); var running = loop.RunAsync(stop.Token);
        Task Until(string awaited, Func<bool> done) => RepairChecks.Until(awaited, pump, running, stop.Token, done);
        try
        {
            foreach (var name in new[] { "a", "b", "kept" }) f.Cloud.User.Create(f.Remote(name), Body);
            await Until("the files arrived online-only", () => RepairChecks.Quiet(loop, f.Db, f.Pair, stop.Token) && new[] { "a", "b", "kept" }.All(name => File.Exists(f.At(name)) && f.IsCold(name)));
            f.Reader.BeforeDownloadAsync = _ => throw new IOException("offline");
            await f.Move("kept", "out/kept", NotFilled);
            f.Reader.BeforeDownloadAsync = null;
            await f.Move("a", "out/a", Filled);
            await f.Move("b", "b.skip", Filled);
            await Until("Dropbox's copies of the moved files went", () => !f.InDropbox("a") && !f.InDropbox("b") && RepairChecks.Quiet(loop, f.Db, f.Pair, stop.Token));
            f.RequireFull("out/a", Body); f.RequireFull("b.skip", Body);
            Check.Require(f.InDropbox("kept") && f.IsCold("kept"), "The refused file did not stay in both places");
        }
        finally { await RepairChecks.Stopped(Task.WhenAll(running, pump), stop); }
        await f.RequireAnswers();
    }

    private static async Task TickAfterMove(string leaf, string to, bool remote = false, bool full = false, bool folder = false)
    {
        var from = "left/" + leaf;
        await using var f = await Fixture.Arrived(false, "right/", folder ? from + "/" : full ? "left/" : from);
        if (full)
        {
            File.WriteAllBytes(f.At(from), Body);
            await f.Running(until => until("the full file was uploaded", () => f.Row(from)?.Base != null && f.Quiet));
        }
        var saved = f.Row(from)!.Base!;
        using var handle = LocalNative.Open(f.At(from), LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
        var original = CloudFiles.CfGetPlaceholderInfo(handle, out var before);
        Check.Require(before && f.IsCold(from) == (!full && !folder), $"{from}: wrong initial tick or residency");
        bool? moved = null;
        void ReadTick()
        {
            CloudFiles.CfGetPlaceholderInfo(handle, out var tick);
            moved = tick;
        }
        if (remote)
        {
            // The move is logged before the loop records it and considers the new name.
            f.AfterLocalMove = ReadTick;
            f.Cloud.User.Move(f.Remote(from), f.Remote(to));
        }
        else
        {
            await f.Move(from, to, Passed);
            ReadTick();
        }
        await f.Running(until => until($"{to} settled", () => f.Row(to) is { Base: not null, LocalName: var local, RemoteName: var cloud } &&
            local == PathNames.Name(to) && cloud == local && f.Quiet));
        var current = CloudFiles.CfGetPlaceholderInfo(handle, out var settled);
        Console.WriteLine($"{(remote ? "Dropbox" : "PC")} {from} to {to}: tick {before} -> {moved} -> {settled}, downloads {f.Downloads}");
        var cloudFile = f.Cloud.Snapshot(f.Pair.RemoteRoot).Entries.Single(e => e.Path == f.Remote(to)).Facts!;
        Check.Require(folder || cloudFile.Rev != saved.RemoteRev, $"{to}: the move gave no new revision");
        // An online-only file keeps its label; a full file gets one with the revision that Dropbox has now.
        var label = full ? original with { Version = (cloudFile.Rev!, cloudFile.Hash!, cloudFile.Size) } : original;
        Check.Require(moved != null && f.Row(to)!.Base == saved with { RemoteRev = cloudFile.Rev } && f.Id(to) == saved.LocalFileId && f.InDropbox(to) && !f.InDropbox(from) &&
            current == label && f.IsCold(to) == (!full && !folder) && f.Downloads == 0, $"{to}: move, version or residency changed");
        // Capitals alone can finish without a subsequent agreement to restore a cleared tick.
        Check.Require(settled || PathNames.CaseOnly(from, to), $"{to} is synced but still marked pending");
    }

    // Asked for an online-only file without a sign: only the contents that were just recorded, in a file unchanged since the look, get it.
    private static async Task Sign(Func<FileVersion, FileVersion> labelled, bool expected, bool changed = false)
    {
        await using var f = await Fixture.Open();
        f.Cold("a", Body, labelled);
        using var handle = LocalNative.Open(f.At("a"), LocalNative.ReadAttributes | LocalNative.ChangePermissions, FileShare.ReadWrite | FileShare.Delete);
        CloudFiles.CfSetInSyncState(handle, false);
        var seen = LocalStat.Read(f.At("a"))!;
        if (changed) File.SetLastWriteTimeUtc(f.At("a"), DateTime.UnixEpoch);
        var recorded = f.Cloud.Snapshot(f.Pair.RemoteRoot).Entries.Single(e => e.Path == f.Remote("a")).Facts!;
        await f.Db.Observed.ApplyLocalAsync(f.Pair.Id, [new("a", seen)], null, default);
        await f.Db.Observed.ApplyRemoteAsync(f.Pair.Id, [new("a", recorded)], null, default);
        var row = f.Row("a")!;
        var before = CloudFiles.CfGetPlaceholderInfo(handle, out var start);
        var appLog = new ConcurrentQueue<string>();
        await f.Act(Op.Record, row, appLog);
        var after = CloudFiles.CfGetPlaceholderInfo(handle, out var sign);
        Check.Require(!start && before == after && f.IsCold("a") && f.Downloads == 0 && NoFailure(appLog), "The sign failed, or the label or the contents changed: " + string.Join(" | ", appLog));
        Check.Require(sign == expected, $"The sign is {sign}");
        Check.Require(f.Row("a") is { Base: { } agreed, LastError: null, Tries: 0 } &&
            agreed == new BaseFacts(false, seen.FileId, seen.Size, seen.MtimeTicks, recorded.Id, recorded.Rev, recorded.Hash, recorded.Size, recorded.Modified),
            "The stored result of the step is not the agreement");
        // A standing sign is not set again, shown by the second identical step.
        var written = LocalNative.Changed(handle);
        if (expected) await f.Act(Op.Record, row, appLog);
        var again = CloudFiles.CfGetPlaceholderInfo(handle, out var standing);
        Check.Require(LocalNative.Changed(handle) == written, "A standing sign was set again");
        Check.Require(again == before && standing == expected && f.IsCold("a") && f.Downloads == 0 && NoFailure(appLog), "The second identical step changed the sign, the label, the contents or the log");
    }

    private static bool NoFailure(IEnumerable<string> log) => log.All(line => RunEvent.Parse(line).Outcome is not (nameof(RecordKind.Failed) or nameof(RecordKind.Refused)));

    // An online-only file with a standing sign and a matching label is deleted or edited in Dropbox; the app carries that to the PC without downloading the old content.
    private static async Task OldContent(bool edited, bool moved = false, bool half = false)
    {
        // Windows does not fetch a file of one byte when it is opened, so its contents are longer.
        await using var f = await Fixture.Arrived(false, "right/", "left/a");
        var name = moved ? "right/a" : half ? "half" : "left/a";
        var part = half ? Environment.SystemPageSize : 0;
        if (half)
        {
            var bytes = new byte[2 * part];
            f.Cloud.User.Create(f.Remote(name), bytes);
            await f.Running(until => until("the larger file arrived online-only", () => f.Row(name)?.Base != null && f.Quiet));
            f.Root.Disconnect();
            var stopping = CloudFiles.CfConnectSyncRoot(f.Pair.LocalRoot, (request, _, _, at, length) =>
            {
                if (at == 0) CloudFiles.CfExecute(request, at, part, bytes);
                CloudFiles.CfExecute(request, part, at + length - part, null);
            }, _ => { }, f.Log);
            try { File.ReadAllBytes(f.At(name)); }
            catch (IOException) { } // Its rest was refused; what lies on the disk is looked at below.
            finally { CloudFiles.CfDisconnectSyncRoot(stopping); }
        }
        if (moved)
        {
            f.Cloud.User.Move(f.Remote("left/a"), f.Remote(name));
            await f.Running(until => until("the Dropbox move settled", () => f.Row(name)?.Base != null && f.Quiet));
        }
        var saved = f.Row(name)!.Base!;
        using (var handle = LocalNative.Open(f.At(name), LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete))
        {
            var label = CloudFiles.CfGetPlaceholderInfo(handle, out var signed);
            Check.Require(signed && label.Version is { } v && v.Hash == saved.RemoteHash && v.Size == saved.RemoteSize && (v.Rev != saved.RemoteRev) == moved && label.OnDiskBytes == part && f.IsCold(name),
                $"{name}: no standing sign with the matching label");
        }
        var before = f.Downloads;
        f.EngineLog.Clear();
        f.AppLog.Clear();
        var newBody = Encoding.UTF8.GetBytes("edited in Dropbox");
        if (edited) f.Cloud.User.Edit(f.Remote(name), newBody); else f.Cloud.User.Delete(f.Remote(name));
        await f.Running(until => until(edited ? "the edit reached the PC" : "the delete reached the PC", () => edited
            ? f.Row(name)?.Base?.RemoteRev is { } rev && rev != saved.RemoteRev && f.Quiet
            : f.Row(name) is null or { Local: null } && !File.Exists(f.At(name)) && f.Quiet));
        Check.Require(f.Downloads == before, $"The old content was downloaded {f.Downloads - before} time(s)");
        // A look from just before the change can be saved after it; a refused Upload of this path after the carrying step is let through.
        var log = f.EngineLog.Concat(f.AppLog).Select(RunEvent.Parse).ToList();
        var carried = log.FindIndex(line => line.What == (edited ? nameof(Op.PlaceOnline) : nameof(Op.DeleteLocal)) && line.Path == name && line.Outcome is not (nameof(RecordKind.Failed) or nameof(RecordKind.Refused)));
        bool Bad(RunEvent line) => line.Outcome is nameof(RecordKind.Failed) or nameof(RecordKind.Refused);
        bool LetThrough(RunEvent line) => line.What == nameof(Op.Upload) && line.Path == name && line.Outcome == nameof(RecordKind.Refused);
        bool beforeOk = carried >= 0 && !log.Take(carried).Any(Bad);
        bool afterOk = carried >= 0 && !log.Skip(carried + 1).Any(line => Bad(line) && !LetThrough(line));
        Check.Require(beforeOk && afterOk, "A step was refused or failed: " + string.Join(" | ", f.EngineLog.Concat(f.AppLog)));
        Console.WriteLine($"Old content {(edited ? "edit" : "delete")} {name}: refused Upload after the carrying step {log.Skip(carried + 1).Count(LetThrough)}");
        var kept = f.Cloud.Snapshot(f.Pair.RemoteRoot).Entries.SingleOrDefault(e => PathNames.Same(e.Path, f.Remote(name)))?.Facts;
        if (edited)
        {
            using var handle = LocalNative.Open(f.At(name), LocalNative.ReadAttributes, FileShare.ReadWrite | FileShare.Delete);
            var baseFacts = f.Row(name)!.Base!;
            Check.Require(f.IsCold(name) && CloudFiles.CfGetPlaceholderInfo(handle, out var marked) is { Version: { } now } && marked &&
                now.Rev == baseFacts.RemoteRev && now.Hash == baseFacts.RemoteHash && now.Size == baseFacts.RemoteSize, "The edit did not reach the PC");
            Check.Require(kept != null && kept.Rev == baseFacts.RemoteRev && kept.Hash == baseFacts.RemoteHash, "The edit's revision is not in Dropbox");
            using var content = (MemoryStream)f.Cloud.OpenRevision(kept!.Rev!);
            Check.Require(content.ToArray().SequenceEqual(newBody), "Dropbox does not hold the edit's contents");
        }
        else Check.Require(kept == null, "The deleted name stands in Dropbox again");
    }

    // Moved while the app was closed: the next start downloads the file at its new place, and only then Dropbox's copy goes.
    private static async Task ClosedFile()
    {
        await using var f = await Fixture.Arrived(linked: false, "a", "b");
        await f.WhileClosed(("a", "out/a"), ("b", "b.skip"));
        var before = f.Downloads;
        await f.Running(until => until("Dropbox's copies went", () => !f.InDropbox("a") && !f.InDropbox("b") && f.Quiet));
        f.RequireArrived(("a", "out/a"), ("b", "b.skip"));
        Check.Require(f.Downloads == before + 2, "Each file was not downloaded once");
    }

    // A live move of a single file already fills it. Moving its folder leaves the file online-only.
    private static async Task DeletedParent(string file, bool offline = false, bool live = false)
    {
        await using var f = await Fixture.Arrived(linked: false, file);
        var move = live ? ("box/sub", "out/sub") : (file, "out/a");
        if (live)
        {
            f.Root.Connect();
            await f.Move(move.Item1, move.Item2, Passed);
            f.Moved.Add(move);
            Check.Require(f.IsCold("out/sub/a"), "The folder move downloaded the file");
        }
        else await f.WhileClosed(move);
        Directory.Delete(f.At("box"), true);
        if (offline)
        {
            f.Reader.BeforeDownloadAsync = _ => throw new IOException("offline");
            await f.Running(until => until("the download failed or Dropbox's copy went", () => (f.Row(file)?.Tries == 1 || !f.InDropbox(file)) && f.Quiet), later: false);
            Check.Require(f.InDropbox("box") && f.InDropbox(file) && f.IsCold("out/a") && SavedNotice.Read(f.Row(file)?.LastError).Reason == nameof(TextKey.DownloadIncomplete),
                "The failed download lost its Dropbox copy or its notice");
            f.Reader.BeforeDownloadAsync = null;
        }
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        f.RequireArrived((file, live ? "out/sub/a" : "out/a"));
        if (live) await f.RequireAnswers();
    }

    // A folder that was really deleted beside a moved file still goes as one delete, and the moved file arrives with its contents.
    private static async Task DeletedParentBesideMoved()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/a", "box/gone/x", "box/gone/y");
        await f.WhileClosed(("box/a", "out/a"));
        Directory.Delete(f.At("box"), true);
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        Check.Require(f.Deleted.Count(name => name == "box/gone") == 1 && !f.Deleted.Any(name => name.StartsWith("box/gone/", StringComparison.Ordinal)),
            "The folder beside the moved file was not sent as one delete: " + string.Join(", ", f.Deleted));
        f.RequireArrived(("box/a", "out/a"));
    }

    // A folder moved to the left-out place: a subfolder that was really deleted still goes as one delete.
    private static async Task DeletedParentMoved()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/gone/x", "box/gone/y");
        Directory.Delete(f.At("box/gone"), true);
        await f.WhileClosed(("box", "out/box"));
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        Check.Require(f.Deleted.Count(name => name == "box/gone") == 1 && !f.Deleted.Any(name => name.StartsWith("box/gone/", StringComparison.Ordinal)),
            "The deleted subfolder was not sent as one delete: " + string.Join(", ", f.Deleted));
    }

    // A child below a folder that was not moved cannot be asked where it stands: nothing of the folder is deleted until it can be.
    private static async Task DeniedLookupBelow()
    {
        await using var f = await Fixture.Arrived(linked: false, "dir/a", "box/first", "box/sub/inside");
        await f.WhileClosed(("dir/a", "out/a"), ("box/sub", "out/sub"));
        Directory.Delete(f.At("box"), true);
        List<(string Path, byte[] Acl)> denied = [];
        f.Reader.BeforeDownloadAsync = _ =>
        {
            if (denied.Count == 0) denied.Add((f.At("out/sub"), AclFixture.Deny(f.At("out/sub"), AclFixture.MetadataAccess)));
            return Task.CompletedTask;
        };
        try
        {
            await f.Running(until => until("the folder has its notice", () => f.Row("box")?.LastError == nameof(TextKey.FailLocalUnreadable) && f.Quiet), later: false);
            Check.Require(!f.Deleted.Any(name => name == "box" || name.StartsWith("box/", StringComparison.Ordinal)) &&
                f.InDropbox("box") && f.InDropbox("box/first") && f.InDropbox("box/sub/inside"),
                "Something of the folder was deleted before the child's place could be asked: " + string.Join(", ", f.Deleted));
        }
        finally { foreach (var (path, acl) in denied) AclFixture.Restore(path, acl); f.Reader.BeforeDownloadAsync = null; }
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        f.RequireArrived(("dir/a", "out/a"), ("box/sub/inside", "out/sub/inside"));
        Check.Require(!f.InDropbox("box/first"), "box/first stayed in Dropbox");
    }

    private static async Task ClosedTree()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/cold", "box/full", "box/deep/cold", "box/deep/full");
        await f.Running(until =>
        {
            foreach (var name in new[] { "box/full", "box/deep/full" }) File.ReadAllBytes(f.At(name));
            return until("the opened files are on the PC", () => f.Quiet && !LocalFacts.IsPointer(f.Row("box/full")!.Local) && !LocalFacts.IsPointer(f.Row("box/deep/full")!.Local));
        });
        await f.WhileClosed(("box", "out/box"));
        var before = f.Downloads;
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        f.RequireArrived(new[] { "box/cold", "box/full", "box/deep/cold", "box/deep/full" }.Select(name => (name, "out/" + name)).ToArray());
        Check.Require(f.Downloads == before + 2, "Something other than the two online-only files was downloaded, or one of them twice");
    }

    private static async Task LiveTree()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/inside", "box/deep/inside");
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously), release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Reader.BeforeDownloadAsync = _ => { started.TrySetResult(); return release.Task; };
        await f.Running(async until =>
        {
            try
            {
                await f.Move("box", "out/box", Passed);
                f.Moved.Add(("box", "out/box"));
                await until("a download at the left-out place started", () => started.Task.IsCompleted);
                Check.Require(new[] { "box/inside", "box/deep/inside" }.All(name => f.IsCold("out/" + name) && f.IsMarked("out/" + name) && f.InDropbox(name)),
                    "Before its download a file was not online-only with the excluded mark, or Dropbox's copy had gone");
            }
            finally { release.TrySetResult(); }
            await until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet);
        });
        f.RequireArrived(("box/inside", "out/box/inside"), ("box/deep/inside", "out/box/deep/inside"));
        await f.RequireAnswers();
    }

    // Folder and file are due together in each round: the notice stays, also ignored, and the folder does not start the download again before the file's own pause ends.
    private static async Task FailedFill()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/inside");
        await f.WhileClosed(("box", "out/box"));
        f.Reader.BeforeDownloadAsync = _ => throw new IOException("offline");
        for (var tries = 1; tries <= 2; tries++)
        {
            var before = f.Downloads;
            await f.Running(until => until($"download {tries} failed", () => f.Row("box/inside")?.Tries == tries && f.Quiet), later: false);
            Check.Require(f.Downloads == before + 1 && f.IsCold("out/box/inside") && f.InDropbox("box/inside"), $"Round {tries}: not one download, or a copy went");
            Check.Require(SavedNotice.Read(f.Row("box/inside")!.LastError).Reason == nameof(TextKey.DownloadIncomplete), $"Round {tries}: the notice is {f.Row("box/inside")!.LastError ?? "gone"}");
            // Taking the ignore back succeeds only while the notice is ignored.
            Check.Require(await f.Db.Pairs.IgnoreAsync(f.Pair.Id, "box/inside", default, hidden: tries == 1), "The notice was not ignored any more");
            if (tries == 1) f.PassEveryPause();
        }
        var due = DueBatch.Read(f.Db, f.Pair.Id, f.Db.NowMs, int.MaxValue, default).NextDueMs!.Value;
        Check.Require(DueBatch.Read(f.Db, f.Pair.Id, due, int.MaxValue, default).Batch.Rows.Any(r => r.Key == PathNames.Key("box/inside")), "The folder's next try comes before the file's");
        f.Reader.BeforeDownloadAsync = null;
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        f.RequireArrived(("box/inside", "out/box/inside"));
    }

    // A file that cannot fit is not started and keeps its copy in Dropbox; the rest of the round goes on.
    private static async Task NoRoom()
    {
        await using var f = await Fixture.Arrived(linked: false, "large", "ordinary");
        long free = 2 * f.Contents("large").Length - 1;
        f.FreeSpace = () => (Interlocked.Read(ref free), 1);
        await f.WhileClosed(("large", "out/large"));
        File.Delete(f.At("ordinary"));
        var before = f.Downloads;
        await f.Running(until => until("the ordinary deletion went and the large file has its notice",
            () => !f.InDropbox("ordinary") && f.Row("large")?.LastError == nameof(TextKey.FailLocalNoSpace) && f.Quiet), later: false);
        Check.Require(f.Downloads == before && f.InDropbox("large") && f.IsCold("out/large"), "A download without room was tried, or a copy of the file went");
        Interlocked.Exchange(ref free, int.MaxValue);
        await f.Running(until => until("Dropbox's copy went", () => !f.InDropbox("large") && f.Quiet));
        f.RequireArrived(("large", "out/large"));
    }

    // What is really deleted goes at once and without a download, also out of a folder that was moved; an ordinary folder still goes in one step.
    private static async Task RealDelete()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/gone", "box/held", "old/a", "old/deep/b", "single");
        File.Delete(f.At("box/gone")); File.Delete(f.At("single")); Directory.Delete(f.At("old"), true);
        await f.WhileClosed(("box", "out/box"));
        f.Reader.BeforeDownloadAsync = _ => throw new IOException("offline");
        var before = f.Downloads;
        await f.Running(until => until("the deleted items went", () => !f.InDropbox("box/gone") && !f.InDropbox("single") && !f.InDropbox("old") && f.Row("box/held")?.Tries == 1 && f.Quiet), later: false);
        Check.Require(f.Downloads == before + 1 && f.InDropbox("box/held") && f.IsCold("out/box/held"), "A deleted file was downloaded, or a copy of the moved file went");
        Check.Require(f.Deleted.Order(StringComparer.Ordinal).SequenceEqual(["box/gone", "old", "single"]), "Dropbox was asked to delete " + string.Join(", ", f.Deleted));
    }

    private static async Task EmptyTree()
    {
        await using var f = await Fixture.Arrived(linked: false, "box/empty/", "box/deep/held", "none/");
        await f.WhileClosed(("box", "out/box"), ("none", "out/none"));
        f.Reader.BeforeDownloadAsync = _ => throw new IOException("offline");
        await f.Running(until => until("the empty folders went", () => !f.InDropbox("none") && !f.InDropbox("box/empty") && f.Row("box/deep/held")?.Tries == 1 && f.Quiet), later: false);
        Check.Require(f.InDropbox("box/deep/held") && f.IsCold("out/box/deep/held"), "The file whose download failed lost a copy");
        f.Reader.BeforeDownloadAsync = null;
        await f.Running(until => until("Dropbox's folder went", () => !f.InDropbox("box") && f.Quiet));
        f.RequireArrived(("box/deep/held", "out/box/deep/held"));
    }

    // A look that fails says nothing about the item, so nothing of it is deleted. The access ends during the first download: by then the turn has
    // decided on every deletion, and the journal reader cannot find the items unread first.
    private static async Task DeniedLookup()
    {
        await using var f = await Fixture.Arrived(linked: false, "a", "box/first", "box/sub/inside");
        await f.WhileClosed(("a", "out/a"), ("box", "out/box"));
        List<(string Path, byte[] Acl)> denied = [];
        f.Reader.BeforeDownloadAsync = _ =>
        {
            if (denied.Count == 0) foreach (var path in new[] { f.At("out/a"), f.At("out/box/sub") }) denied.Add((path, AclFixture.Deny(path, AclFixture.MetadataAccess)));
            return Task.CompletedTask;
        };
        var before = f.Downloads;
        try
        {
            await f.Running(until => until("both items have their notice", () => new[] { "a", "box/sub" }.All(name => f.Row(name)?.LastError == nameof(TextKey.FailLocalUnreadable)) && f.Quiet), later: false);
            Check.Require(f.Downloads == before + 1 && !f.InDropbox("box/first") && f.InDropbox("a") && f.InDropbox("box/sub/inside"), "An item that could not be looked up was downloaded or deleted");
        }
        finally { foreach (var (path, acl) in denied) AclFixture.Restore(path, acl); }
        await f.Running(until => until("Dropbox's copies went", () => !f.InDropbox("a") && !f.InDropbox("box") && f.Quiet));
        f.RequireArrived(("a", "out/a"), ("box/first", "out/box/first"), ("box/sub/inside", "out/box/sub/inside"));
    }

    // Between the look and the download two moved files exchange their names: the first one is not taken for the other, and each arrives with its own contents.
    private static async Task SwappedNames()
    {
        await using var f = await Fixture.Arrived(linked: false, "a", "b");
        await f.WhileClosed(("a", "out/a"), ("b", "out/b"));
        var swapped = 0;
        f.FreeSpace = () =>
        {
            if (Interlocked.Exchange(ref swapped, 1) == 0)
            {
                File.Move(f.At("out/a"), f.At("out/c")); File.Move(f.At("out/b"), f.At("out/a")); File.Move(f.At("out/c"), f.At("out/b"));
                f.Moved.Clear(); f.Moved.AddRange([("a", "out/b"), ("b", "out/a")]);
            }
            return (int.MaxValue, 1);
        };
        var before = f.Downloads;
        await f.Running(until => until("one file went and the other has its notice", () => new[] { "a", "b" }.Where(f.InDropbox).ToArray() is [var left] &&
            f.Row(left)?.LastError == nameof(TextKey.FailLocalUnreadable) && f.Quiet), later: false);
        Check.Require(f.Downloads == before + 1, "Another file was downloaded for the one that was looked up");
        await f.Running(until => until("Dropbox's copies went", () => !f.InDropbox("a") && !f.InDropbox("b") && f.Quiet));
        f.RequireArrived(("a", "out/b"), ("b", "out/a"));
    }

    private static Task FileBehindLink() => BehindLink("a", "a");
    private static Task TreeBehindLink() => BehindLink("box", "box/deep/inside");

    // The way to the pair's folder goes through a link: the moved item is found all the same, and nothing is deleted before its contents are here.
    private static async Task BehindLink(string moved, string file)
    {
        await using var f = await Fixture.Arrived(linked: true, file);
        await f.WhileClosed((moved, "out/" + moved));
        f.Reader.BeforeDownloadAsync = _ => throw new IOException("offline");
        await f.Running(until => until("the download failed or Dropbox's copy went", () => (f.Row(file)?.Tries == 1 || !f.InDropbox(file)) && f.Quiet), later: false);
        Check.Require(f.Deleted.IsEmpty && f.InDropbox(file) && f.IsCold("out/" + file), "Without its contents on the PC, Dropbox was asked to delete " + string.Join(", ", f.Deleted));
        f.Reader.BeforeDownloadAsync = null;
        await f.Running(until => until("Dropbox's copy went", () => !f.InDropbox(moved) && f.Quiet));
        f.RequireArrived((file, "out/" + file));
    }

    /// <summary>The account's writer; it tells of each deletion before it is made.</summary>
    public class Deletions : DispatchProxy
    {
        internal IRemoteWriter Account = null!;
        internal Action<string> Before = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IRemoteWriter.DeleteAsync)) foreach (var item in (IReadOnlyList<DeleteItem>)args![0]!) Before(item.RemotePath);
            return method.Invoke(Account, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }

    /// <summary>A connected pair with a left-out folder and ignored names, over a fake account whose downloads are counted, and an app log of its own.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        internal readonly PcUser Pc = new();
        internal readonly RepairChecks.Log Log;
        internal PairDef Pair = null!;
        internal FakeDropbox Cloud = null!;
        internal Db Db = null!;
        internal PairLoopChecks.Reader Reader = null!;
        internal SyncRoot Root = null!;
        /// <summary>The free room the app sees, in blocks and their size; null: the real one.</summary>
        internal Func<(long, long)>? FreeSpace;
        /// <summary>What was moved, and the pair-relative names Dropbox was asked to delete.</summary>
        internal readonly List<(string From, string To)> Moved = [];
        internal readonly ConcurrentQueue<string> Deleted = new();
        private readonly ConcurrentQueue<string> early = new();
        private TimeProvider clock = null!;
        private IRemoteWriter writer = null!;
        private VolumeFeed idle = null!;
        private LogFiles app = null!;
        private readonly List<(string From, string To, string What)> expected = [];
        internal readonly ConcurrentQueue<string> EngineLog = new(), AppLog = new();
        internal Action? AfterLocalMove;
        private Fixture() => Log = new(line =>
        {
            EngineLog.Enqueue(line);
            if (AfterLocalMove != null && line.Split(LogLine.FieldSeparator) is [LogLine.EffectKind, nameof(Op.MoveLocal), ..])
                AfterLocalMove();
        });
        internal PairLoop Loop { get => Root.Entry; set => Root.Entry = value; }
        /// <summary>The downloads that were asked for, also those that failed.</summary>
        internal long Downloads => Reader.Calls[nameof(IRemoteReader.DownloadAsync)];

        internal static async Task<Fixture> Open(Func<PairRules, PairRules>? rules = null, TimeProvider? clock = null, bool linked = false)
        {
            var f = new Fixture { clock = clock ?? TimeProvider.System };
            var cloud = new FakeDropbox(f.clock);
            var folder = Directory.CreateDirectory(f.Pc.At(linked ? "real/pair" : "pair")).FullName;
            if (linked) { f.Pc.Junction("", "alias", "real"); folder = Path.Combine(f.Pc.Root, "alias", "pair"); }
            var pair = await RepairChecks.Bound(folder, cloud);
            var left = new PairRules([new("out")], [new(IgnoreRule.KindName.FileExtension, ".skip"), new(IgnoreRule.KindName.FolderName, "skipped")]);
            (f.Pair, f.Cloud) = (pair with { Id = ResourceNames.NewId(), Rules = rules?.Invoke(left) ?? left }, cloud);
            f.Db = await RepairChecks.Stored(f.Pc, f.Pair, f.clock);
            f.Reader = new(cloud);
            f.writer = DispatchProxy.Create<IRemoteWriter, Deletions>();
            ((Deletions)f.writer).Account = cloud; ((Deletions)f.writer).Before = f.Deleting;
            f.idle = new VolumeFeed(Path.GetPathRoot(f.Pair.LocalRoot)!, f.Db.Observed, f.Log);
            f.Root = new SyncRoot(f.Pair, f.Log);
            f.Loop = f.NewLoop(f.idle);
            Directory.CreateDirectory(f.At("out")); Directory.CreateDirectory(f.At("skipped"));
            await f.Root.SetBound(true, default);
            f.app = LogFiles.OpenApp(f.Pc.At("logs"));
            return f;
        }
        private ILocalFiles Files => FreeSpace == null ? Pc.Files : new LocalWrites { RecoveryRoot = Pc.OwnBin, DownloadNotes = ResourceNames.DownloadNotes(Pc.At(ResourceNames.DatabaseFile)), FreeSpace = FreeSpace };
        internal PairLoop NewLoop(VolumeFeed volume) => new(Pair, Db, volume, Files, _ => new((Reader, writer)), SettingsParser.Load(), Log, clock, () => Root.State(true), Root.SetBound,
            appLog: new RepairChecks.Log(AppLog.Enqueue));
        /// <summary>Runs one settled step through the actor that the loop uses; the app log receives its failures.</summary>
        internal Task Act(Op op, ItemRow row, ConcurrentQueue<string>? appLog = null) =>
            new Actor(Pair, () => new PathScope(Pair, DriveType.Fixed), Db.Observed, Db.Base, Files, Reader, writer, SettingsParser.Load(), Log, clock,
                () => { }, appLog == null ? null : new RepairChecks.Log(appLog.Enqueue)).RunAsync([new(op, row)], true, default, ownedRoot: true);
        /// <summary>A pair that is in sync with these online-only files on a clock of its own; a name that ends in a slash is an empty folder.
        /// Linked: the folder above the pair's folder is a link.</summary>
        internal static async Task<Fixture> Arrived(bool linked, params string[] names)
        {
            var f = await Open(r => r with { NewFilesOnlineOnly = true }, new FakeTimeProvider(), linked);
            try
            {
                foreach (var folder in names.SelectMany(name => PathNames.Ancestors(name)).Distinct().Order(StringComparer.Ordinal)) f.Cloud.User.CreateFolder(f.Remote(folder));
                foreach (var name in names.Where(name => !name.EndsWith('/'))) f.Cloud.User.Create(f.Remote(name), f.Contents(name));
                await f.Running(until => until("the files arrived online-only", () => f.Quiet && names.All(name => name.EndsWith('/') ? Directory.Exists(f.At(name)) : File.Exists(f.At(name)) && f.IsCold(name))));
                return f;
            }
            catch { await f.DisposeAsync(); throw; }
        }
        internal byte[] Contents(string name) => Encoding.UTF8.GetBytes(name);
        internal ItemRow? Row(string name) => Db.Pairs.Find(Pair.Id, PathNames.Key(name));
        internal bool Quiet => RepairChecks.Quiet(Loop, Db, Pair, default);
        internal bool IsMarked(string name) => File.GetAttributes(At(name)).HasFlag(LocalFacts.Excluded);
        /// <summary>Runs the app's loop with its journal reader, as one start of the app. Unless later is false the clock goes on, so that waiting tries come.</summary>
        internal async Task Running(Func<Func<string, Func<bool>, Task>, Task> work, bool later = true)
        {
            Root.Connect();
            await using var volume = new VolumeFeed(Path.GetPathRoot(Pair.LocalRoot)!, Db.Observed, Log);
            Loop = NewLoop(volume);
            using var stop = new CancellationTokenSource();
            var pump = volume.RunAsync(stop.Token); var running = Loop.RunAsync(stop.Token);
            try
            {
                await work((awaited, done) => RepairChecks.Until(awaited, pump, running, stop.Token, () =>
                {
                    if (done()) return true;
                    if (later) ((FakeTimeProvider)clock).AdvanceToNextTimer();
                    return false;
                }));
            }
            finally { await RepairChecks.Stopped(Task.WhenAll(running, pump), stop); }
        }
        /// <summary>Another program moves the items while the app is closed, so nobody asks the app.</summary>
        internal async Task WhileClosed(params (string From, string To)[] moves)
        {
            Root.Disconnect();
            foreach (var (from, to) in moves) Check.Require(await Command("move /y \"%SS_TEST_FROM%\" \"%SS_TEST_TO%\"", from, to) == 0, $"{from} was not moved to {to}");
            Moved.AddRange(moves);
        }
        /// <summary>Moves the clock behind every pause that a failed or waiting item can have.</summary>
        internal void PassEveryPause()
        {
            using var timer = clock.CreateTimer(_ => { }, null, 2 * TimeSpan.FromSeconds(SettingsParser.Load().Backoff.MaximumBackoffSeconds), Timeout.InfiniteTimeSpan);
            while (((FakeTimeProvider)clock).AdvanceToNextTimer()) { }
        }
        // At this moment every file that the deletion takes from Dropbox has to be complete at its new place.
        private void Deleting(string remotePath)
        {
            var name = remotePath[(Pair.RemoteRoot.Length + 1)..];
            Deleted.Enqueue(name);
            foreach (var (from, to) in Moved)
            {
                var place = At(name == from || from.StartsWith(name + "/", StringComparison.Ordinal) ? to : name.StartsWith(from + "/", StringComparison.Ordinal) ? to + name[from.Length..] : "none");
                var files = File.Exists(place) ? [place] : Directory.Exists(place) ? Directory.GetFiles(place, "*", SearchOption.AllDirectories) : [];
                foreach (var file in files.Where(file => LocalFacts.IsOnlineOnlyAttributes(File.GetAttributes(file)))) early.Enqueue($"{file} when {name} was deleted");
            }
        }
        internal void RequireArrived(params (string From, string To)[] files)
        {
            foreach (var (from, to) in files)
            {
                RequireFull(to, Contents(from));
                Check.Require(!InDropbox(from), from + " stayed in Dropbox");
            }
            Check.Require(early.IsEmpty, "Still online-only: " + string.Join(", ", early));
        }
        internal string At(string name) => Path.GetFullPath(Path.Combine(Pair.LocalRoot, name));
        /// <summary>The item's full name as Windows gives it, in the spelling of the log.</summary>
        internal string Logged(string name) => LogLine.EscapeField(Path.GetFullPath(Path.Combine(SyncRoot.Physical(Pair.LocalRoot), name)));
        internal string Remote(string name) => Pair.RemoteRoot + "/" + name;
        internal bool InDropbox(string name) => Cloud.Snapshot(Pair.RemoteRoot).Entries.Any(e => e.Path == Remote(name) && e.Facts != null);
        private LocalFacts? Facts(string name) => LocalStat.Read(At(name));
        internal long Id(string name) => Facts(name)!.FileId;
        internal bool IsCold(string name) => LocalFacts.IsPointer(Facts(name));
        /// <summary>Asks the loop itself, and gives the held file back whatever the answer is. Opened: the file was held.</summary>
        internal (bool Allowed, bool? Filled, bool Opened, Exception? Error) Ask(string from, string to, CancellationToken ct, long? id = null)
        {
            var (allowed, filled, held, error) = Loop.LeaveSync(from, to, id ?? Id(from), ct);
            using (held) return (allowed, filled, held != null, error);
        }

        private FileVersion Create(string name, byte[] bytes)
        {
            var remote = Cloud.User.Create(Remote(name), bytes);
            return (remote.Rev!, remote.Hash!, remote.Size);
        }
        internal void Cold(string name, byte[] bytes, Func<FileVersion, FileVersion>? broken = null)
        {
            var version = Create(name, bytes);
            CloudFiles.CfCreatePlaceholders(Path.GetDirectoryName(At(name))!, Path.GetFileName(At(name)), broken?.Invoke(version) ?? version, DateTimeOffset.UtcNow);
            Check.Require(IsCold(name), name + " did not start online-only");
        }
        /// <summary>A file that Sync Shark has marked with its version and whose contents are on the PC.</summary>
        internal void Full(string name, byte[] bytes)
        {
            File.WriteAllBytes(At(name), bytes);
            Mark(name, Create(name, bytes));
        }
        /// <summary>Marks the item as synced; a folder has no version.</summary>
        internal void Mark(string name, FileVersion? version)
        {
            using var handle = LocalNative.Open(At(name), LocalNative.MarkAccess | LocalNative.ReadAttributes, FileShare.ReadWrite);
            CloudFiles.CfConvertToPlaceholder(handle, version, dehydrate: false);
        }
        internal void RequireFull(string name, byte[] bytes)
        {
            var before = Downloads;
            Check.Require(Facts(name) is { Size: >= 0 } && !IsCold(name), name + " is online-only at its new place");
            Check.Require(File.ReadAllBytes(At(name)).SequenceEqual(bytes) && Downloads == before, name + " has other contents, or fetched them only now");
        }

        /// <summary>Moves the item as another program does; Windows does not ask about the app's own moves. It must succeed exactly when the answer allows it;
        /// <see cref="RequireAnswers"/> then holds the log against the answer.</summary>
        internal async Task Move(string from, string to, string answer)
        {
            expected.Add((Logged(from), Logged(to), $"Rename {LogLine.Requested}, {answer}"));
            var exit = await Command("move /y \"%SS_TEST_FROM%\" \"%SS_TEST_TO%\"", from, to);
            Check.Require((exit == 0) == answer.StartsWith(Passed, StringComparison.Ordinal), $"The move of {from} to {to} ended with {exit}, expected: {answer}");
        }
        /// <summary>Runs a constant command in another program and returns its exit code. The names never become command text.</summary>
        internal async Task<int> Command(string command, string from, string to)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
                UseShellExecute = false, WorkingDirectory = Pc.Root, Arguments = "/d /v:off /c " + command
            };
            info.Environment["SS_TEST_FROM"] = At(from); info.Environment["SS_TEST_TO"] = At(to);
            using var program = Process.Start(info)!;
            try { await Check.Within($"the program ended with {from} and {to}", program.WaitForExitAsync); }
            finally { if (!program.HasExited) program.Kill(); }
            return program.ExitCode;
        }
        /// <summary>Ends the connection, which waits for the last answer, and closes the log. For each move the log must hold its question and its one answer,
        /// with both names, and nothing else; an error of an allowed move counts as something else. An answer that Windows refuses outside the one that is
        /// logged there, such as a second one, stands only in the engine's log, which must hold no error of a move. Returns the app log.</summary>
        internal async Task<(string What, string From)[]> RequireAnswers()
        {
            await Check.Within("the connection ended", Task.Run(Root.Disconnect).WaitAsync);
            app.Dispose();
            // Columns: time, kind, what, path, detail, outcome. The detail is the new name, and then the error.
            var lines = File.ReadLines(Directory.GetFiles(ResourceNames.LogDirectory(Pc.At("logs"))).Single()).Select(line => line.Split(LogLine.FieldSeparator)).ToArray();
            var seen = lines.Where(line => line is [_, _, "Rename" or "Contents", ..]).Select(line =>
            {
                var detail = line[4].Split(LogLine.FactSeparator, 2);
                var what = $"{line[2]} {line[5]}";
                return (From: line[3], To: detail[0], What: detail.Length == 1 || what == Refusal ? what : $"{what} ({detail[1]})");
            });
            string Told(IEnumerable<(string From, string To, string What)> all) => string.Join(Environment.NewLine,
                all.GroupBy(line => (line.From, line.To), line => line.What).Select(move => $"{move.Key.From} to {move.Key.To}: {string.Join(", ", move)}").Order(StringComparer.Ordinal));
            var (wanted, found) = (Told(expected), Told(seen));
            var errors = EngineLog.Where(line => line.Split(LogLine.FieldSeparator) is [_, "Rename", ..]).ToArray();
            Check.Require(wanted == found && errors.Length == 0, $"The logs do not hold one question and one answer for each move. Expected:{Environment.NewLine}{wanted}{Environment.NewLine}Found:{Environment.NewLine}{found}{Environment.NewLine}Errors in the engine's log: {string.Join(", ", errors)}");
            return [.. lines.Select(line => (line[2], line[3]))];
        }

        public async ValueTask DisposeAsync()
        {
            await Check.Within("the connection ended", Task.Run(Root.Disconnect).WaitAsync);
            app.Dispose();
            if (SyncRoot.Binding(Pair) == true) Root.Unregister();
            await idle.DisposeAsync(); await Db.DisposeAsync(); Pc.Dispose();
        }
    }
}
