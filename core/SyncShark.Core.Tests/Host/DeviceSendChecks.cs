using System.Collections.Concurrent;
using System.Reflection;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Host;
using static SyncShark.Core.Tests.Harness.SqlTrace;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>What a device sends of its activity to the device history, to which account, and when.</summary>
internal static class DeviceSendChecks
{
    private const string A = "account", B = "other", Reserved = "/Sync Shark Activity", Viewer = "f00d0000000000000000000000000006";
    private const int Stretch = 400;

    public static Task Run() => Check.All(
        new(nameof(OwnFilesOnly), OwnFilesOnly),
        new(nameof(LiveRun), LiveRun),
        new(nameof(StopDuringSend), StopDuringSend),
        new(nameof(FirstSendFails), FirstSendFails),
        new(nameof(FiveMinutes), FiveMinutes),
        new(nameof(WaitLines), WaitLines),
        new(nameof(Requests), Requests),
        new(nameof(RequestDuringSend), RequestDuringSend),
        new(nameof(RequestWhileHeld), RequestWhileHeld),
        new(nameof(EverySendFails), EverySendFails),
        new(nameof(MovedPair), MovedPair),
        new(nameof(RemovedBeforeFirstSend), RemovedBeforeFirstSend),
        new(nameof(RenamedDevice), RenamedDevice),
        new(nameof(Disconnected), Disconnected),
        new(nameof(NothingChanged), NothingChanged),
        new(nameof(ChangedLastPiece), ChangedLastPiece),
        new(nameof(DeletedFolder), DeletedFolder),
        new(nameof(LostReply), LostReply),
        new(nameof(VanishedWhileListed), VanishedWhileListed),
        new(nameof(Expired), Expired),
        new(nameof(LastName), () => LastName(false)),
        new(nameof(LastName) + " after restart", () => LastName(true)),
        new(nameof(Cuts), () => Cuts(12)),
        new(nameof(Cuts) + " longer", () => Cuts(120)),
        new(nameof(PairReads), () => PairReads(2)),
        new(nameof(PairReads) + " more runs", () => PairReads(20)),
        new(nameof(ExpiryResults), ExpiryResults),
        new(nameof(LastItem), LastItem),
        new(nameof(FullDisk), FullDisk),
        new(nameof(UnpluggedDrive), UnpluggedDrive),
        new(nameof(UnsavedResume), UnsavedResume),
        new(nameof(SameFacts), SameFacts),
        new(nameof(ManyFiles), ManyFiles),
        new(nameof(OtherAccount), OtherAccount),
        new(nameof(ObservedOnly), ObservedOnly),
        new(nameof(LongPaths), LongPaths),
        new(nameof(FittedReport), FittedReport),
        new(nameof(TwoLookers), TwoLookers));

    /// <summary>One account of the fake Dropbox, with every call of the sender in order.</summary>
    internal sealed class Cloud
    {
        internal readonly FakeDropbox Box;
        internal readonly ConcurrentQueue<(string Call, string Path)> Calls = [];
        internal volatile bool Refuses;
        internal volatile Task? Held;
        /// <summary>Holds an upload before it takes effect.</summary>
        internal Func<CancellationToken, Task>? BeforeUpload;
        /// <summary>Runs after the first page of a listing, which then finds no folder any more.</summary>
        internal volatile Action? AfterFirstPage;
        internal readonly IAccountFiles Files;
        internal Cloud(TimeProvider clock, TimeSpan offset) : this(new(clock) { ServerOffset = offset }) { }
        internal Cloud(FakeDropbox box)
        {
            Box = box;
            Files = new HomeSpace(Watched<IRemoteReader>(), Watched<IRemoteWriter>());
        }
        private T Watched<T>() where T : class
        {
            var made = DispatchProxy.Create<T, Watch>();
            ((Watch)(object)made).Cloud = this;
            return made;
        }
        internal string[] Of(string call) => [.. Calls.Where(made => made.Call == call).Select(made => made.Path)];
        internal string[] Uploads => Of(nameof(IRemoteWriter.UploadAsync));
        /// <summary>The files directly in a folder, by name; none when there is no such folder.</summary>
        internal Dictionary<string, byte[]> In(string folder)
        {
            try { return Box.Snapshot(folder, recursive: false).Entries.Where(entry => entry.Facts is { IsFolder: false }).ToDictionary(entry => PathNames.Name(entry.Path), entry => Bytes(entry.Facts!.Rev!)); }
            catch (FileNotFoundException) { return []; }
        }
        private byte[] Bytes(string rev)
        {
            using var content = (MemoryStream)Box.OpenRevision(rev);
            return content.ToArray();
        }
    }

    public class Watch : DispatchProxy
    {
        internal Cloud Cloud = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var name = method!.Name;
            if (name == nameof(IRemoteReader.NewHash)) Cloud.Calls.Enqueue((name, string.Empty));
            foreach (var path in args is null or [] ? [] : args[0] switch {
                IReadOnlyList<UploadItem> items => items.Select(item => item.RemotePath), IReadOnlyList<DeleteItem> items => items.Select(item => item.RemotePath), string text => [text], _ => [] })
                Cloud.Calls.Enqueue((name, path));
            if (name == nameof(IRemoteWriter.UploadAsync)) return Uploaded((IReadOnlyList<UploadItem>)args![0]!, (CancellationToken)args[1]!);
            var answer = method.Invoke(Cloud.Box, args);
            if (name == nameof(IRemoteReader.WaitForChangeAsync)) Cloud.Held = (Task)answer!;
            return name == nameof(IRemoteReader.ChildrenAsync) && Cloud.AfterFirstPage != null ? Vanishing((IAsyncEnumerable<RemotePage>)answer!) : answer;
        }
        private async Task<IReadOnlyList<WriteResult>> Uploaded(IReadOnlyList<UploadItem> items, CancellationToken ct)
        {
            if (Cloud.BeforeUpload is { } held) await held(ct).WaitAsync(ct);
            return Cloud.Refuses ? [.. items.Select(_ => new WriteResult(Outcome.Permanent, null, "full", null))] : await Cloud.Box.UploadAsync(items, ct);
        }
        private async IAsyncEnumerable<RemotePage> Vanishing(IAsyncEnumerable<RemotePage> pages)
        {
            await foreach (var page in pages)
            {
                yield return page;
                Check.Require(page.HasMore, "The fixture lists only one page");
                Cloud.AfterFirstPage!();
                Cloud.AfterFirstPage = null;
                throw new FileNotFoundException();
            }
        }
    }

    /// <summary>A host with two connected accounts, whose clock moves only when the check moves it. Pairs start paused so the check chooses when real logging begins.</summary>
    private sealed class Device : IAsyncDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
        internal readonly FakeTimeProvider Clock = new();
        internal readonly Dictionary<string, Cloud> Clouds;
        internal readonly List<string> Connected = [A, B];
        internal Server Host { get; private set; } = null!;
        internal readonly EngineSettings Settings;
        internal readonly string Id;
        internal string Own => Reserved + "/" + Id;
        internal string Logs => Path.Combine(folder.FullName, ResourceNames.LogsFolder);
        private Device(TimeSpan offset, Device? beside)
        {
            Settings = SettingsParser.Load() with { Clock = Clock, DeviceHistoryPieceBytes = Stretch };
            Clouds = beside?.Clouds.ToDictionary(cloud => cloud.Key, cloud => new Cloud(cloud.Value.Box)) ?? new() { [A] = new(Clock, offset), [B] = new(Clock, offset) };
            Directory.CreateDirectory(Logs);
            Id = new DeviceStore(folder.FullName).DeviceId();
        }
        /// <summary>A device that has not started yet, with a Dropbox of its own or that of the one <paramref name="beside"/> it.</summary>
        internal static Device Off(TimeSpan offset = default, Device? beside = null) => new(offset, beside);
        /// <summary>A started device that sends to the first account only, and one pair of it that runs and has nothing to do.</summary>
        internal static async Task<(Device, PairDef)> Running(string name = "Pair")
        {
            var made = Off();
            made.Connected.Remove(B);
            await made.Start(storeClock: made.Clock);
            var pair = await made.AddPaused(name);
            made.Clock.AdvanceSave();
            await made.Host.Pause(pair, false, default);
            await HostWaits.Idle(made.Host, pair.Id);
            await made.Rest();
            return (made, made.Host.Store!.Pairs.Find(pair.Id)!);
        }
        /// <summary>Sends to the first account what is not there yet, and lets the five minutes pass.</summary>
        internal async Task Rest()
        {
            // One comparison can find a change, the next one sends it, and the third one starts when that send is over.
            for (var writes = -1; writes != Clouds[A].Uploads.Length;)
            {
                writes = Clouds[A].Uploads.Length;
                for (var time = 0; time < 3; time++) await Comparisons(made => Compared(this, () => made() != 0));
            }
            await Sent(A);
            Elapse(Pause);
        }
        internal static async Task<Device> Open()
        {
            var made = Off();
            await made.Start();
            return made;
        }
        internal async Task Start(IRemoteReader? reader = null, TimeProvider? storeClock = null)
        {
            var store = Path.Combine(folder.FullName, ResourceNames.DatabaseFile);
            var files = new LocalWrites { DriveImageRoot = folder.CreateSubdirectory("Drive images").FullName, RecoveryRoot = Convergence.PcUser.Bin, DownloadNotes = ResourceNames.DownloadNotes(store) };
            Host = new(account => Task.FromResult<(IRemoteReader, IRemoteWriter, IAccountFiles?)>((reader ?? Clouds[account].Box, Clouds[account].Box, Clouds[account].Files)), files, HostContractChecks.Fixture.Observe, Settings)
                { PublishTopology = _ => { }, EligibleRoot = (_, _) => false, SystemDeviceName = "Desk" };
            Host.Sender = new(Host, new(folder.FullName), () => [.. Connected]);
            Host.Attach(await Db.OpenAsync(store, default, storeClock ?? TimeProvider.System, files), null, store, Logs, () => { });
            await Host.StartAsync(default);
        }
        internal Task Stop() => HostWaits.Comes("the host stopped", Host.StopAsync(default));

        internal async Task<PairDef> AddPaused(string name, string account = A, string? wholeAccountRoot = null)
        {
            var pc = wholeAccountRoot ?? folder.CreateSubdirectory(name).FullName;
            var remote = wholeAccountRoot == null ? "/" + name : "";
            if (remote.Length != 0) Clouds[account].Box.User.CreateFolder(remote);
            var pair = new PairDef(ResourceNames.NewId(), name, pc, remote, "dropbox", account, new([], [], Paused: true, FirstSyncs: [new("", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes, Scanned: true)]), null, null);
            await Change(async () =>
            {
                var (roots, type) = await Host.ReadRoots(pair, default);
                await Host.Add(pair with { Roots = roots, LocalDriveType = type }, default);
            });
            return Host.Store!.Pairs.Find(pair.Id)!;
        }
        /// <summary>A change as each command of the app makes it.</summary>
        internal async Task Change(Func<Task> apply) => await Host.Mutate(async () => { await apply(); return new(ApiResult.Ok); }, default);

        /// <summary>A link beside the pairs' folders that leads to a folder of its own.</summary>
        internal string Alias()
        {
            var alias = Path.Combine(folder.FullName, "alias");
            Directory.CreateSymbolicLink(alias, folder.CreateSubdirectory("real").FullName);
            return alias;
        }

        internal string LogOf(string pair, string run) => Path.Combine(Logs, pair + "-" + run + ".log");
        internal static string Uploaded(string path) => LogLine.Effect(nameof(Op.Upload), path, "", nameof(Outcome.Done), 5);
        /// <summary>Lines at the end of a log, which starts with the line that names its account.</summary>
        internal void Append(string pair, string run, string? account, DateTimeOffset at, params string[] lines)
        {
            var path = LogOf(pair, run);
            if (account != null && !File.Exists(path)) lines = [LogLine.Of(LogLine.StageKind, LogLine.LogAccount, "", account, LogLine.EndedOutcome), .. lines];
            File.AppendAllLines(path, lines.Select(line => at.ToString(LogLine.TimestampFormat) + LogLine.FieldSeparator + line));
        }
        /// <summary>A pair writes to its log, and the sender hears of it as from the running pair.</summary>
        internal void Write(string pair, string run, string account, params string[] lines)
        {
            Append(pair, run, account, Clock.GetUtcNow(), lines);
            foreach (var line in lines) Host.Sender!.Written(account, RunEvent.Parse(line));
        }
        internal string[] Many(string name, int count = 12) => [.. Enumerable.Range(0, count).Select(number => Uploaded($"{name} {number}.txt"))];

        internal void Elapse(TimeSpan span)
        {
            var over = false;
            using var timer = Clock.CreateTimer(_ => over = true, null, span, Timeout.InfiniteTimeSpan);
            while (!over) Clock.AdvanceToNextTimer();
        }
        internal TimeSpan Pause => TimeSpan.FromMinutes(Settings.DeviceHistorySendMinutes);
        /// <summary>The five minutes pass, and a line that by itself is nothing to send makes the sender look.</summary>
        internal void Lapse(string account, TimeSpan? span = null)
        {
            Elapse(span ?? Pause);
            Host.Sender!.Written(account, RunEvent.Parse(LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRepair), "", "", LogLine.InProgressOutcome)));
        }
        internal Task Listens(string account) => HostWaits.Until("the sender listened", () => Clouds[account].Held is { IsCompleted: false });

        /// <summary>Waits until the account holds exactly the pieces of its local logs, without any other file of this device, and gives the record beside them.</summary>
        internal async Task<DeviceRecord> Sent(string account)
        {
            Dictionary<string, byte[]> expected = [];
            foreach (var (pair, run, file) in LogFiles.Kept(Logs))
            {
                using var source = new StreamReader(LogFiles.ReadLog(file.FullName));
                if (source.ReadLine()?.Contains(LogLine.LogAccount + "\t\t" + account + "\t") == true && ResourceNames.IsId(run))
                    await foreach (var piece in ActivityPieces.CutAsync(file.FullName, 0, Settings, default))
                        if (piece.Written >= Clock.GetUtcNow().AddDays(-Settings.LogRetentionDays)) expected.Add($"{pair}-{run}-{piece.Number}.log.gz", piece.Content);
            }
            Dictionary<string, byte[]> there = [];
            await Check.Within("Dropbox held the pieces of the local logs", async ct =>
            {
                while (!(there = Clouds[account].In(Own)).ContainsKey("device.json") || there.Count != expected.Count + 1 || expected.Any(piece => !there.TryGetValue(piece.Key, out var content) || !content.SequenceEqual(piece.Value)))
                {
                    ct.ThrowIfCancellationRequested();
                    await Task.Yield();
                }
            }, state: () => $"expected {string.Join(", ", expected.Keys)}; there are {string.Join(", ", there.Keys)}; calls {string.Join(" | ", Clouds[account].Calls)}");
            return await DeviceRecord.ReadAsync(new MemoryStream(there["device.json"]), default);
        }
        /// <summary>Another device asks. What is to be sent must be in the log before: a line written while a send runs can miss it.</summary>
        internal void Ask(string account, byte version, string viewer = Viewer)
        {
            var path = Reserved + "/request-" + Id + "-" + viewer;
            if (version == 1) Clouds[account].Box.User.Create(path, [version]); else Clouds[account].Box.User.Edit(path, [version]);
        }

        public async ValueTask DisposeAsync()
        {
            await Stop();
            foreach (var (account, cloud) in Clouds)
                foreach (var (call, path) in cloud.Calls.Where(made => made.Call is nameof(IRemoteWriter.UploadAsync) or nameof(IRemoteWriter.DeleteAsync)))
                    Check.Require(path == Own + "/device.json" || path.StartsWith(Own + "/", StringComparison.Ordinal) && DevicePaths.PieceOf(path[(Own.Length + 1)..]) != null, $"{call} in {account} touched {path}, which is not this device's own");
            foreach (var call in Clouds.Values.SelectMany(cloud => cloud.Calls).Select(made => made.Call).Distinct())
                Check.Require(call is nameof(IRemoteReader.NewHash) or nameof(IRemoteWriter.UploadAsync) or nameof(IRemoteWriter.DeleteAsync) or nameof(IRemoteReader.ChildrenAsync) or nameof(IRemoteReader.ContinueAsync) or nameof(IRemoteReader.WaitForChangeAsync) or nameof(IRemoteReader.DownloadAsync), $"The sender called {call}");
            folder.Delete(true);
        }
    }

    private static string Piece(Device d, string pair, string run, int number) => $"{d.Own}/{pair}-{run}-{number}.log.gz";

    // Logs of a gone pair go too. A log that names no account, one of another account and one with a malformed ID stay, and hold up nothing.
    private static async Task OwnFilesOnly()
    {
        await using var d = Device.Off();
        string run = ResourceNames.NewId(), bare = ResourceNames.NewId(), upper = new string('0', ResourceNames.IdLength - 1) + 'A'; // The first of the listed logs.
        var now = d.Clock.GetUtcNow();
        d.Append("gone", run, A, now, d.Many("first", 20));
        d.Append("gone", bare, null, now, Device.Uploaded("without an account.txt"));
        d.Append("gone", upper, A, now, Device.Uploaded("malformed.txt"));
        d.Append("elsewhere", run, B, now, Device.Uploaded("of the other account.txt"));
        d.Append("nobody", run, "connection-unknown", now, Device.Uploaded("of no connected account.txt"));
        d.Clouds[A].Box.User.Create(Reserved + "/" + Viewer + "/device.json", [1]);
        await d.Start();
        var record = await d.Sent(A);
        Check.Require(record is { Name: "Desk", Pairs: [{ Id: "gone", Name: "gone" }] } && record.Id == d.Id, $"The record of the first account is {record}");
        Check.Require((await d.Sent(B)).Pairs is [{ Id: "elsewhere" }], "The other account did not get its own log only");
        Check.Require(d.Clouds[A].Uploads[0] == d.Own + "/device.json" && d.Clouds[A].Uploads.Length > 4 && d.Clouds[A].Uploads.Count(path => path == d.Own + "/device.json") == 1, "The record did not go before the pieces, or the log has too few");
        Check.Require(d.Clouds[A].Uploads.Where(path => DevicePaths.PieceOf(PathNames.Name(path)) != null).Select(path => DevicePaths.PieceOf(PathNames.Name(path))!.Value.Number) is var order && order.SequenceEqual(order.Order()), "The pieces did not go in order");
    }

    // The way a line of a running pair takes to the sender, and the log of a pair that has just started.
    private static async Task LiveRun()
    {
        await using var d = await Device.Open();
        await Idle(d);
        d.Elapse(d.Pause);
        var pair = await d.AddPaused("Pair");
        await HostWaits.Until("the record named the pair", () => System.Text.Encoding.UTF8.GetString(d.Clouds[A].In(d.Own)["device.json"]).Contains(pair.Id));
        await d.Host.Pause(pair, false, default);
        d.Ask(A, 1);
        await HostWaits.Until("a piece of the running pair's log arrived", () => d.Clouds[A].In(d.Own).Keys.Any(name => name.StartsWith(pair.Id, StringComparison.Ordinal)));
        await d.Host.Pause(d.Host.Store!.Pairs.Find(pair.Id)!, true, default);
        d.Ask(A, 2);
        await d.Sent(A); // The last lines of a paused pair go too.
    }

    // The generated move crosses the pair in both directions. The sender shares its account, not its reader.
    internal static async Task RandomSync(int seed)
    {
        var template = SyncShark.Cases.Tests.Convergence.Cases.Rows.Single(row => row.Random?.Family == RandomFamily.Moves);
        var row = CaseGenerator.Generate(template, RandomFamily.Moves, seed);
        var device = Device.Off();
        using var pc = new Convergence.PcUser(device.Clock);
        await using var d = device; // Stop the host before disposing its PC root.
        d.Connected.Remove(B);
        var cloud = d.Clouds[A];
        var reader = new Loop.PairLoopChecks.Reader(cloud.Box);
        await d.Start(reader, d.Clock);
        await Idle(d);
        var pair = await d.AddPaused(row.Id, wholeAccountRoot: pc.Root);
        d.Clock.AdvanceSave();
        await d.Host.Pause(pair, false, default);
        await HostWaits.Idle(d.Host, pair.Id);
        var log = d.Host.CurrentLog(pair.Id)!;
        var store = d.Host.Store!;
        var piece = Piece(d, pair.Id, log.Id, 0);
        var move = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cloud.BeforeUpload = _ => cloud.Uploads.Last() == piece ? move.Task : Task.CompletedTask;
        foreach (Stimulus step in row.Steps)
        {
            d.Clock.AdvanceSave();
            if (step.Operation == StimulusKind.Move)
            {
                d.Ask(A, 1);
                await HostWaits.Until("the first piece was in flight", () => cloud.Uploads.Contains(piece));
            }
            if (step.Side == Side.Local) pc.Apply("", step);
            else World.ChangeRemote(cloud.Box.User, pair.RemoteRoot, step);
            if (step.Operation == StimulusKind.Move) move.SetResult();
            var path = step.Target ?? step.Path;
            var key = PathNames.Key(path);
            await HostWaits.Until($"seed {seed}: synced {path}", () => store.Pairs.Find(pair.Id, key)?.Base != null);
            await HostWaits.Idle(d.Host, pair.Id);
        }
        await HostWaits.Until("the piece arrived during the move test", () => cloud.In(d.Own).ContainsKey(PathNames.Name(piece)));
        d.Ask(A, 2); // The first send took its snapshot before the move.
        await d.Sent(A);
        await Loop.ExclusionLoopChecks.Until(async () => await store.Observed.RemoteCursorAsync(pair.Id, default) == cloud.Box.HeadCursor(pair.RemoteRoot),
            "the pair read the sender's changes");
        await HostWaits.Idle(d.Host, pair.Id);
        await CheckSyncEnd(row, seed, pair, cloud.Box, store);
        d.Clock.AdvanceSave();
        await d.Host.Pause(store.Pairs.Find(pair.Id)!, true, default);
        var repairs = File.ReadLines(log.Path).Count(line => RunEvent.TryParseStored(line, out _, out var item) && item.RepairStage && item.Outcome == LogLine.InProgressOutcome);
        var lists = reader.Calls[nameof(IRemoteReader.ListAsync)];
        Check.Require(repairs == 1 && lists == 1 && store.Pairs.RepairOwed(pair.Id) == null, $"Expected only startup, got {repairs} Repairs and {lists} listings");
    }

    private static async Task CheckSyncEnd(CaseRow row, int seed, PairDef pair, FakeDropbox box, Db store)
    {
        var reserved = PathNames.Key(IgnoreRule.Reserved.Value);
        await foreach (var item in store.Observed.SubtreeAsync(pair.Id, reserved, default))
            throw new InvalidDataException($"Reserved row: {item.Path}");
        var remote = TreeCompare.Remote(box, pair.RemoteRoot).Tree.Where(entry => !PathNames.IsSelfOrUnderKey(PathNames.Key(entry.Path), reserved));
        // Only the chosen pair runs here, without the nested pair's mount folder.
        var expected = row.Expected.Single(end => end.Pair == row.Steps[0].Pair).PcTree.Where(entry => entry.Bytes != null).ToArray();
        Check.Require(expected.Length != 0, "The generated move left no file to check");
        TreeCompare.Equal(expected, Convergence.PcUser.Local(pair.LocalRoot), $"seed {seed}: device");
        TreeCompare.Equal(expected, remote, $"seed {seed}: Dropbox");
    }

    private static async Task StopDuringSend()
    {
        await using var d = await Device.Open();
        await Idle(d);
        var pair = await d.AddPaused("Pair");
        await d.Host.Pause(pair, false, default);
        await HostWaits.Idle(d.Host, pair.Id);
        using var cancelling = new CountdownEvent(d.Connected.Count);
        var sending = d.Connected.ToDictionary(id => id, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        using var drained = new CountdownEvent(d.Connected.Count);
        using var release = new ManualResetEventSlim();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var account in d.Connected)
        {
            d.Clouds[account].BeforeUpload = ct => {
                // The callback registered first runs after the one that throws.
                if (account == A) ct.Register(() => cancelled.SetResult());
                ct.Register(() => {
                    cancelling.Signal();
                    if (!cancelling.Wait(Check.HangLimit)) return;
                    if (account == A) throw new IOException("sender cancellation");
                });
                sending[account].SetResult();
                // Neither upload can return before both accounts have been told to stop.
                if (cancelling.Wait(Check.HangLimit) && (account != A || release.Wait(Check.HangLimit))) drained.Signal();
                return Task.CompletedTask;
            };
            d.Write(pair.Id, ResourceNames.NewId(), account, Device.Uploaded("one.txt"));
            d.Ask(account, 1);
        }
        await HostWaits.Comes("both uploads in progress", Task.WhenAll(sending.Values.Select(s => s.Task)));
        var versions = d.Clouds.Values.Select(c => c.Box.History.Count).ToArray();
        var stopping = d.Stop();
        try
        {
            await HostWaits.Comes("the failing cancellation finished", cancelled.Task, stopping);
            var pairs = await d.Host.List(default);
            Check.Require(!stopping.IsCompleted && d.Host.Progress(pair.Id) != null && pairs.Any(p => p.Id == pair.Id),
                "Shutdown closed the pair or store before the held upload finished");
        }
        finally { release.Set(); }
        try { await stopping; throw new InvalidDataException("The sender did not fail at shutdown"); }
        catch (AggregateException error) when (error.Flatten().InnerExceptions.Any(e => e.Message == "sender cancellation")) { }
        Check.Require(drained.IsSet, "Shutdown did not drain both uploads together");
        Check.Require(versions.SequenceEqual(d.Clouds.Values.Select(c => c.Box.History.Count)), "A stopped upload wrote a version");
        Check.Require(d.Host.Store == null && d.Host.Progress(pair.Id) == null, "The sender failure left the pair or store open");
    }

    private static async Task FirstSendFails()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        d.Append("pair", ResourceNames.NewId(), A, d.Clock.GetUtcNow(), Device.Uploaded("one.txt"));
        var cloud = d.Clouds[A];
        cloud.Refuses = true;
        await d.Start();
        await HostWaits.Until("the missing request folder was listed", () => cloud.Of(nameof(IRemoteReader.ChildrenAsync)).Contains(Reserved));
        Check.Require(cloud.Uploads.Length == 1 && cloud.In(Reserved).Count == 0, "A failed first write left a file");
        cloud.Refuses = false;
        await HostWaits.Until("the existing retry advanced to the next send", () => {
            d.Clock.AdvanceToNextTimer();
            return cloud.Uploads.Length > 1;
        });
        await d.Sent(A);
        Check.Require(cloud.Uploads.Length == 3, "The first record and piece were not sent exactly once after recovery");
    }

    private static async Task FiveMinutes()
    {
        await using var d = await Device.Open();
        var run = ResourceNames.NewId();
        await Idle(d);
        d.Elapse(d.Pause);
        var before = d.Clouds[A].Uploads.Length;
        d.Write("pair", run, A, Device.Uploaded("one.txt"));
        await d.Sent(A); // At once after a quiet spell.
        var sent = d.Clouds[A].Uploads.Length;
        for (var line = 0; line < 20; line++) d.Write("pair", run, A, Device.Uploaded($"more {line}.txt"));
        await d.Listens(A);
        d.Lapse(A, d.Pause - TimeSpan.FromTicks(1));
        await Passed(d);
        Check.Require(d.Clouds[A].Uploads.Length == sent && sent == before + 2, $"{d.Clouds[A].Uploads.Length - before} writes before the five minutes were over");
        d.Lapse(A, TimeSpan.FromTicks(1));
        await d.Sent(A);
        var pieces = d.Clouds[A].Uploads[sent..];
        Check.Require(pieces.Length == pieces.Distinct().Count() && pieces.Length > 2, "One send wrote a piece twice: " + string.Join(", ", pieces));
        // With nothing left it no longer listens: a change there wakes nobody.
        await Idle(d);
        Check.Require(d.Clouds[A].Held is null or { IsCompleted: true }, "The sender listens although nothing waits");
    }

    // A request to another device ends the held connection. That the sender then holds the next one shows that it has looked and found no try due.
    private static async Task Passed(Device d)
    {
        var held = d.Clouds[A].Held;
        d.Clouds[A].Box.User.Create(Reserved + "/request-" + Viewer + "-" + d.Id, [1]);
        await HostWaits.Until("the sender listened on after a request to another device", () => d.Clouds[A].Held is { IsCompleted: false } next && next != held);
    }

    // A change of the app that leaves the record as it is: each account's sender looks at the record once, but only when nothing waits to be sent.
    private static async Task Idle(Device d, bool sent = true)
    {
        if (sent) foreach (var account in d.Connected) await d.Sent(account);
        var asked = 0;
        await TraceOpened(_ => { }, async () =>
        {
            await d.Change(() => Task.CompletedTask);
            await HostWaits.Until("no account had anything to send", () => Volatile.Read(ref asked) >= d.Connected.Count);
        }, _ => Interlocked.Increment(ref asked));
    }

    // Starts the device with these lines in a log, and waits until they are sent.
    private static async Task<string> Started(Device d, params string[] lines)
    {
        var run = ResourceNames.NewId();
        d.Append("pair", run, A, d.Clock.GetUtcNow(), lines);
        await d.Start();
        await Idle(d);
        return run;
    }

    private static async Task WaitLines()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        var run = await Started(d, Device.Uploaded("one.txt"));
        d.Write("pair", run, A, LogLine.Of(nameof(RunEventKind.Wait), "list", "", "", nameof(Outcome.Transient)), LogLine.Of(LogLine.StageKind, nameof(TextKey.StageRepair), "", "", LogLine.InProgressOutcome));
        await Idle(d, sent: false);
        d.Elapse(d.Pause);
        d.Write("pair", run, A, Device.Uploaded("two.txt"));
        await d.Sent(A);
        Check.Require(d.Clouds[A].In(d.Own).Count == 2, "The lines did not go together");
    }

    // A request that finds nothing to send waits for something; once used it causes nothing more.
    private static async Task Requests()
    {
        await using var d = Device.Off();
        var run = await Started(d, Device.Uploaded("one.txt"));
        var at = d.Clock.GetUtcNow();
        d.Ask(A, 1);
        d.Write("pair", run, A, Device.Uploaded("two.txt"));
        await d.Sent(A);
        var sent = d.Clouds[A].Uploads.Length;
        d.Write("pair", run, A, Device.Uploaded("three.txt"));
        await d.Listens(A);
        Check.Require(d.Clouds[A].Uploads.Length == sent && d.Clock.GetUtcNow() == at, "A used request was used again");
        await Passed(d);
        d.Ask(A, 2);
        await d.Sent(A);
        Check.Require(d.Clouds[A].Uploads.Length == sent + 1 && d.Clock.GetUtcNow() == at, "A new version of the request was not answered once and at once");
    }

    private static async Task RequestDuringSend()
    {
        await using var d = await Device.Open();
        var run = ResourceNames.NewId();
        await Idle(d);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously), go = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = Piece(d, "pair", run, 0);
        d.Clouds[A].BeforeUpload = _ =>
        {
            if (d.Clouds[A].Uploads.Last() != first) return Task.CompletedTask;
            started.TrySetResult();
            return go.Task;
        };
        d.Ask(A, 1);
        d.Write("pair", run, A, Device.Uploaded("one.txt"));
        await HostWaits.Comes("the send began", started.Task);
        d.Write("pair", run, A, d.Many("during"));
        d.Ask(A, 2);
        go.SetResult();
        var at = d.Clock.GetUtcNow();
        await d.Sent(A);
        Check.Require(d.Clock.GetUtcNow() == at && d.Clouds[A].Uploads.Count(path => path == first) == 2, "The requests did not get two immediate answers");
    }

    private static async Task RequestWhileHeld()
    {
        await using var d = await Device.Open();
        var run = ResourceNames.NewId();
        await Idle(d);
        d.Write("pair", run, A, Device.Uploaded("one.txt"));
        await d.Listens(A);
        await d.Host.SetRunnersHeldAsync(true, default);
        Check.Require(d.Clouds[A].Held!.IsCompleted, "The sender listens while sync is held");
        var calls = d.Clouds[A].Calls.Count;
        d.Ask(A, 1);
        d.Write("pair", run, A, Device.Uploaded("two.txt"));
        await d.Change(() => Task.CompletedTask);
        d.Elapse(d.Pause);
        Check.Require(d.Clouds[A].Calls.Count == calls, "The sender called Dropbox while sync was held");
        await d.Host.SetRunnersHeldAsync(false, default);
        await Idle(d);

        // The first release was due by time, so the request still has to be heard and used.
        d.Write("pair", run, A, Device.Uploaded("three.txt"));
        await Idle(d);
        var cloud = d.Clouds[A];
        var before = cloud.Box.Snapshot(d.Own).Entries;
        d.Write("pair", run, A, Device.Uploaded("four.txt"));
        await d.Listens(A);
        await Passed(d);

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cloud.BeforeUpload = _ =>
        {
            if (DevicePaths.PieceOf(PathNames.Name(cloud.Uploads.Last()))?.Run != run) return Task.CompletedTask;
            return started.TrySetResult() ? release.Task : Task.CompletedTask;
        };
        try
        {
            d.Lapse(A);
            await HostWaits.Comes("the changed log piece was in flight", started.Task);
            await HostWaits.Comes("the hold stopped the upload", d.Host.SetRunnersHeldAsync(true, default));
        }
        finally
        {
            cloud.BeforeUpload = null;
            release.TrySetResult();
        }
        Check.Require(before.SequenceEqual(cloud.Box.Snapshot(d.Own).Entries), "The interrupted upload changed the device folder");
        d.Elapse(d.Pause); // The cancelled upload counted as a try.
        var lists = cloud.Of(nameof(IRemoteReader.ChildrenAsync)).Count(path => path == d.Own);
        await d.Host.SetRunnersHeldAsync(false, default);
        await d.Sent(A);
        Check.Require(cloud.Of(nameof(IRemoteReader.ChildrenAsync)).Count(path => path == d.Own) == lists + 1,
            "The interrupted snapshot was not compared again on release");
    }

    private static async Task EverySendFails()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        d.Clouds[A].Refuses = true;
        d.Clouds[A].Box.User.CreateFolder(Reserved);
        await d.Start();
        var pair = await d.AddPaused("Pair");
        var run = ResourceNames.NewId();
        var definition = d.Host.Store!.Pairs.Find(pair.Id)!;
        await d.Listens(A);
        for (var tries = 1; tries <= 4; tries++)
        {
            await HostWaits.Until($"try {tries} was made", () => d.Clouds[A].Uploads.Length >= tries);
            for (var line = 0; line < 10; line++) d.Write(pair.Id, run, A, Device.Uploaded($"{tries} {line}.txt"));
            await d.Listens(A);
            Check.Require(d.Clouds[A].Uploads.Length == tries, $"{d.Clouds[A].Uploads.Length} writes after {tries} tries");
            if (tries == 3) d.Ask(A, 1); // A request brings one try, without the clock.
            else d.Lapse(A);
        }
        await HostWaits.Until("the last try was made", () => d.Clouds[A].Uploads.Length == 5);
        var log = await File.ReadAllBytesAsync(d.LogOf(pair.Id, run));
        Check.Require(d.Host.Store.Pairs.Find(pair.Id) is { LastError: null } same && same.Name == definition.Name && same.Rules.Paused && d.Host.Store.Pairs.RepairOwed(pair.Id) == null, "A failed send changed the pair");
        d.Clouds[A].Refuses = false;
        d.Lapse(A);
        Check.Require((await d.Sent(A)).Pairs is [{ Name: "Pair" }] && (await File.ReadAllBytesAsync(d.LogOf(pair.Id, run))).AsSpan().StartsWith(log), "The failed sends changed the log or lost the pair");
    }

    // Neither a line nor the new name of a pair that moved goes to the account it left, and the old history does not follow it.
    private static async Task MovedPair()
    {
        await using var d = await Device.Open();
        var pair = await d.AddPaused("First name");
        var (old, next) = (ResourceNames.NewId(), ResourceNames.NewId());
        d.Write(pair.Id, old, A, d.Many("old"));
        d.Ask(A, 1);
        Check.Require((await d.Sent(A)).Pairs is [{ Name: "First name" }], "The pair's first name did not arrive");
        d.Clouds[B].Box.User.CreateFolder("/Second");
        await d.Change(async () =>
        {
            var target = d.Host.Store!.Pairs.Find(pair.Id)! with { Name = "Second name", ConnectionId = B, RemoteRoot = "/Second" };
            await d.Host.Root(target, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), await d.Host.ReadRoots(target, default), default);
        });
        Check.Require(d.Host.Store!.Pairs.Find(pair.Id) is { ConnectionId: B, Name: "Second name", Rules.Paused: true }, "The fixture did not move the pair");
        d.Write(pair.Id, next, B, Device.Uploaded("new.txt"));
        d.Ask(B, 1);
        // A late line in the old log, which names the account by its first line only.
        d.Append(pair.Id, old, null, d.Clock.GetUtcNow(), Device.Uploaded("late.txt"));
        d.Host.Sender!.Written(A, RunEvent.Parse(Device.Uploaded("late.txt")));
        d.Ask(A, 2);
        DeviceRecord first = await d.Sent(A), second = await d.Sent(B);
        Check.Require(first.Pairs is [{ Name: "First name" }] && second.Pairs is [{ Name: "Second name" }], $"The names are {first.Pairs[0].Name} and {second.Pairs[0].Name}");
        Check.Require(first.Report is [] && second.Report is [{ Local: "First name", Remote: "Second", Paused: true, Attention: false, Total: 0, Preview: [] }], "The reports do not follow the moved pair");
        await d.Stop();
        await d.Start();
        d.Write(pair.Id, old, A, Device.Uploaded("after a restart.txt"));
        Check.Require((await d.Sent(A)).Pairs is [{ Name: "First name" }], "A restart lost the name that was sent here last");
    }

    private static async Task RemovedBeforeFirstSend()
    {
        await using var d = await Device.Open();
        await d.Sent(A);
        await d.Host.SetRunnersHeldAsync(true, default);
        var pair = await d.AddPaused("Short");
        d.Write(pair.Id, ResourceNames.NewId(), A, d.Many("short"));
        await d.Change(() => d.Host.Remove(pair.Id, OptionKeys.NowValue, default));
        d.Elapse(d.Pause);
        await d.Host.SetRunnersHeldAsync(false, default);
        Check.Require((await d.Sent(A)).Pairs is [var gone] && gone.Id == pair.Id && gone.Name == pair.Id, "The history of a removed pair has no pair");
        await d.Stop();
        d.Clouds[A].Box.User.Delete(Reserved);
        await d.Start();
        Check.Require((await d.Sent(A)).Pairs is [var again] && again.Id == pair.Id, "The history of a removed pair was not built again");
    }

    private static async Task RenamedDevice()
    {
        await using var d = await Device.Open();
        Check.Require((await d.Sent(A)).Name == "Desk", "The device did not get the system's name");
        await Idle(d);
        d.Elapse(d.Pause);
        await d.Change(() => d.Host.Store!.SetAppSettingsAsync(false, null, null, null, default, [], null, null, null, "Study"));
        await HostWaits.Until("the new name arrived", () => System.Text.Encoding.UTF8.GetString(d.Clouds[A].In(d.Own)["device.json"]).Contains("\"Study\""));
    }

    // Nothing goes to an account once it is disconnected; connected again, it gets what it lacks.
    private static async Task Disconnected()
    {
        await using var d = await Device.Open();
        await Idle(d);
        var run = ResourceNames.NewId();
        d.Write("pair", run, A, Device.Uploaded("one.txt"));
        await d.Listens(A);
        d.Connected.Remove(A);
        await d.Change(() => Task.CompletedTask);
        Check.Require(d.Clouds[A].Held!.IsCompleted, "The sender listens to an account that is disconnected");
        var calls = d.Clouds[A].Calls.Count;
        d.Elapse(d.Pause);
        d.Write("pair", run, A, Device.Uploaded("two.txt"));
        await d.Change(() => Task.CompletedTask);
        await Idle(d);
        Check.Require(d.Clouds[A].Calls.Count == calls, "The sender called an account that is disconnected");
        d.Connected.Add(A);
        await d.Change(() => Task.CompletedTask);
        await d.Sent(A);
    }

    private static async Task<(Device Device, string Run)> Restarting()
    {
        var d = Device.Off();
        var run = await Started(d, d.Many("before"));
        await d.Stop();
        return (d, run);
    }

    // The next line goes at once, since this start has not tried yet: it is the first and only write.
    private static async Task NothingChanged()
    {
        var (d, run) = await Restarting();
        await using var ended = d;
        var before = d.Clouds[A].Uploads.Length;
        await d.Start();
        await HostWaits.Until("the start compared", () => d.Clouds[A].Of(nameof(IRemoteReader.ChildrenAsync)).Last() == d.Own);
        d.Write("pair", run, A, Device.Uploaded("after.txt"));
        await d.Sent(A);
        var last = d.Clouds[A].In(d.Own).Keys.Select(name => DevicePaths.PieceOf(name)?.Number ?? 0).Max();
        Check.Require(d.Clouds[A].Uploads[before..].SequenceEqual([Piece(d, "pair", run, last)]) || d.Clouds[A].Uploads[before..].SequenceEqual([Piece(d, "pair", run, last - 1), Piece(d, "pair", run, last)]),
            "A restart sent what was there: " + string.Join(", ", d.Clouds[A].Uploads[before..]));
    }

    private static async Task ChangedLastPiece()
    {
        var (d, run) = await Restarting();
        await using var ended = d;
        var before = d.Clouds[A].Uploads.Length;
        d.Append("pair", run, A, d.Clock.GetUtcNow(), Device.Uploaded("same second.txt"));
        await d.Start();
        await d.Sent(A);
        Check.Require(d.Clouds[A].Uploads.Length - before is 1 or 2, "More than the end of the log was sent");
    }

    // The whole folder, and one piece in the middle.
    private static async Task DeletedFolder()
    {
        var (d, run) = await Restarting();
        await using var ended = d;
        d.Clouds[A].Box.User.Delete(Reserved);
        await d.Start();
        await d.Sent(A);
        await d.Stop();
        d.Clouds[A].Box.User.Delete(Piece(d, "pair", run, 1));
        var before = d.Clouds[A].Uploads.Length;
        await d.Start();
        await d.Sent(A);
        Check.Require(d.Clouds[A].Uploads[before..].SequenceEqual([Piece(d, "pair", run, 1)]), "More than the missing piece was sent");
        // Deleted while the app runs, it is noticed at the write that Dropbox refuses, and built again at the next try.
        d.Clouds[A].Box.User.Delete(d.Own);
        d.Elapse(d.Pause);
        var tries = d.Clouds[A].Uploads.Length;
        d.Write("pair", run, A, Device.Uploaded("refused.txt"));
        await HostWaits.Until("a write was refused", () => d.Clouds[A].Uploads.Length > tries);
        await d.Listens(A);
        d.Lapse(A);
        await d.Sent(A);
    }

    private static async Task LostReply()
    {
        await using var d = await Device.Open();
        await Idle(d); // The first send of this start is over, so the clock moves after its try.
        var pair = (await d.AddPaused("Pair")).Id;
        var run = ResourceNames.NewId();
        d.Write(pair, run, A, Device.Uploaded("one.txt"));
        d.Lapse(A);
        await Idle(d);
        var before = d.Clouds[A].Uploads.Length;
        d.Clouds[A].Box.Faults.Add(new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.LostAfterWrite));
        d.Write(pair, run, A, d.Many("lost"));
        d.Ask(A, 1);
        await HostWaits.Until("a write lost its reply", () => d.Clouds[A].Box.Faults.PendingCount == 0);
        await d.Listens(A);
        await d.Stop();
        Check.Require(d.Clouds[A].Held!.IsCompleted, "The sender listens after the host stopped");
        await d.Start();
        await d.Sent(A);
        var writes = d.Clouds[A].Uploads[before..];
        Check.Require(writes[0] == Piece(d, pair, run, 0) && writes.Distinct().Count() == writes.Length, "What had arrived was sent again: " + string.Join(", ", writes));
    }

    // A folder that goes away between two pages of its list gives a list that is not whole.
    private static async Task VanishedWhileListed()
    {
        var (d, _) = await Restarting();
        await using var ended = d;
        d.Clouds[A].AfterFirstPage = () => d.Clouds[A].Box.User.Delete(d.Own);
        var at = d.Clock.GetUtcNow();
        await d.Start();
        await HostWaits.Until("the folder vanished", () => d.Clouds[A].AfterFirstPage == null); // Until then Dropbox still equals the logs.
        await d.Sent(A);
        Check.Require(d.Clock.GetUtcNow() == at, "The sender waited");
    }

    // Dropbox's clock is two days ahead, and an upload corrects the times by that; the age of a piece is its age on this device.
    private static async Task Expired()
    {
        var offset = TimeSpan.FromDays(2);
        await using var d = Device.Off(offset);
        string run = ResourceNames.NewId(), past = ResourceNames.NewId();
        var now = d.Clock.GetUtcNow();
        d.Append("pair", run, A, now.AddDays(-31), d.Many("old"));
        d.Append("pair", run, A, now.AddDays(-29), d.Many("kept"));
        var user = d.Clouds[A].Box.User;
        void There(string path, double days) => user.Create(path, [1], (now.AddDays(-days) + offset).ToUnixTimeSeconds());
        There(Piece(d, "pair", past, 0), 31);
        There(d.Own + "/notes.txt", 400);
        There(Reserved + "/" + Viewer + "/pair-" + past + "-0.log.gz", 400);
        await d.Start();
        await HostWaits.Until("the pieces arrived", () => d.Clouds[A].Uploads.Length > 3);
        var deleted = d.Clouds[A].Of(nameof(IRemoteWriter.DeleteAsync));
        Check.Require(deleted.SequenceEqual([Piece(d, "pair", past, 0)]), "Deleted: " + string.Join(", ", deleted));
        Check.Require(d.Clouds[A].In(d.Own).ContainsKey("notes.txt") && d.Clouds[A].In(Reserved + "/" + Viewer).Count == 1, "A file that is not this device's own went");
        Check.Require(d.Clouds[A].Uploads.All(path => DevicePaths.PieceOf(PathNames.Name(path)) is not { Number: 0 or 1 }), "A piece older than the logs are kept was sent: " + string.Join(", ", d.Clouds[A].Uploads));
    }

    // A device record already named the pair, but its first piece waits until after the pair leaves.
    private static async Task LastName(bool restart)
    {
        await using var d = await Device.Open();
        await Idle(d);
        d.Elapse(d.Pause);
        var pair = await d.AddPaused("First");
        await HostWaits.Until("the name arrived", () => System.Text.Encoding.UTF8.GetString(d.Clouds[A].In(d.Own)["device.json"]).Contains("First"));
        await d.Host.SetRunnersHeldAsync(true, default);
        d.Write(pair.Id, ResourceNames.NewId(), A, Device.Uploaded("one.txt"));
        await d.Change(() => d.Host.Remove(pair.Id, OptionKeys.NowValue, default));
        Check.Require(d.Clouds[A].In(d.Own).Count == 1, "A piece arrived before removal");
        if (restart) { await d.Stop(); await d.Start(); }
        else { d.Elapse(d.Pause); await d.Host.SetRunnersHeldAsync(false, default); }
        Check.Require((await d.Sent(A)).Pairs is [{ Name: "First" } gone] && gone.Id == pair.Id, "Removal lost the last published name");
    }

    // Each nonempty piece yielded by the cutter costs one compression, even when the sender decides not to upload it.
    private static async Task Cuts(int lines)
    {
        await using var d = Device.Off();
        var run = ResourceNames.NewId();
        d.Append("pair", run, A, d.Clock.GetUtcNow(), d.Many("line", lines));
        await d.Start();
        await d.Sent(A);
        var listed = d.Clouds[A].Box.Snapshot(d.Own, recursive: false).Entries.Where(entry => DevicePaths.PieceOf(PathNames.Name(entry.Path)) != null)
            .ToDictionary(entry => DevicePaths.PieceOf(PathNames.Name(entry.Path))!.Value.Number, entry => entry.Facts!);
        var last = listed.Keys.Max();
        Check.Require(last > 1, "The log needs an interior piece");
        async Task<int[]> Made() => await ActivityPieces.CutAsync(d.LogOf("pair", run), 0, d.Settings, default, listed, d.Clock.GetUtcNow()).Select(piece => piece.Number).ToArrayAsync();
        var unchanged = await Made();
        listed.Remove(1);
        var gap = await Made();
        Check.Require(unchanged.SequenceEqual([last]) && gap.SequenceEqual([1, last]), $"{last + 1} stretches: {unchanged.Length} compressions intact, {gap.Length} with a gap");

        // The missing tail gives a finish signal. Only the record and the last listed piece need checking.
        await d.Stop();
        var cloud = d.Clouds[A];
        cloud.Box.User.Delete(Piece(d, "pair", run, last));
        var before = cloud.Of(nameof(IRemoteReader.NewHash)).Length;
        await d.Start();
        await d.Sent(A);
        var hashes = cloud.Of(nameof(IRemoteReader.NewHash)).Length - before;
        Check.Require(hashes == 3, $"{last + 1} stretches: {hashes} hashes instead of two for the record and one for the last listed piece");
    }

    private static async Task PairReads(int runs)
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        await d.Start();
        await Idle(d);
        d.Elapse(d.Pause);
        for (var i = 0; i < runs; i++) d.Append("pair", ResourceNames.NewId(), A, d.Clock.GetUtcNow(), Device.Uploaded("one.txt"));
        var reads = 0;
        var query = Sql.Get(SqlKey.ListPairs);
        await TraceOpened(sql => { if (sql == query) Interlocked.Increment(ref reads); }, async () =>
        {
            d.Host.Sender!.Written(A, RunEvent.Parse(Device.Uploaded("one.txt")));
            await d.Sent(A);
        });
        Check.Require(reads == 1, $"{runs} new runs read the pair list {reads} times");
    }

    private static async Task ExpiryResults()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        var cloud = d.Clouds[A];
        var run = ResourceNames.NewId();
        var old = d.Clock.GetUtcNow().AddDays(-d.Settings.LogRetentionDays - 1).ToUnixTimeSeconds();
        for (var i = 0; i < 3; i++) cloud.Box.User.Create(Piece(d, "pair", run, i), [1], old);
        cloud.Box.Faults.Add(new(nameof(IRemoteWriter.DeleteAsync), 1, 1, FaultKind.LostBeforeWrite));
        using (LogFiles.OpenApp(d.Logs))
        {
            await d.Start();
            await d.Listens(A);
        }
        var paths = cloud.Of(nameof(IRemoteWriter.DeleteAsync));
        var lines = Directory.GetFiles(ResourceNames.LogDirectory(d.Logs)).SelectMany(File.ReadLines).ToArray();
        var failure = Array.FindIndex(lines, line => line.Contains(nameof(ActivitySender)) && line.Contains(nameof(IOException)));
        Check.Require(paths.Length == 3 && failure >= 0, "The mixed delete did not fail");
        for (var i = 0; i < paths.Length; i++)
        {
            var outcome = i == 1 ? nameof(Outcome.Lost) : nameof(Outcome.Done);
            Check.Require(lines.Take(failure).Any(line => RunEvent.TryParseStored(line, out _, out var item) && item.What == nameof(ActivitySender) && item.Path == paths[i] && item.Outcome == outcome), $"Missing {outcome} for {paths[i]} before the failure");
        }
    }

    private static DevicePair[]? ReportOf(Device d) => d.Clouds[A].In(d.Own).TryGetValue("device.json", out var bytes)
        ? DeviceRecord.ReadAsync(new MemoryStream(bytes), default).GetAwaiter().GetResult().Report?.ToArray() : null;
    private static Task Reports(Device d, string what, Func<DevicePair, bool> holds) => Check.Within("the report said " + what, async ct =>
    {
        while (ReportOf(d) is not [var pair] || !holds(pair)) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
    }, state: () => ReportOf(d) is { } report ? string.Join("; ", report.Select(pair => $"{pair} {string.Join(", ", pair.Preview)}")) : "no report");

    // How often the sender reads the pairs, and with them their notices, while the work goes on.
    private static async Task<int> Comparisons(Func<Func<int>, Task> work)
    {
        var reads = 0;
        var query = Sql.Get(SqlKey.ListPairs);
        await TraceOpened(sql => { if (sql == query) Interlocked.Increment(ref reads); }, () => work(() => Volatile.Read(ref reads)));
        return reads;
    }

    private static async Task Compared(Device d, Func<bool> reached)
    {
        await d.Change(() => Task.CompletedTask);
        Task? passed = null;
        await HostWaits.Until("the sender compared", () =>
        {
            // While something waits to be sent, it looks again only when the five minutes have passed.
            if (d.Clouds[A].Held is { IsCompleted: false } listening && listening != passed)
            {
                passed = listening;
                d.Lapse(A);
            }
            return reached();
        });
    }

    // Lets a pair that waits for its next try make it at once.
    private static Task Retried(Device d, PairDef pair, string awaited, Func<bool> reached) => Check.Within(awaited, async ct =>
    {
        while (!reached())
        {
            ct.ThrowIfCancellationRequested();
            if (d.Host.Loop(pair.Id)?.Activity?.Kind == PairActivityKind.WaitForRetry) d.Clock.AdvanceToNextTimer();
            await Task.Yield();
        }
    }, state: () => $"{d.Host.Progress(pair.Id)}, {d.Host.Loop(pair.Id)?.Activity}, " + string.Join("; ", DueBatch.Read(d.Host.Store!, pair.Id, long.MaxValue, int.MaxValue, default).Batch.Rows));

    // The status is announced once more and changes nothing: one comparison, no write.
    private static async Task Unchanged(Device d)
    {
        var before = d.Clouds[A].Uploads.Length;
        var reads = await Comparisons(async made =>
        {
            for (var line = 0; line < 10; line++) d.Host.Changes.Changed(false);
            d.Host.Changes.Changed();
            await HostWaits.Until("the sender compared", () => made() != 0);
            await Compared(d, () => made() > 1); // It starts when the first one is over.
        }) - 1;
        Check.Require(reads == 1 && d.Clouds[A].Uploads.Length == before, $"Unchanged facts took {reads} comparisons and {d.Clouds[A].Uploads.Length - before} writes");
    }

    // An item's line stands in the log before its result is saved. A send that starts at that line, the last one there is, still has the old state.
    private static async Task LastItem()
    {
        var (d, pair) = await Device.Running();
        await using var ended = d;
        var cloud = d.Clouds[A];
        const string name = "last.txt";
        async Task After(Action change, Func<ItemRow?, bool> saved)
        {
            using var sending = new ManualResetEventSlim();
            cloud.BeforeUpload = _ => { sending.Set(); return Task.CompletedTask; };
            using (d.Host.CurrentLog(pair.Id)!.Watch((line, _) => { if (line.Path == name && line.Kind != RunEventKind.Wait) sending.Wait(Check.HangLimit); }, out _))
            {
                change();
                await Retried(d, pair, "the result was saved", () => saved(d.Host.Store!.Pairs.Find(pair.Id, PathNames.Key(name))));
            }
            Check.Require(sending.IsSet, "Setup: no send started at the line");
            await HostWaits.Until(d.Host, "the turn was over", () => HostWaits.Running(d.Host, pair.Id).Phase == PairPhase.Idle);
            await d.Listens(A); // Nothing else happens; that something waits to be sent is the pair's own doing.
        }
        var path = Path.Combine(pair.LocalRoot, name);
        cloud.Box.User.Create("/Pair/" + name, [1]);
        await HostWaits.Until("the file arrived", () => d.Host.Store!.Pairs.Find(pair.Id, PathNames.Key(name))?.Base != null);
        await HostWaits.Idle(d.Host, pair.Id);
        await d.Rest();
        FileStream? held = null;
        try
        {
            await After(() => { held = new(path, FileMode.Open, FileAccess.Read, FileShare.None); cloud.Box.User.Edit("/Pair/" + name, [2]); }, row => row?.LastError != null);
            Check.Require(ReportOf(d) is [{ Total: 0 }], "Setup: the send at the line had the new state");
            d.Ask(A, 1);
            await Reports(d, "the last item failed", row => row is { Local: "Pair", Remote: "Pair", Paused: false, Attention: true, Total: 1, Preview: [{ Path: name, Code: nameof(TextKey.RecycleFailed) }] });
            d.Ask(A, 2); // It is used at the next line.
            await After(() => held!.Dispose(), row => row is { Base: not null, LastError: null });
            Check.Require(ReportOf(d) is [{ Total: 1 }], "Setup: the send at the line had the new state");
            d.Ask(A, 3);
            await Reports(d, "the last notice is gone", row => row is { Attention: false, Total: 0, Preview: [] });
        }
        finally { held?.Dispose(); } // Before the folder goes.
        await d.Rest();
        await Unchanged(d);
    }

    private static async Task FullDisk()
    {
        var (d, pair) = await Device.Running();
        await using var ended = d;
        var box = d.Clouds[A].Box;
        box.DuringDownload = () => throw new System.ComponentModel.Win32Exception(112);
        box.User.Create("/Pair/large.txt", [1]);
        await HostWaits.Until(d.Host, "the disk was full", () => d.Host.Progress(pair.Id)?.Phase == PairPhase.DiskFull);
        d.Ask(A, 1);
        await Reports(d, "the disk is full", row => row is { Paused: false, Attention: true });
        box.DuringDownload = null;
        await Retried(d, pair, "the file arrived", () => d.Host.Store!.Pairs.Find(pair.Id, PathNames.Key("large.txt"))?.Base != null);
        await HostWaits.Idle(d.Host, pair.Id);
        d.Ask(A, 2);
        await Reports(d, "the disk has room again", row => row is { Attention: false, Total: 0 });
    }

    // The way to the pair's folder leads to a drive that is not there, and then to the folder again.
    private static async Task UnpluggedDrive()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        await d.Start(storeClock: d.Clock);
        var alias = d.Alias();
        var pair = await d.AddPaused("alias/Linked");
        d.Clock.AdvanceSave();
        await d.Host.Pause(pair, false, default);
        await HostWaits.Idle(d.Host, pair.Id);
        await d.Rest();
        await d.Stop();
        var real = new DirectoryInfo(alias).LinkTarget!;
        var absent = Enumerable.Range('A', 26).Select(letter => (char)letter + @":\").Except(DriveInfo.GetDrives().Select(drive => drive.Name)).Last();
        Directory.Delete(alias);
        Directory.CreateSymbolicLink(alias, absent + "gone");
        await d.Start(storeClock: d.Clock);
        d.Ask(A, 1);
        await Reports(d, "the drive is gone", row => row is { Local: "Linked", Remote: "Linked", Attention: true, Total: 1, Preview: [{ Path: null, Code: nameof(TextKey.LocalRootMissing) }] });
        Directory.Delete(alias);
        Directory.CreateSymbolicLink(alias, real);
        await HostWaits.Until("the pair went on", () => { d.Clock.AdvanceToNextTimer(); return d.Host.Progress(pair.Id)?.Phase == PairPhase.Idle; });
        d.Ask(A, 2);
        await Reports(d, "the drive is back", row => row is { Attention: false, Total: 0, Preview: [] });
    }

    // The time of a pause has come, and its end cannot be saved.
    private static async Task UnsavedResume()
    {
        var (d, pair) = await Device.Running();
        await using var ended = d;
        await d.Host.Pause(pair, true, default, d.Clock.GetUtcNow().AddDays(1));
        await d.Rest();
        await Reports(d, "the pair is paused", row => row is { Paused: true, Attention: false });
        await d.Host.Pause(d.Host.Store!.Pairs.Find(pair.Id)!, true, default, d.Clock.GetUtcNow().AddDays(1));
        await d.Rest();
        Store.SettingsFileChecks.Raw(d.Host.Store!, Store.FullDiskChecks.FillAtCommit("UPDATE OF state_json ON pair"));
        await Store.FullDiskChecks.WithoutGrowth(() => HostWaits.Until("the end was not saved", () => { d.Clock.AdvanceToNextTimer(); return d.Host.resumes.DiskFull(pair.Id); }));
        d.Ask(A, 1);
        await Reports(d, "the pause could not end", row => row is { Paused: true, Attention: true, Total: 0 });
        Store.SettingsFileChecks.Raw(d.Host.Store!, "DROP TRIGGER fill");
        await HostWaits.Until("the pause ended", () => { d.Clock.AdvanceToNextTimer(); return d.Host.Progress(pair.Id) != null; });
        d.Ask(A, 2);
        await Reports(d, "the pair goes on", row => row is { Paused: false, Attention: false });
    }

    // Only facts of the report are in it: no full path, no detail of an error, no time. Asked for or not, the same facts are written once.
    private static async Task SameFacts()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        await d.Start(storeClock: d.Clock);
        var pair = await d.AddPaused("Pair");
        await d.Host.Store!.Pairs.SetPairErrorAsync(pair.Id, SavedNotice.Of(nameof(TextKey.FailRootChanged), pair.LocalRoot), default);
        d.Host.Changes.Changed();
        d.Ask(A, 1);
        await Reports(d, "the pair has an error", row => row is { Paused: true, Attention: true, Total: 1, Preview: [{ Path: null, Code: nameof(TextKey.FailRootChanged) }] });
        var text = System.Text.Encoding.UTF8.GetString(d.Clouds[A].In(d.Own)["device.json"]);
        Check.Require(!text.Contains(d.Logs[..^ResourceNames.LogsFolder.Length].Replace(@"\", @"\\"), StringComparison.OrdinalIgnoreCase) && !text.Contains(d.Clock.GetUtcNow().Year + "-"), "The report holds a full path or a time: " + text);
        await d.Rest();
        d.Ask(A, 2);
        await Unchanged(d);
        // The same number of notices, another reason.
        await d.Host.Store!.Pairs.SetPairErrorAsync(pair.Id, nameof(TextKey.AccountMissing), default);
        d.Host.Changes.Changed();
        await Reports(d, "another error", row => row is { Total: 1, Preview: [{ Code: nameof(TextKey.AccountMissing) }] });
    }

    // The line of a finished file is sent with one comparison. That the log has grown, which is announced only while this send runs, causes no other one.
    private static async Task ManyFiles()
    {
        var (d, pair) = await Device.Running();
        await using var ended = d;
        var log = d.Host.CurrentLog(pair.Id)!;
        using var sending = new ManualResetEventSlim();
        d.Clouds[A].BeforeUpload = _ => { sending.Set(); return Task.CompletedTask; };
        var reads = await Comparisons(async _ =>
        {
            for (var file = 0; file < 10; file++)
            {
                sending.Reset();
                using (log.Watch((_, _) => sending.Wait(Check.HangLimit), out var _)) log.Line(Device.Uploaded($"{file}.txt"));
                Check.Require(sending.IsSet, "Setup: no send started at the line");
                await d.Sent(A);
                d.Elapse(d.Pause);
            }
        });
        Check.Require(reads == 10, $"Ten finished files took {reads} comparisons");
    }

    // The pair of another account works and rests again. Nothing of this account's record can have changed by that, so its notices are not read.
    // A comparison that is asked for is under way meanwhile, so a wake from the other pair stays for the time after it, however fast the sender is.
    // The second one that is asked for, known by its reason in Dropbox, ends the count.
    private static async Task OtherAccount()
    {
        var (d, quiet) = await Device.Running();
        await using var ended = d;
        var busy = await d.AddPaused("Busy", B);
        d.Clock.AdvanceSave();
        await d.Host.Pause(busy, false, default);
        await HostWaits.Idle(d.Host, busy.Id);
        await d.Rest();
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Not asynchronous: the sender goes on within SetResult, and has taken up a wake that stayed before anything else is asked for.
        var release = new TaskCompletionSource();
        d.Clouds[A].BeforeUpload = _ =>
        {
            sending.TrySetResult();
            return release.Task;
        };
        async Task Announce(string reason)
        {
            await d.Host.Store!.Pairs.SetPairErrorAsync(quiet.Id, reason, default);
            d.Host.Changes.Changed();
        }
        var reads = await Comparisons(async _ =>
        {
            await Announce(nameof(TextKey.AccountMissing));
            await HostWaits.Comes("the comparison asked for found the first reason", sending.Task);
            for (var file = 0; file < 3; file++)
            {
                var name = $"{file}.txt";
                d.Clouds[B].Box.User.Create("/Busy/" + name, [1]);
                await HostWaits.Until("the file arrived", () => d.Host.Store!.Pairs.Find(busy.Id, PathNames.Key(name))?.Base != null);
                await HostWaits.Idle(d.Host, busy.Id);
            }
            release.SetResult();
            d.Elapse(d.Pause);
            await Announce(nameof(TextKey.FailRootChanged));
            await Reports(d, "the second reason", row => row is { Preview: [{ Code: nameof(TextKey.FailRootChanged) }] });
        });
        Check.Require(reads == 2, $"Three files of another account took {reads - 2} comparisons beside the two asked for");
        d.Elapse(d.Pause);
        await d.Host.Pause(quiet, true, default);
        await Reports(d, "the quiet pair is paused", row => row.Paused);
    }

    // Known limit: a notice that an observation alone begins, while the pair stays idle, is announced to nobody, neither to this device's own window
    // nor to the other devices. The next announcement tells both.
    private static async Task ObservedOnly()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        await d.Start(storeClock: d.Clock);
        var pair = await d.AddPaused("Pair");
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "Left"));
        d.Clock.AdvanceSave();
        await d.Host.Store!.Pairs.SetRulesAsync(pair.Id, rules => rules with { Exclusions = [new("Left", Kept.Local)] }, default);
        d.Clock.AdvanceSave();
        await d.Host.Pause(d.Host.Store.Pairs.Find(pair.Id)!, false, default);
        await HostWaits.Idle(d.Host, pair.Id);
        await d.Rest();
        async Task<long> Announced() => (await d.Host.Changes.Watch(new(0), default)).LastStatusChange;
        var (before, uploads, turns, reads) = (await Announced(), d.Clouds[A].Uploads.Length, 0, 0);
        var query = Sql.Get(SqlKey.ListPairs);
        bool Appeared() => d.Host.Store.Notices.NoticeCountsAsync(pair.Id, false, default).GetAwaiter().GetResult()!.ContainsKey(nameof(TextKey.InfoAppearedInDropbox));
        await TraceOpened(sql =>
        {
            if (sql == query) Interlocked.Increment(ref reads);
            if (sql.StartsWith("SELECT min(next_try)", StringComparison.Ordinal)) Interlocked.Increment(ref turns);
        }, async () =>
        {
            d.Clouds[A].Box.User.CreateFolder("/Pair/Left");
            await HostWaits.Until("the notice was stored", Appeared);
            var turn = Volatile.Read(ref turns);
            d.Host.Loop(pair.Id)!.Signal();
            await HostWaits.Until("the pair looked once more", () => Volatile.Read(ref turns) > turn);
            await HostWaits.Idle(d.Host, pair.Id);
        });
        Check.Require(await Announced() == before && reads == 0 && d.Clouds[A].Uploads.Length == uploads, $"The notice was announced: {before} to {await Announced()}, {reads} comparisons");
        d.Host.Changes.Changed();
        await Reports(d, "the folder appeared", row => row is { Attention: true, Total: 1, Preview: [{ Path: "Left", Code: nameof(TextKey.InfoAppearedInDropbox) }] });
    }

    private static async Task LongPaths()
    {
        await using var d = Device.Off();
        d.Connected.Remove(B);
        await d.Start(storeClock: d.Clock);
        var pair = await d.AddPaused("Pair");
        await NoticeRenameChecks.Seed(d.Host.Store!, pair, [.. Enumerable.Range(0, 150).Select(number => ($"{number:D3} {new string('\u00e9', 2500)}", (string?)nameof(TextKey.FailLocalInUse), false))]);
        d.Host.Changes.Changed();
        d.Ask(A, 1);
        await Reports(d, "how many there are", row => row is { Attention: true, Total: 150 } && row.Preview.Count > 0 && row.Preview.Count < d.Settings.StoragePageSize &&
            row.Preview.Select(notice => notice.Path![..3]).SequenceEqual(Enumerable.Range(0, row.Preview.Count).Select(number => $"{number:D3}")));
        await d.Rest();
        await Unchanged(d);
    }

    private static async Task FittedReport()
    {
        var record = DeviceRecord.Of(Viewer, "Desk", new Dictionary<string, string> { ["a"] = "A", ["b"] = "B" }, [], null);
        static DeviceNotice Row(int length) => new(new string('\u00e9', length / 6) + new string('x', length % 6), "Code");
        static DevicePair Pair(string id, params int[] lengths) => new(id, "Local", "/", false, true, 9, [.. lengths.Select(Row)]);
        async Task<int[]?> Left(params DevicePair[] report)
        {
            var (made, bytes) = record.Reporting(report);
            Check.Require(bytes.Length <= PipeFrame.MaximumPayload && bytes.SequenceEqual(made.Write()), $"The report was fitted into {bytes.Length} bytes");
            var read = await DeviceRecord.ReadAsync(new MemoryStream(bytes), default);
            Check.Require(read.Pairs.Count == 2 && read.Report?.All(pair => pair.Total == 9) != false, "Fitting the report changed a name or a total");
            return read.Report?.Select(pair => pair.Preview.Count).ToArray();
        }
        // The longest first path with which everything fits, to the byte.
        int Length(params int[] second) => (record with { Report = [Pair("a", 0, 5000), Pair("b", second)] }).Write().Length;
        int with = Length(5000, 5000) - Length(5000), alone = Length(5000) - Length();
        var room = PipeFrame.MaximumPayload - Length(5000, 5000);
        foreach (var (first, left) in new (int, int[])[] { (room, [2, 2]), (room + 1, [2, 1]), (room + with, [2, 1]), (room + with + 1, [2, 0]), (room + with + alone, [2, 0]), (room + with + alone + 1, [1, 0]) })
            Check.Require(await Left(Pair("a", first, 5000), Pair("b", 5000, 5000)) is { } found && found.SequenceEqual(left), $"{first - room} bytes too many left other notices than {string.Join(" and ", left)}");
        Check.Require(await Left(Pair("a", PipeFrame.MaximumPayload), Pair("b")) is [0, 0], "The only notice, too long by itself, took the pairs with it");
        Check.Require(await Left(Pair("a", 1) with { Local = new('x', PipeFrame.MaximumPayload) }, Pair("b", 1)) == null, "A report whose pairs do not fit was written");
    }

    // Two devices look at each other, as an open page does: each writes a request whenever something of the other one has changed.
    private static async Task TwoLookers()
    {
        await using var left = Device.Off();
        await using var right = Device.Off(beside: left);
        PairDef[] pairs = [null!, null!];
        foreach (var (at, d) in new[] { left, right }.Index())
        {
            d.Connected.Remove(B);
            await d.Start(storeClock: d.Clock);
            pairs[at] = await d.AddPaused("Pair " + at);
            await d.Rest();
        }
        using var closed = new CancellationTokenSource();
        async Task Look(Device from, Device to)
        {
            Dictionary<string, byte[]> seen = [];
            for (byte version = 0; !closed.IsCancellationRequested; await Task.Yield())
            {
                var now = to.Clouds[A].In(to.Own);
                if (now.Count == seen.Count && now.All(file => seen.TryGetValue(file.Key, out var old) && old.SequenceEqual(file.Value))) continue;
                seen = now;
                to.Ask(A, ++version, from.Id);
            }
        }
        var looking = Task.WhenAll(Task.Run(() => Look(left, right)), Task.Run(() => Look(right, left)));
        for (var round = 0; round < 3; round++)
            foreach (var (at, d) in new[] { left, right }.Index())
            {
                var reason = round % 2 == 0 ? nameof(TextKey.AccountMissing) : null;
                await d.Host.Store!.Pairs.SetPairErrorAsync(pairs[at].Id, reason, default);
                d.Host.Changes.Changed();
                await Reports(d, $"what changed in round {round}", row => row.Total == (reason == null ? 0 : 1));
            }
        foreach (var d in new[] { left, right }) await Unchanged(d);
        var writes = left.Clouds[A].Box.History.Count;
        foreach (var d in new[] { left, right }) await Unchanged(d);
        Check.Require(left.Clouds[A].Box.History.Count == writes, "The two devices kept each other writing");
        await closed.CancelAsync();
        await looking;
    }
}
