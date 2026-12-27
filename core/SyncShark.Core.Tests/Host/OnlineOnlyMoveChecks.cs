using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using SyncShark.Cli.Shared;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Core.Tests.Loop;
using SyncShark.Host;
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Core.Tests.Host;

/// <summary>Another program moves an online-only file to where it does not sync: it arrives with its contents, or it stays where it was.</summary>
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
            new(nameof(Closing), Closing), new(nameof(Synced), Synced));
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
        Check.Require(f.Downloads == 0 && f.IsCold("cold"), "A move that needs no contents downloaded them");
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
        private VolumeFeed idle = null!;
        private LogFiles app = null!;
        private readonly List<(string From, string To, string What)> expected = [];
        private readonly ConcurrentQueue<string> engineLog = new();
        private Fixture() => Log = new(engineLog.Enqueue);
        internal PairLoop Loop { get => Root.Entry; set => Root.Entry = value; }
        /// <summary>The downloads that were asked for, also those that failed.</summary>
        internal long Downloads => Reader.Calls[nameof(IRemoteReader.DownloadAsync)];

        internal static async Task<Fixture> Open(Func<PairRules, PairRules>? rules = null)
        {
            var f = new Fixture();
            var (pair, cloud) = await RepairChecks.Bound(f.Pc);
            var left = new PairRules([new("out")], [new(IgnoreRule.KindName.FileExtension, ".skip"), new(IgnoreRule.KindName.FolderName, "skipped")]);
            (f.Pair, f.Cloud) = (pair with { Id = ResourceNames.NewId(), Rules = rules?.Invoke(left) ?? left }, cloud);
            f.Db = await RepairChecks.Stored(f.Pc, f.Pair);
            f.Reader = new(cloud);
            f.idle = new VolumeFeed(Path.GetPathRoot(f.Pair.LocalRoot)!, f.Db.Observed, f.Log);
            f.Root = new SyncRoot(f.Pair, f.Log);
            f.Loop = f.NewLoop(f.idle);
            Directory.CreateDirectory(f.At("out")); Directory.CreateDirectory(f.At("skipped"));
            await f.Root.SetBound(true, default);
            f.app = LogFiles.OpenApp(f.Pc.At("logs"));
            return f;
        }
        internal PairLoop NewLoop(VolumeFeed volume) => new(Pair, Db, volume, Pc.Files, _ => new((Reader, Cloud)), SettingsParser.Load(), Log, TimeProvider.System,
            () => Root.State(true), Root.SetBound);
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
            var errors = engineLog.Where(line => line.Split(LogLine.FieldSeparator) is [_, "Rename", ..]).ToArray();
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
