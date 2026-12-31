using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using Fixture = SyncShark.Core.Tests.Host.HostContractChecks.Fixture;

namespace SyncShark.Core.Tests.Host;

/// <summary>Looking at another device of the account, whose pieces this file writes as that device would.</summary>
internal static class DeviceViewChecks
{
    private const string Far = "f00d0000000000000000000000000006", Second = "f00d0000000000000000000000000005", Moved = "movedpair1234567", FirstRun = "f00d0000000000000000000000000003";
    private static readonly EngineSettings Small = SettingsParser.Load() with { DeviceHistoryPieceBytes = 200 };
    // Local days, because a period is one of local days. Before the fake clock's start, so no time is one of the future.
    private static readonly DateTime Day = new(2024, 12, 20, 0, 0, 0, DateTimeKind.Local);

    public static Task Run() => Check.All(
        new(nameof(PausedWatch), PausedWatch), new(nameof(EachOther), EachOther), new(nameof(TwoViewers), TwoViewers),
        new(nameof(BusyChoice), BusyChoice), new(nameof(QuietWatch), QuietWatch), new(nameof(LostWatch), LostWatch), new(nameof(SenderWait), SenderWait),
        new(nameof(RefusedRequest), RefusedRequest), new(nameof(LeftPage), LeftPage), new(nameof(SharedRequest), SharedRequest), new(nameof(UnreadablePiece), UnreadablePiece), new(nameof(BlockedPage), BlockedPage),
        new(nameof(OrderedPieces), OrderedPieces), new(nameof(Choice), Choice), new(nameof(ChoiceOffline), ChoiceOffline), new(nameof(Periods), Periods), new(nameof(OnlyThePeriod), OnlyThePeriod),
        new(nameof(HalfSent), HalfSent), new(nameof(MovedPair), MovedPair), new(nameof(Unfinished), Unfinished), new(nameof(Live), Live), new(nameof(AnswerDuringFirstList), AnswerDuringFirstList),
        new(nameof(NewName), NewName), new(nameof(Gap), Gap), new(nameof(Damaged), Damaged), new(nameof(Expired), Expired), new(nameof(FirstReport), FirstReport), new(nameof(LaterLog), LaterLog), new(nameof(Vanished), Vanished), new(nameof(Newer), Newer),
        new(nameof(Offline), Offline), new(nameof(BadIds), BadIds), new(nameof(EmptyStore), EmptyStore), new(nameof(RefusedDisk), RefusedDisk), new(nameof(CommandLine), CommandLine),
        new(nameof(ReportArrives), ReportArrives), new(nameof(ReportTime), ReportTime), new(nameof(DamagedReport), DamagedReport), new(nameof(LongReport), LongReport), new(nameof(LongLabels), LongLabels),
        new(nameof(SameIds), SameIds), new(nameof(LogScope), LogScope), new(nameof(LogsOfAPeriod), LogsOfAPeriod), new(nameof(MovedLines), MovedLines), new(nameof(DroppedLogs), DroppedLogs), new(nameof(HalfALog), HalfALog), new(nameof(OtherPairsGap), OtherPairsGap), new(nameof(RefusedLog), RefusedLog), new(nameof(NewerLogs), NewerLogs), new(nameof(LogWait), LogWait),
        new(nameof(HeldFirst), HeldFirst), new(nameof(ReportBeforePieces), ReportBeforePieces), new(nameof(RefusedList), RefusedList), new(nameof(BusyReads), BusyReads), new(nameof(PausedWords), PausedWords),
        new(nameof(RefusedPoll), RefusedPoll),
        new(nameof(QuietChangeEnds), QuietChangeEnds),
        new(nameof(IdleDevice), IdleDevice),
        new(nameof(ManyWaits), ManyWaits), new(nameof(LostReader), LostReader), new(nameof(RequestWait), RequestWait));

    /// <summary>One started host with two connected accounts, both of which reach the same fake Dropbox.</summary>
    private sealed class Here : IAsyncDisposable
    {
        internal readonly FakeDropbox Cloud;
        internal readonly Fixture F;
        internal readonly Wire Reader, Writer;
        internal readonly string[] Accounts = [Connections.CreateConnectionId("one"), Connections.CreateConnectionId("two")];
        internal string Account => Accounts[0];
        internal readonly Commands Commands;
        internal HostApi Api = null!;
        private readonly List<string> seen = [];

        internal readonly FakeTimeProvider clock = new();
        internal Here(FakeDropbox? shared = null)
        {
            Cloud = shared ?? new(clock);
            IRemoteReader reader = Wire.Of<Viewer>(Cloud, seen, out Reader);
            IRemoteWriter writer = Wire.Of<IRemoteWriter>(Cloud, seen, out Writer);
            F = new(cloud: Cloud, accountFiles: new HomeSpace(reader, writer), clock: clock, systemDeviceName: "Desk");
            Commands = new(F.Folder.FullName, F.Commands.Api, new(_ => null, (_, _) => { }, _ => { }));
            foreach (var account in Accounts) Connect(account);
        }
        internal void Connect(string account)
        {
            var root = F.Folder.FullName;
            Commands.Connections.SetConnected(root, ref root, account, true);
        }
        internal async Task<Here> Start()
        {
            await F.Start();
            Open();
            return this;
        }
        /// <summary>What a start of the app does.</summary>
        internal void Open() => Api = new(F.Host, Commands);
        internal string Own => new DeviceStore(F.Folder.FullName).DeviceId();
        internal string Store => Path.Combine(F.Folder.FullName, ResourceNames.DownloadedHistoryFolder);
        internal string[] Stored => Directory.Exists(Store) ? Directory.GetFileSystemEntries(Store, "*", SearchOption.AllDirectories) : [];
        internal int Count(string call) { lock (seen) return seen.Count(name => name == call); }
        internal int Asked => Count(nameof(IRemoteWriter.UploadAsync));
        internal int Downloads => Count(nameof(IRemoteReader.DownloadAsync));
        /// <summary>Waits until a page has done everything about what it heard, and listens again.</summary>
        internal int Listens => Count(nameof(IRemoteReader.WaitForChangeAsync)) + Count(nameof(IRemoteBrowser.Poll));
        internal Task Listening(int times, Task from) => HostWaits.Comes($"the page listened {times} times", HostWaits.Until($"listening {times}", () => Listens >= times), from);

        internal async Task<(ApiResult Result, List<DeviceActivity> Told)> Bring(DateTime since, bool ask = false, string device = Far, string? account = null)
        {
            List<DeviceActivity> told = [];
            var result = await Api.Call("device.follow", new DeviceFollow(account ?? Account, device, since, ask, Once: true), default, row =>
            {
                var news = Read<DeviceActivity>(row);
                if (IsAnswer(news)) told.Add(news);
                return Task.CompletedTask;
            });
            return (result, told);
        }
        internal Task<ApiResult> Page(ActivityRequest request) => Api.Call("activity.page", request, default, _ => Task.CompletedTask);
        internal Task<ApiResult> Page(DateTime since, DateTime until, string show = ActivityFilter.AllActivity, string? pair = null, string search = "", string? device = Far, string? account = null) =>
            Page(new ActivityRequest(ActivityRead.Open, new(since, until, show, search, [], []), device == null ? null : account ?? Account, pair, Device: device));
        internal async Task<(DeviceInfo[] Devices, ApiResult Result)> Listed(string? account = null)
        {
            var result = await Api.Call("device.list", new DeviceList(account));
            return (ApiExchange.Optional<DeviceInfo[]>(result) ?? [], result);
        }
        public ValueTask DisposeAsync() => F.DisposeAsync();
    }

    public interface Viewer : IRemoteReader, IRemoteBrowser;

    /// <summary>The fake's reader or writer, which counts its calls and can have no connection.</summary>
    public class Wire : DispatchProxy
    {
        private object inner = null!;
        private List<string> seen = null!;
        internal bool Down, Cut, Quiet;
        internal bool? Retry;
        internal Func<RemoteSeen, RemoteSeen>? Change;
        internal TaskCompletionSource? Listing;
        internal Func<string, Task<Stream>, Task<Stream>>? Content;
        internal TaskCompletionSource<bool>? Held;
        internal TaskCompletionSource? Sending;
        internal Func<Task>? Slow;
        internal IRemoteReader Home => (IRemoteReader)this;
        internal Action<string>? Before;
        internal static T Of<T>(object inner, List<string> seen, out Wire wire) where T : class
        {
            var made = Create<T, Wire>();
            wire = (Wire)(object)made;
            (wire.inner, wire.seen) = (inner, seen);
            return made;
        }
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            lock (seen) seen.Add(method!.Name);
            if (Down && method.Name is not nameof(IRemoteReader.NewHash)) throw new HttpRequestException("no connection");
            Before?.Invoke(method.Name);
            if (method.Name is nameof(IRemoteReader.WaitForChangeAsync) or nameof(IRemoteBrowser.Poll))
            {
                var wait = Held?.Task.WaitAsync((CancellationToken)args![1]!) ?? (Quiet ? Task.FromResult(false)
                    : ((IRemoteReader)inner).WaitForChangeAsync((string)args![0]!, (CancellationToken)args[1]!));
                Quiet = false;
                return method.Name == nameof(IRemoteBrowser.Poll) ? Polled(wait) : wait;
            }
            if (method.Name == nameof(IRemoteWriter.UploadAsync) && Sending is { } sending)
                return Sent(sending.Task.WaitAsync((CancellationToken)args![1]!), () => (Task<IReadOnlyList<WriteResult>>)method.Invoke(inner, args)!);
            if (method.Name == nameof(IRemoteWriter.UploadAsync) && Slow is { } slow)
                return Sent(slow(), () => (Task<IReadOnlyList<WriteResult>>)method.Invoke(inner, args)!);
            if (method.Name == nameof(IRemoteBrowser.Changes)) return Changes((string)args![0]!, (CancellationToken)args[1]!);
            if (method.Name == nameof(IRemoteReader.ContinueAsync)) Retry = (bool)args![2]!;
            var answer = method.Invoke(inner, args);
            if (Content != null && answer is Task<Stream> content) return Content((string)args![0]!, content).WaitAsync((CancellationToken)args[2]!);
            if (Listing is { } free && answer is IAsyncEnumerable<RemotePage> later) return Once(free.Task.WaitAsync((CancellationToken)args![1]!), later);
            if (Change != null && answer is IAsyncEnumerable<RemotePage> listed) return Changed(listed, Change);
            return Cut && answer is IAsyncEnumerable<RemotePage> pages ? First(pages) : answer;
        }
        private async IAsyncEnumerable<RemotePage> Changes(string cursor, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            RemotePage page;
            do
            {
                page = await Home.ContinueAsync(cursor, ct, retry: false);
                yield return page;
                cursor = page.Cursor;
            } while (page.HasMore);
        }
        private static async Task<IReadOnlyList<WriteResult>> Sent(Task free, Func<Task<IReadOnlyList<WriteResult>>> write)
        {
            await free;
            return await write();
        }
        private static async Task<(bool, TimeSpan?)> Polled(Task<bool> wait) => (await wait, null);
        private static async IAsyncEnumerable<RemotePage> Once(Task free, IAsyncEnumerable<RemotePage> pages)
        {
            await free;
            await foreach (var page in pages) yield return page;
        }
        private static async IAsyncEnumerable<RemotePage> Changed(IAsyncEnumerable<RemotePage> pages, Func<RemoteSeen, RemoteSeen> change)
        {
            await foreach (var page in pages) yield return page with { Entries = [.. page.Entries.Select(change)] };
        }
        // The folder goes away after the first page of its list.
        private static async IAsyncEnumerable<RemotePage> First(IAsyncEnumerable<RemotePage> pages)
        {
            await foreach (var page in pages)
            {
                yield return page;
                throw new FileNotFoundException();
            }
        }
    }

    /// <summary>Another device: its log is a real file, and its pieces and record go to Dropbox in the format that every device shares.</summary>
    private sealed class There(Here here, string id, string pair, string run)
    {
        private readonly ActivityFolder folder = new(new HomeSpace(here.Cloud, here.Cloud).ForHome());
        private readonly Dictionary<string, string?> versions = [];
        internal readonly string Log = Path.Combine(here.F.Folder.CreateSubdirectory("far-" + ResourceNames.NewId()).FullName, ResourceNames.LogFileName(pair + ResourceNames.LogNameSeparator + run));
        internal string PathOf(int number) => DevicePaths.Piece(id, pair, run, number);
        internal async Task Put(string path, byte[] content, DateTimeOffset written)
        {
            var result = await folder.WriteAsync(path, content, written, versions.GetValueOrDefault(path), default);
            Check.Require(result.Outcome == Outcome.Done, $"The fixture could not write {path}: {result.Outcome}");
            versions[path] = result.Facts!.Rev;
        }
        internal Task Name(string name, params (string Id, string Name)[] pairs) =>
            Put(DevicePaths.Record(id), DeviceRecord.Of(id, name, pairs.ToDictionary(item => item.Id, item => item.Name), [], null).Write(), new(Day));
        internal void Write(params (DateTimeOffset At, string Text)[] lines) => File.AppendAllText(Log, string.Concat(lines.Select(line => line.At.ToString(LogLine.TimestampFormat) + LogLine.FieldSeparator + line.Text + "\r\n")));
        internal async Task<int> Send(Func<int, bool>? only = null)
        {
            var pieces = await ActivityPieces.CutAsync(Log, 0, Small, default).ToListAsync();
            foreach (var piece in pieces) if (only?.Invoke(piece.Number) != false) await Put(PathOf(piece.Number), piece.Content, piece.Written);
            return pieces.Count;
        }
    }

    // What is told while more is still being read says so, and is no answer yet.
    private static bool IsAnswer(DeviceActivity news) => news.Reading != true;
    private static T Read<T>(JsonElement row) => row.Deserialize<T>(ApiExchange.Reply)!;
    private static DateTimeOffset At(double hours) => new(Day.AddHours(hours));
    private static (DateTimeOffset, string) File_(double hours, string path) => (At(hours), LogLine.Effect(nameof(Op.Upload), path, "", nameof(Outcome.Done), 5));
    private static (DateTimeOffset, string) Starts(double hours, double? shown = null) => (At(shown ?? hours), new RunHistory(RunHistory.AutoSync, LogLine.Requested, At(hours), RunHistory.Running).Line());
    private static (DateTimeOffset, string) Ends(double from, double to) => (At(to), new RunHistory(RunHistory.AutoSync, LogLine.Requested, At(from), RunHistory.Completed, Uploads: 3).Line());
    private static ActivityPage PageOf(ApiResult result) => ApiExchange.Optional<ActivityPage>(result) ?? throw new InvalidDataException($"No page: {result.Status} {result.ShownReason()}");
    private static string[] Rows(ApiResult result) => [.. PageOf(result).Rows.Select(row => $"{row.Line.At:O} {row.Line.Event} {row.Run} {row.PairName}")];
    private static string[] Files(ApiResult result) => [.. PageOf(result).Rows.Where(row => row.Run == null).Select(row => row.Line.Event.Path)];
    private static void Same(IEnumerable<string> found, IEnumerable<string> expected, string what) =>
        Check.Require(found.SequenceEqual(expected), $"{what}: [{string.Join(" | ", found)}] instead of [{string.Join(" | ", expected)}]");
    private static void Partly(ApiResult result, TextKey why, string what) => Check.Require(result.Status == ApiResult.Partial && result.Refusal == why, $"{what}: {result.Status} {result.Refusal}");

    private static void Nothing(ApiResult result, TextKey why, string what)
    {
        Partly(result, why, what);
        Check.Require(PageOf(result).Rows.Length == 0, what + " has rows");
    }

    /// <summary>The device sent a run over midnight of three days, a second log beside it, and files on every day.</summary>
    private static async Task<(There One, There Two)> Days(Here here)
    {
        const string pair = "farpair123456789";
        var one = new There(here, Far, pair, FirstRun);
        var two = new There(here, Far, Moved, "f00d0000000000000000000000000004");
        one.Write(Starts(-30), File_(-26, "first.txt"), File_(-1, "before midnight.txt"), File_(0, "at midnight.txt"), File_(3, "night.txt"), File_(23.99, "last of the day.txt"), File_(24, "next day.txt"), Ends(-30, 25), File_(26, "after the run.txt"));
        two.Write(Starts(5), File_(6, "other.txt"), Ends(5, 7), File_(8, "other later.txt"));
        await one.Name("Desk", (pair, "Pair A"), (Moved, "Pair B"));
        Check.Require(await one.Send() > 2 && await two.Send() > 0, "The sample fits in too few pieces");
        return (one, two);
    }

    /// <summary>The device with the name of its moved pair, and these lines in its log; nothing of the log is sent yet.</summary>
    private static async Task<There> Written(Here here, string run, string pairName, params (DateTimeOffset, string)[] lines)
    {
        var far = new There(here, Far, Moved, run);
        await far.Name("Desk", (Moved, pairName));
        far.Write(lines);
        return far;
    }

    /// <summary>The same device after it has sent its log.</summary>
    private static async Task<There> Sent(Here here, string run, string pairName, params (DateTimeOffset, string)[] lines)
    {
        var far = await Written(here, run, pairName, lines);
        await far.Send();
        return far;
    }

    // One real sender and reader per host, with separate local stores and the same home space.
    private static async Task EachOther()
    {
        await using var left = new Here();
        await using var right = new Here(left.Cloud);
        foreach (var side in new[] { left, right })
        {
            Directory.CreateDirectory(side.F.LogFolder);
            var log = Path.Combine(side.F.LogFolder, ResourceNames.LogFileName(Moved + ResourceNames.LogNameSeparator + Second));
            var account = LogLine.Of(LogLine.StageKind, LogLine.LogAccount, "", side.Account, LogLine.EndedOutcome);
            File.WriteAllLines(log, new[] { (At(-1), account), Starts(-1), File_(1, "one.txt"), File_(24, "two.txt"), File_(25, "three.txt"), Ends(-1, 26) }
                .Select(line => line.Item1.ToString(LogLine.TimestampFormat) + LogLine.FieldSeparator + line.Item2));
            side.F.Host.Sender = new(side.F.Host, new(side.F.Folder.FullName), () => [side.Account]);
            await side.Start();
            await HostWaits.Until("the run was published", () => side.Cloud.History.Count == (side == left ? 2 : 4));
        }
        var (leftId, rightId) = (left.Own, right.Own);
        Check.Require(leftId != rightId, "The devices share an ID");
        // The sender already loaded each ID. The readers must not open the ID files again.
        using (new FileStream(Path.Combine(left.F.Folder.FullName, ResourceNames.StateFolder, ResourceNames.DeviceIdFile), FileMode.Open, FileAccess.Read, FileShare.None))
        using (new FileStream(Path.Combine(right.F.Folder.FullName, ResourceNames.StateFolder, ResourceNames.DeviceIdFile), FileMode.Open, FileAccess.Read, FileShare.None))
        await using (var first = new Watching(left, device: rightId))
        {
            await using var second = new Watching(right, device: leftId);
            foreach (var (side, other, watch) in new[] { (left, rightId, first), (right, leftId, second) })
            {
                var report = await watch.Next("the other device's report");
                Check.Require(report.Device.Id == other && report.Device.Problem == null && report.Latest == At(26), "The other device did not arrive");
                var page = await side.Page(Day, Day.AddDays(2), device: other);
                Same(Files(page), ["three.txt", "two.txt", "one.txt"], "The real sender's files");
                Check.Require(page.IsOk() && PageOf(page).Rows.Single(row => row.Run != null).Run is { Uploads: 3 } run && run.Start == At(-1), "The overlapping run was lost");
                Same(Files(await side.Page(Day.AddDays(1), Day.AddDays(2), device: other)), ["three.txt", "two.txt"], "The second day");
            }
            await left.Listening(1, first.Call);
            await right.Listening(1, second.Call);
            Check.Require(left.Asked == 4 && right.Asked == 4 && left.Cloud.History.Count == 8, "The two watches kept writing");
        }
        await left.F.Restart();
        left.Open();
        Check.Require((await left.Bring(Day.AddDays(1), device: right.Own)).Result.IsOk(), "The restarted reader did not reload the run");
        Same(Files(await left.Page(Day.AddDays(1), Day.AddDays(2), device: right.Own)), ["three.txt", "two.txt"], "After restart");
    }

    private static async Task TwoViewers()
    {
        await using var here = await new Here().Start();
        var (far, _) = await Days(here);
        await using var first = new Watching(here, ask: false);
        await first.Next("the first viewer");
        var downloads = here.Downloads;
        await using var second = new Watching(here, ask: false);
        await second.Next("the second viewer");
        Check.Require(here.Downloads == downloads, "The second viewer downloaded the same pieces");
        await far.Name("Study", ("farpair123456789", "Pair C"));
        foreach (var page in new[] { first, second })
            await page.Until("the new name", news => news.Device.Name == "Study");
        Check.Require(here.Downloads == downloads + 1, "The viewers fetched the same version twice");
    }

    // The choice (4.1, 4.4, 7.1).
    private static async Task Choice()
    {
        await using var here = await new Here().Start();
        Check.Require(await here.Listed() is { Devices.Length: 0, Result.Status: ApiResult.Ok }, "Without the folder there was a device or a failure");
        await Days(here);
        await new There(here, here.Own, Moved, Second).Name("This one");
        here.Cloud.User.CreateFolder(DevicePaths.Root + "/My photos");
        here.Cloud.User.CreateFolder(DevicePaths.Folder(Second)); // Its record is gone.
        int lists = here.Count(nameof(IRemoteReader.ChildrenAsync));
        var (devices, result) = await here.Listed(here.Account);
        Check.Require(here.Count(nameof(IRemoteReader.ChildrenAsync)) == lists + 1 && here.Count(nameof(IRemoteReader.ReadOneAsync)) == devices.Length, "The device choice listed whole logs for one record");
        Check.Require(result.IsOk() && devices.Select(device => device.Id).Order().SequenceEqual(new[] { Far, Second }.Order()), "The wrong devices: " + string.Join(", ", devices.Select(device => device.Name)));
        var desk = devices.Single(device => device.Id == Far);
        Check.Require(desk is { Name: "Desk", Problem: null } && desk.Account == here.Account && desk.Word == DeviceWords.Device && desk.Bin == DeviceWords.Bin && desk.Pairs["farpair123456789"] == "Pair A" && desk.Pairs[Moved] == "Pair B",
            $"The device does not describe itself: {desk}");
        Check.Require(devices.Single(device => device.Id == Second) is { Name: Second, Problem: TextKey.DeviceHistoryIncomplete }, "A device without a record was left out or said nothing");
        Check.Require((await here.Listed()).Devices.Count(device => device.Id == Far) == 2, "With all accounts, the device does not show once for each");
        Check.Require(here.Stored.Length == 0 && here.Asked == 0, "The choice downloaded a log or asked a device");
        Check.Require((await here.Listed("connection-000000000000000000000000")).Result.Status == ApiResult.Absent, "An account that is not connected gave a list");
    }

    private static async Task BusyChoice()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, Second, "Pair", File_(1, "first.txt"));
        foreach (var download in new[] { 1, 2 })
        {
            here.Open();
            var hold = here.Downloads + download;
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            here.Cloud.DuringDownload = () =>
            {
                if (here.Downloads != hold) return;
                started.SetResult();
                release.Task.GetAwaiter().GetResult();
            };
            var bringing = here.Bring(Day);
            try
            {
                await HostWaits.Comes("the held download", started.Task, bringing);
                var list = await HostWaits.Comes("device list during a download", here.Listed(here.Account), bringing);
                Check.Require(!bringing.IsCompleted && (download == 1
                    ? list.Devices is [{ Name: Far, Problem: TextKey.DeviceHistoryIncomplete }]
                    : list.Devices is [{ Name: "Desk", Problem: null }]), "The choice did not show what was known");
            }
            finally { release.SetResult(); await bringing; }
            Check.Require((await bringing).Told.Single().Device.Name == "Desk", "The page never received the name");
        }
        here.Cloud.DuringDownload = null;
        await far.Name("Study");
        Check.Require((await here.Listed(here.Account)).Devices is [{ Name: "Study", Problem: null }], "A free device kept its old name");
    }

    private static async Task ChoiceOffline()
    {
        await using var here = await new Here().Start();
        await Days(here);
        await here.Listed(here.Account);
        here.Reader.Down = true;
        var (devices, result) = await here.Listed(here.Account);
        Partly(result, TextKey.DeviceHistoryOffline, "The choice without a connection");
        Check.Require(devices is [{ Name: "Desk" }], "The known device went away with the connection");
        Check.Require(await here.Listed(here.Accounts[1]) is { Devices.Length: 0, Result: { Status: ApiResult.Partial, Refusal: TextKey.DeviceHistoryOffline } }, "One account showed the devices known of another");
    }

    // The same rows as the device's own Activity, for every period (4.1, 4.2, 7.2, 7.3).
    private static async Task Periods()
    {
        await using var here = await new Here().Start();
        var (one, two) = await Days(here);
        await here.F.AddPaused("Pair A", id: "farpair123456789");
        await here.F.AddPaused("Pair B", id: Moved);
        Directory.CreateDirectory(here.F.LogFolder);
        foreach (var log in new[] { one.Log, two.Log }) File.Copy(log, Path.Combine(here.F.LogFolder, Path.GetFileName(log)));
        foreach (var (from, to) in new[] { (0, 1), (1, 2), (-1, 0), (-2, 2), (0, 2), (-1, 1) })
        {
            here.Open();
            DateTime since = Day.AddDays(from), until = Day.AddDays(to);
            Check.Require((await here.Bring(since)).Result.IsOk(), $"Days {from} to {to} did not come");
            foreach (var show in new[] { ActivityFilter.AllActivity, ActivityFilter.FileChanges, ActivityFilter.Runs })
                foreach (var (pair, search) in new[] { (null, ""), (Moved, ""), (null, "night"), (null, "pair b") })
                {
                    var own = await here.Page(since, until, show, pair, search, device: null);
                    var far = await here.Page(since, until, show, pair, search);
                    Check.Require(own.IsOk() && far.IsOk(), $"A page of days {from} to {to} is {own.Status} here and {far.Status} there");
                    Same(Rows(far), Rows(own), $"{show} of days {from} to {to}, pair {pair}, search '{search}'");
                }
        }
        Check.Require(Files(await here.Page(Day, Day.AddDays(1), pair: Moved)).All(path => path.StartsWith("other", StringComparison.Ordinal)), "One pair shows the files of another");
        Check.Require((await here.Page(Day, Day.AddDays(1), pair: "unknown")).Status == ApiResult.Absent, "A pair the device does not have gave a page");
    }

    // Only the pieces that the period needs; a longer period brings the rest, and a page from before is opened again.
    private static async Task OnlyThePeriod()
    {
        await using var here = await new Here().Start();
        await Days(here);
        var told = (await here.Bring(Day.AddDays(1))).Told;
        int few = here.Downloads;
        Check.Require(told is [{ Latest: { } latest, Device: { Name: "Desk", Problem: null } }] && latest == At(26), "The time of the newest line is " + told.SingleOrDefault()?.Latest);
        var narrow = PageOf(await here.Page(Day.AddDays(1), Day.AddDays(2)));
        var row = narrow.Rows.Single(item => item.Run != null && item.Line.Pair == "farpair123456789");
        var detail = new ActivityRequest(ActivityRead.Open, narrow.Next.Query with { Span = row.Run, SpanEnd = row.Line.RecordEnd }, here.Account, row.Line.Pair, row.Line.Log, Device: Far);
        var before = PageOf(await here.Page(detail));
        Partly(await here.Page(Day.AddDays(-2), Day.AddDays(2)), TextKey.DeviceHistoryIncomplete, "A page of days that were not brought");
        await here.Bring(Day.AddDays(1));
        Check.Require(here.Downloads == few, "What was here already was downloaded again");
        await here.Bring(Day.AddDays(-2));
        Check.Require(here.Downloads > few, "The longer period needed no other piece, so the sample proves nothing");
        Check.Require((await here.Page(Day.AddDays(-2), Day.AddDays(2))).IsOk(), "The longer period is not whole");
        var moved = await here.Page(before.Next with { Action = ActivityRead.Newer });
        Check.Require(moved.Status == ApiResult.Missing, "A detail used positions from before its lines moved");
        var old = await here.Page(narrow.Next with { Action = ActivityRead.Newer });
        Check.Require(old.Status == ApiResult.Missing, $"A bookmark from before the lines moved was read as if they had not: {old.Status}");
    }

    private static async Task HalfSent()
    {
        await using var here = await new Here().Start();
        const string pair = "farpair123456789";
        var far = new There(here, Far, pair, FirstRun);
        await far.Name("Desk", (pair, "Pair A"));
        far.Write(Starts(1), File_(2, "0.txt"));
        int last = await far.Send() - 1;
        var length = new FileInfo(far.Log).Length;
        Check.Require(length / Small.DeviceHistoryPieceBytes == last, "The next line would start another piece");
        await here.Bring(Day);
        var half = await here.Page(Day, Day.AddDays(1));
        var sent = Files(half).Reverse().ToArray();
        Check.Require(half.IsOk() && sent.Length is > 0 and < 12, $"Half a send gave {sent.Length} files, {half.Status}");
        Same(sent, Enumerable.Range(0, sent.Length).Select(number => $"{number}.txt"), "Half a send");
        // The last piece grows and new ones follow; a page that is open goes on from where it was.
        far.Write([.. Enumerable.Range(1, 11).Select(number => File_(2 + number, $"{number}.txt"))]);
        Check.Require(await far.Send(number => number >= last) > 3, "The sample fits in too few pieces");
        await here.Bring(Day);
        var whole = await here.Page(Day, Day.AddDays(1));
        Same(Files(whole).Reverse(), Enumerable.Range(0, 12).Select(number => $"{number}.txt"), "The whole send");
        var resumed = await here.Page(PageOf(half).Next with { Action = ActivityRead.Newer });
        Check.Require(resumed.IsOk(), "Lines that were only added ended the bookmark");
        Same(Rows(resumed), Rows(half), "The original window after the last piece grew");
    }

    // A pair that has moved to another account keeps its old name with its old history.
    private static async Task MovedPair()
    {
        await using var here = await new Here().Start();
        var far = new There(here, Far, Moved, FirstRun);
        var before = DeviceRecord.Of(Far, "Desk", new Dictionary<string, string> { [Moved] = "Old name" }, [], null);
        await far.Put(DevicePaths.Record(Far), DeviceRecord.Of(Far, "Desk", new Dictionary<string, string>(), [Moved], before).Write(), new(Day));
        far.Write(File_(1, "old.txt"));
        await far.Send();
        await here.Bring(Day);
        var page = await here.Page(Day, Day.AddDays(1), pair: Moved);
        Check.Require(page.IsOk() && PageOf(page).Rows is [{ PairName: "Old name", Line.Event.Path: "old.txt" }] && (await here.Listed(here.Account)).Devices.Single().Pairs[Moved] == "Old name", "The old history of a moved pair does not open under its old name");
        Nothing(await here.Page(Day, Day.AddDays(1), account: here.Accounts[1]), TextKey.DeviceHistoryOffline, "The page of the same device under another account");
    }

    private static async Task Unfinished()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", Starts(1), File_(2, "during.txt"));
        await here.Bring(Day);
        var page = PageOf(await here.Page(Day, Day.AddDays(1)));
        Check.Require(page.Rows is [{ Run: null, Line.Event.Path: "during.txt" }], "A run without an end shows, or its finished file does not");
        var progress = await here.Page(new ActivityRequest(ActivityRead.Progress, new(DateTime.Today, DateTime.Today.AddDays(1), ActivityFilter.FileChanges, "", [], []), here.Account, Device: Far, Take: 5, First: 0, Count: 5));
        Check.Require(progress.IsOk() && PageOf(progress).Rows.Length == 0, "Files in progress of another device: " + progress.Status);
    }

    /// <summary>A page that stays open.</summary>
    private sealed class Watching : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly Channel<DeviceActivity> told = Channel.CreateUnbounded<DeviceActivity>(), early = Channel.CreateUnbounded<DeviceActivity>();
        internal readonly Task<ApiResult> Call;
        internal Watching(Here here, bool ask = true, string? account = null, string device = Far, bool once = false) => Call = here.Api.Call("device.follow", new DeviceFollow(account ?? here.Account, device, Day, ask, once), stop.Token, async row =>
        {
            var news = Read<DeviceActivity>(row);
            await (IsAnswer(news) ? told : early).Writer.WriteAsync(news);
        });
        internal Task<DeviceActivity> Early(string what) => HostWaits.Comes(what, early.Reader.ReadAsync().AsTask(), Call);
        internal bool NothingEarly => !early.Reader.TryPeek(out _);
        internal Task<DeviceActivity> Next(string what) => HostWaits.Comes(what, told.Reader.ReadAsync().AsTask(), Call);
        /// <summary>The answer that tells a wait; one that is over by the time of the next message comes with it.</summary>
        internal async Task<DeviceActivity> Waiting(string what)
        {
            var news = await Next(what);
            while (!news.Busy) news = await Next(what);
            return news;
        }
        internal async Task<DeviceActivity> Until(string what, Func<DeviceActivity, bool> reached)
        {
            DeviceActivity news;
            do { news = await Next(what); } while (!reached(news));
            return news;
        }
        internal bool Quiet => !told.Reader.TryPeek(out _);
        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            await ((Task)Call).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    // One request when the device is picked, and one for each group that brought something (7.2, 7.4).
    private static async Task Live()
    {
        await using var here = await new Here().Start();
        using var log = LogFiles.OpenApp(here.F.Folder.FullName);
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        await using (var page = new Watching(here))
        {
            Check.Require((await page.Next("the first list")).Latest == At(1), "The first list did not bring the file");
            await here.Listening(1, page.Call);
            Check.Require(here.Asked == 2, $"Picking and the first group made {here.Asked} requests");
            var request = here.Cloud.Snapshot(DevicePaths.Root, recursive: false).Entries.Single(entry => entry.Facts is { IsFolder: false });
            Check.Require(DevicePaths.RequestOf(PathNames.Name(request.Path)) == (Far, here.Own), "The request is not from this device to that one: " + request.Path);
            far.Write(File_(2, "two.txt"));
            await far.Send();
            await page.Until("the next change", news => news.Latest == At(2));
            Same(Files(await here.Page(Day, Day.AddDays(1))), ["two.txt", "one.txt"], "The open page");
            await here.Listening(2, page.Call);
            Check.Require(here.Count(nameof(IRemoteBrowser.Changes)) > 0 && here.Reader.Retry == false, "The viewer waits out a failed continuation");
            Check.Require(here.Asked == 3, $"One more group made {here.Asked - 2} requests");
            // What other devices do to their own folders and to the requests is no reason to ask.
            await new There(here, Second, Moved, Second).Name("Third");
            // A piece that does not arrive is told, but asks for nothing.
            here.Reader.Before = call => { if (call == nameof(IRemoteReader.DownloadAsync)) throw new ItemFailedException("piece", TextKey.DownloadIncomplete, null); };
            far.Write(File_(3, "three.txt"));
            await far.Send();
            await page.Until("the failed download", news => news.Device.Problem == TextKey.DeviceHistoryIncomplete);
            await here.Listening(3, page.Call);
            Check.Require(here.Asked == 3 && page.Quiet, "A failed download asked again");
            Partly(await here.Page(Day, Day.AddDays(1), search: "three"), TextKey.DeviceHistoryIncomplete, "A search without the piece");
            here.Reader.Before = null;
        }
        // Refresh: the piece is tried again; a command asks once and ends.
        var again = await here.Bring(Day, ask: true);
        Check.Require(again.Result.IsOk() && again.Told.Count == 1 && here.Asked == 4, $"Refresh ended {again.Result.Status} with {here.Asked - 3} requests");
        // After a restart the request that is there already is replaced, not refused.
        here.Open();
        int asked = here.Asked;
        var old = here.Cloud.History.Count;
        await here.Bring(Day, ask: true);
        Check.Require(here.Cloud.History.Count == old + 1 && here.Asked == asked + 2, "The request of an earlier start was not replaced");
        // Two devices with nothing new: looking again writes only what the user asked for.
        asked = here.Asked;
        int listens = here.Listens;
        await using (var idle = new Watching(here, ask: false))
        {
            var same = await idle.Next("the list with nothing new");
            Check.Require(same is { Latest: not null, Device: { Id: Far, Problem: null } } && same.Device.Account == here.Account, $"With nothing new the report is {same}");
            await here.Listening(listens + 1, idle.Call);
            Check.Require(here.Asked == asked && idle.Quiet, "A list with nothing new made a request");
        }
        Check.Require(RunLogChecks.ProcessLines(here.F.Folder.FullName).Count(line => line.Contains(nameof(DeviceFollow), StringComparison.Ordinal) && line.Contains(LogFiles.Requested, StringComparison.Ordinal)) >= 3,
            "Picking and Refresh are not in the app's log");
    }

    private static async Task QuietWatch()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, Second, "Pair", File_(1, "first.txt"));
        await here.Listed(here.Account);
        var before = here.Downloads;
        here.Reader.Quiet = true;
        here.Reader.Before = name =>
        {
            if (name == nameof(IRemoteReader.DownloadAsync) && here.Downloads == before + 1)
                throw new ItemFailedException("piece", TextKey.DownloadIncomplete, null);
        };
        await using (var page = new Watching(here, ask: false))
        {
            Check.Require((await page.Next("first failure")).Device.Problem == TextKey.DeviceHistoryIncomplete, "No missing piece");
            await here.Listening(2, page.Call);
            Check.Require(here.Downloads == before + 1 && here.Asked == 0 && page.Quiet, "An idle watch retried, wrote or reported");
        }
        var refresh = await here.Bring(Day, ask: true);
        Check.Require(refresh.Result.IsOk() && refresh.Told.Single().Latest == At(1) && here.Downloads == before + 2 && here.Asked == 1, "Refresh missed the piece");
    }

    private static async Task PausedWatch()
    {
        await using var here = await new Here().Start();
        var far = new There(here, Far, Moved, Second);
        await far.Name("Desk");
        var pause = here.Cloud.RetryAfter;
        var before = here.clock.GetUtcNow();
        here.Reader.Before = name =>
        {
            if (name == nameof(IRemoteBrowser.Poll) && here.Listens == 1)
                throw new RefusedReadException("pause", null, System.Net.HttpStatusCode.TooManyRequests, new(Outcome.Transient, null, null, pause));
        };
        await using var page = new Watching(here, ask: false);
        await page.Waiting("the start of the pause");
        await HostWaits.Comes("provider pause", HostWaits.Until("pause", () => page.Call.IsCompleted || here.clock.AdvanceToNextTimer()), page.Call);
        await page.Next("the end of the pause");
        await here.Listening(2, page.Call);
        Check.Require(here.clock.GetUtcNow() == before + pause && here.Asked == 1 && here.Downloads == 1, "The watch ignored the requested pause or repeated the group");
    }

    private static async Task LostWatch()
    {
        await using var here = await new Here().Start();
        await Days(here);
        var held = here.Reader.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new Watching(here, ask: false);
        Check.Require((await page.Next("first list")).Device.Problem == null, "Not online to begin with");
        await here.Listening(1, page.Call);
        held.SetException(new HttpRequestException("offline"));
        Partly(await HostWaits.Comes("loss during watch", page.Call), TextKey.DeviceHistoryOffline, "The lost watch");
        Nothing(await here.Page(Day, Day.AddDays(1), search: "absent"), TextKey.DeviceHistoryOffline, "Offline search");
        Check.Require(here.Count(nameof(IRemoteBrowser.Poll)) == 1, "The viewer used the feed that waits out network loss");
    }

    private static async Task SenderWait()
    {
        await using var here = await new Here().Start();
        var far = new There(here, Far, Moved, Second);
        await far.Name("Desk");
        var folder = new ActivityFolder((here.Reader.Home, here.Cloud));
        var path = DevicePaths.Folder(Far);
        var list = await folder.ListAsync(path, true, default).LastAsync();
        await far.Name("Study");
        var next = await folder.FollowAsync(path, list.Cursor, default).LastAsync();
        Check.Require(next.Entries.Count != 0 && here.Count(nameof(IRemoteReader.WaitForChangeAsync)) == 1 && here.Reader.Retry == true, "The sender stopped waiting out network loss");
    }

    private static async Task RefusedRequest()
    {
        await using var here = await new Here().Start();
        var (far, _) = await Days(here);
        here.Writer.Down = true;
        var (result, told) = await here.Bring(Day, ask: true);
        Partly(result, TextKey.RequestFailed, "Only the request failed");
        Check.Require(told.Single().Latest != null && here.Asked == 1 && Files(await here.Page(Day, Day.AddDays(1))).Contains("night.txt"), "Request failure lost history or retried");
        await using (var page = new Watching(here))
        {
            var first = await page.Next("the first list");
            Check.Require(first.Device.Problem == TextKey.RequestFailed, "A refusal that is known was not told with the list");
            await here.Listening(1, page.Call);
            Check.Require(page.Quiet, "One refusal was told twice");
            here.Cloud.User.Create(PathNames.Child(DevicePaths.Folder(Far), "notes.txt"), [1]);
            await here.Listening(2, page.Call);
            if (!page.Quiet) Check.Require((await page.Next("the quiet group")).Device.Problem == TextKey.RequestFailed, "The quiet group lost the refusal");
            Check.Require(here.Asked == 2 && page.Quiet, "An unrelated change repeated the failed request");
            var later = new There(here, Far, Moved, Second);
            later.Write(File_(9, "later.txt"));
            await later.Send();
            await here.Listening(3, page.Call);
            Check.Require(here.Asked == 3 && Files(await here.Page(Day, Day.AddDays(1))).Contains("later.txt"), "The watch lost the next group");
            // Listening counts polls, not delivered messages. The preceding quiet group may still be in flight.
            bool Observed(DeviceActivity news, bool reached)
            {
                Console.WriteLine($"Request report: name={news.Device.Name} problem={news.Device.Problem?.ToString() ?? "none"} history={news.History} reading={news.Reading}");
                return reached;
            }
            await page.Until("the new history and its refusal", news => Observed(news,
                news.History > first.History && news.Device.Problem == TextKey.RequestFailed));
            here.Writer.Down = false;
            await far.Name("Study");
            var recovered = await page.Until("the next name", news => Observed(news, news.Device.Name == "Study"));
            Check.Require(recovered.Device.Problem == null, $"The watch did not recover: {recovered}");
            await here.Listening(4, page.Call);
            Check.Require(here.Asked == 4, "The next group did not ask exactly once");
        }
        var sending = here.Writer.Sending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (var page = new Watching(here))
        {
            Check.Require((await page.Next("the list before the refusal")).Device.Problem == null, "The list waited for the request");
            sending.SetException(new HttpRequestException("no connection"));
            Check.Require((await page.Next("the later refusal")).Device.Problem == TextKey.RequestFailed, "A later refusal was not told");
            here.Writer.Sending = null;
        }
        here.Cloud.Faults.Add(new(nameof(IRemoteWriter.UploadAsync), 0, 1, FaultKind.LostAfterWrite));
        var lost = (await here.Bring(Day, ask: true)).Result;
        Partly(lost, TextKey.RequestFailed, "The request lost its reply");
        Check.Require(lost.Reason == nameof(TextKey.FailDropboxOutcomeUnknown) && here.Asked == 6, "A lost write was replayed or lost its reason");
    }

    // Over the pipe, as the window asks: a page that is left, or a host that stops, ends the call at once. The request goes on without it, until the account is disconnected.
    private static async Task LeftPage()
    {
        await using var here = await new Here().Start();
        await Days(here);
        string? Request() => here.Cloud.Snapshot(DevicePaths.Root, recursive: false).Entries.SingleOrDefault(entry => entry.Facts is { IsFolder: false })?.Facts!.Rev;
        var info = ApiExchange.Required<HostInfo>(await here.Api.Call("host.get", new Empty()));
        foreach (var (left, connected, asked) in new[] { (true, true, 1), (false, true, 2), (true, false, 3) })
        {
            var before = Request();
            var sending = here.Writer.Sending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var page = new CancellationTokenSource();
            using var lifetime = new CancellationTokenSource();
            var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await CliAnswerChecks.Served(async server =>
            {
                try { await HostWaits.Comes("the end of the call", HostServer.DispatchAsync(server, here.Api, lifetime.Token)); }
                catch (Exception e) when (e is IOException or OperationCanceledException) { }
            }, async client =>
            {
                var call = ApiExchange.Send(client, "device.follow", new DeviceFollow(here.Account, Far, Day, Ask: true), info.Instance, page.Token, _ => { first.TrySetResult(); return Task.CompletedTask; });
                await HostWaits.Comes("the first list", first.Task, call);
                await (left ? page : lifetime).CancelAsync();
                await HostWaits.Comes("the page's end", call);
                return true;
            });
            await HostWaits.Until("the request was on its way", () => here.Asked == asked);
            Check.Require(Request() == before, "The request did not wait for its connection");
            if (!connected) Check.Require((await here.Api.Call("account.disconnect", new AccountId(here.Account))).IsOk(), "The account was not disconnected");
            sending.SetResult();
            if (connected) await HostWaits.Until("the request after its page ended", () => Request() != before);
            Check.Require(here.Asked == asked && (Request() != before) == connected, "The request was repeated, or written for an account that is gone");
        }
    }

    // Refresh is pressed again while Dropbox makes the request wait: one is under way for the device, whoever leaves, and only a press after its end makes another.
    // Whoever waits for it is told how it ended, a refusal too.
    private static async Task SharedRequest()
    {
        await using var here = await new Here().Start();
        await Days(here);
        await new There(here, Second, Moved, Second).Name("Study");
        var sending = here.Writer.Sending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            foreach (var press in new[] { "first", "second" })
            {
                await using var left = new Watching(here);
                await left.Next($"the list of the {press} press");
            }
            await using var page = new Watching(here);
            await page.Next("the list of the third press");
            Check.Require(here.Asked == 1, $"Three presses made {here.Asked} requests");
            here.Writer.Sending = null;
            var other = await HostWaits.Comes("the answer about another device", here.Bring(Day, ask: true, device: Second));
            Check.Require(other.Result.IsOk() && here.Asked == 2 && here.Listens == 0, "Another device waited for the request, or the page did not");
            // Keep the fake's unrelated upload notification out of the answer to this shared request.
            here.Reader.Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            sending.SetResult();
            await here.Listening(1, page.Call);
            Check.Require(page.Quiet && here.Asked == 2, $"The page that stayed did not get the end of the request: quiet={page.Quiet}, requests={here.Asked}");
            Check.Require((await here.Bring(Day, ask: true)).Result.IsOk() && here.Asked == 3, "A press after the end did not make one new request");

            sending = here.Writer.Sending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var first = new Watching(here);
            await first.Next("the list of the page that asked");
            await using var second = new Watching(here);
            await second.Next("the list of the page that joined");
            Check.Require(here.Asked == 4, $"Two pages made {here.Asked - 3} requests");
            sending.SetException(new HttpRequestException("no connection"));
            foreach (var waiting in new[] { first, second })
                Check.Require((await waiting.Next("the refusal")).Device.Problem == TextKey.RequestFailed, "A page that waited for the refused request was told something else");
            here.Writer.Sending = null;
            Check.Require((await here.Bring(Day, ask: true)).Result.IsOk() && here.Asked == 5, "A press after the refusal did not make one new request");
        }
        finally { sending.TrySetResult(); } // A check that failed leaves no request held.
    }

    private static async Task UnreadablePiece()
    {
        await using var here = await new Here().Start();
        var far = new There(here, Far, Moved, Second);
        await far.Name("Desk", (Moved, "Pair"));
        await here.Bring(Day);
        var empty = await here.Page(Day, Day.AddDays(1), pair: Moved);
        Check.Require(empty.IsOk() && PageOf(empty).Rows.Length == 0, "A named pair without pieces did not give an empty page");
        far.Write(File_(1, "first.txt"));
        await far.Send();
        foreach (var missingVersion in new[] { true, false })
        {
            here.Reader.Change = item => item.Path == far.PathOf(0) && item.Facts is { } facts
                ? item with { Facts = missingVersion ? facts with { Rev = null, Size = -1 } : facts with { Modified = 0, Size = -1 } } : item;
            Partly((await here.Bring(Day)).Result, TextKey.DeviceHistoryIncomplete, "Unreadable metadata");
            Nothing(await here.Page(Day, Day.AddDays(1)), TextKey.DeviceHistoryIncomplete, "Unreadable search");
        }
        here.Reader.Change = null;
        Check.Require((await here.Bring(Day)).Result.IsOk(), "Valid metadata did not clear the failure");
        Same(Files(await here.Page(Day, Day.AddDays(1))), ["first.txt"], "Recovered piece");
    }

    private static async Task BlockedPage()
    {
        await using var here = await new Here().Start();
        await Days(here);
        await here.Bring(Day.AddDays(-2));
        var request = new ActivityRequest(ActivityRead.Open, new(Day, Day.AddDays(1), ActivityFilter.AllActivity, "", [], []), here.Account, Device: Far);
        var page = await here.Api.Call("activity.page", request, default, _ => throw new InvalidDataException("A page waited for a progress reply"));
        Check.Require(page.IsOk() && PageOf(page).Next.PreviousDay == Day.AddDays(-1), "The previous day was not delivered with the page");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var follow = here.Api.Call("device.follow", new DeviceFollow(here.Account, Far, Day, false), default, _ => { started.TrySetResult(); return release.Task; });
        await HostWaits.Comes("a suspended progress reply", started.Task, follow);
        try
        {
            var disconnect = here.Api.Call("account.disconnect", new AccountId(here.Account));
            Check.Require((await HostWaits.Comes("disconnect during progress", disconnect)).IsOk(), "Disconnect failed");
            here.Connect(here.Account);
            Nothing(await here.Page(Day, Day.AddDays(1)), TextKey.DeviceHistoryOffline, "Old client after reconnect");
        }
        finally { release.SetResult(); }
        Check.Require((await follow).Status == ApiResult.Absent, "A suspended watch answered after disconnect");
    }

    private static async Task OrderedPieces()
    {
        foreach (int count in new[] { 10, 20 })
        {
            await using var here = await new Here().Start();
            var far = await Written(here, Second, "Pair", [.. Enumerable.Range(0, count).Select(i => File_(count - i, $"{i}.txt"))]);
            int pieces = await far.Send();
            Check.Require(pieces > 1 && (await here.Bring(Day)).Result.IsOk(), "Not enough pieces");
            var page = await here.Page(Day, Day.AddDays(1));
            Check.Require(Files(page).Length == count && PageOf(page).Next.Positions is [{ Log: Second }], "Cold joining moved lines instead of appending in piece order");
            await here.Bring(Day);
            Check.Require(here.Downloads == pieces + 1, "Unchanged pieces came twice");
        }
    }

    private static async Task AnswerDuringFirstList()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        // The answer comes after the list was taken and before the page follows it.
        var answered = 0;
        here.Reader.Before = call =>
        {
            if (call != nameof(IRemoteReader.DownloadAsync) || Interlocked.Exchange(ref answered, 1) != 0) return;
            far.Write(File_(2, "answer.txt"));
            far.Send().GetAwaiter().GetResult();
        };
        await using var page = new Watching(here);
        await page.Until("the answer during the first list", news => news.Latest == At(2));
        Same(Files(await here.Page(Day, Day.AddDays(1))), ["answer.txt", "one.txt"], "The answer during listing");
        await here.Listening(2, page.Call);
        Check.Require(here.Asked == 3, $"The answer led to {here.Asked - 2} further requests");
    }

    private static async Task NewName()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        await using var page = new Watching(here);
        Check.Require((await page.Next("the first list")).Device.Name == "Desk", "The first name is wrong");
        int downloads = here.Downloads;
        await far.Name("Study", (Moved, "Pair C"));
        var now = await page.Next("the new name");
        Check.Require(now.Device is { Name: "Study", Problem: null } && now.Device.Pairs[Moved] == "Pair C" && now.Latest == At(1) && here.Downloads == downloads + 1, "A new name alone did not reach the open page");
        Check.Require(PageOf(await here.Page(Day, Day.AddDays(1))).Rows is [{ PairName: "Pair C" }], "The rows keep the old name of the pair");
    }

    private static Task<There> Long(Here here) =>
        Written(here, FirstRun, "Pair B", [.. Enumerable.Range(0, 20).Select(number => File_(-20 + number, $"{number}.txt"))]);

    private static async Task Gap()
    {
        await using var here = await new Here().Start();
        var far = await Long(here);
        Check.Require(await far.Send(number => number != 1) > 3, "The sample fits in too few pieces");
        var since = Day.AddDays(-2);
        var (result, told) = await here.Bring(since);
        Partly(result, TextKey.DeviceHistoryIncomplete, "A piece missing between two others");
        Check.Require(told.Single().Device.Problem == TextKey.DeviceHistoryIncomplete, "The page is not told of the missing piece");
        Partly(await here.Page(since, Day.AddDays(1), search: "nothing like it"), TextKey.DeviceHistoryIncomplete, "An empty search over a gap");
        await far.Send(number => number == 1);
        Check.Require((await here.Bring(since)).Result.IsOk(), "The piece came and the history is still not whole");
        Same(Files(await here.Page(since, Day.AddDays(1))).Reverse(), Enumerable.Range(0, 20).Select(number => $"{number}.txt"), "With the piece put between the others");
    }

    private static async Task Damaged()
    {
        await using var here = await new Here().Start();
        var far = await Long(here);
        await far.Send();
        var since = Day.AddDays(-2);
        await far.Put(far.PathOf(1), "no gzip file at all, only text"u8.ToArray(), At(-10));
        Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "A damaged piece");
        var page = await here.Page(since, Day.AddDays(1), search: "nothing like it");
        Partly(page, TextKey.DeviceHistoryIncomplete, "An empty search with a damaged piece");
        Check.Require(Files(await here.Page(since, Day.AddDays(1))).Length is > 0 and < 20, "One damaged piece took the others with it");
        await far.Put(DevicePaths.Record(Far), "{"u8.ToArray(), new(Day));
        await far.Send();
        Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "A damaged record");
        Check.Require(PageOf(await here.Page(since, Day.AddDays(1))).Rows is { Length: 20 } rows && rows.All(row => row.PairName == "Pair B"), "A damaged record took the names or the rows that were here");
        Check.Require((await here.Listed(here.Account)).Devices.Single() is { Name: "Desk", Problem: TextKey.DeviceHistoryIncomplete }, "The choice does not say that the record is damaged");
    }

    private static async Task Expired()
    {
        await using var here = await new Here().Start();
        var far = await Long(here);
        await far.Send(number => number > 1);
        var since = Day.AddDays(-2);
        Check.Require((await here.Bring(since)).Result.IsOk(), "A missing beginning counts as a gap");
        var none = await here.Page(since, Day.AddDays(1), search: "nothing like it");
        Check.Require(none.IsOk() && PageOf(none).Rows.Length == 0, "With everything here an empty search is not simply empty: " + none.Status);
    }

    // The page waits for the first report, so it comes even when the folder has nothing yet.
    private static async Task FirstReport()
    {
        await using var here = await new Here().Start();
        here.Cloud.User.CreateFolder(DevicePaths.Folder(Far));
        await using var page = new Watching(here);
        var first = await page.Next("the first report");
        Check.Require(first is { Latest: null, Device: { Id: Far, Problem: TextKey.DeviceHistoryIncomplete } } && first.Device.Account == here.Account, $"With nothing in the folder the report is {first}");
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        var next = await page.Next("the name");
        while (next.Latest == null) next = await page.Next("the first file");
        Check.Require(next is { Device: { Name: "Desk", Problem: null } } && next.Latest == At(1), $"The problem stayed after everything had come: {next}");
    }

    // A log that comes while a page is open joins when the page is opened again, never as a log that is written here.
    private static async Task LaterLog()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        await here.Bring(Day);
        var open = PageOf(await here.Page(Day, Day.AddDays(1)));
        var later = new There(here, Far, Moved, "f00d0000000000000000000000000004");
        later.Write(File_(2, "two.txt"));
        await later.Send();
        await here.Bring(Day);
        var newer = await here.Page(open.Next with { Action = ActivityRead.Newer });
        Check.Require(newer.IsOk() && PageOf(newer).Next.Positions is [{ Current: false }], "A log of the other device joined the bookmark as one that is written here: " + newer.Status);
        var again = await here.Page(Day, Day.AddDays(1));
        Same(Files(again), ["two.txt", "one.txt"], "Opened again");
        Check.Require(PageOf(again).Next.Positions!.All(place => !place.Current), "A log of the other device counts as one that is written here");
    }

    // The folder goes away, before a list or between two of its pages: what is here stays, and it is never whole.
    private static async Task Vanished()
    {
        await using var here = await new Here().Start();
        var far = await Long(here);
        await far.Send();
        var since = Day.AddDays(-2);
        await here.Bring(since);
        var deleted = 0;
        here.Cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync), 1, 1, FaultKind.ListingFailed));
        Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "A list that broke off");
        Partly(await here.Page(since, Day.AddDays(1), search: "nothing like it"), TextKey.DeviceHistoryIncomplete, "An empty search after it");
        here.Reader.Cut = true;
        Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "A folder that went away between two pages");
        Partly(await here.Page(since, Day.AddDays(1), search: "nothing like it"), TextKey.DeviceHistoryIncomplete, "An empty search after that");
        here.Reader.Cut = false;
        Check.Require((await here.Bring(since)).Result.IsOk(), "A whole list did not cure it");
        await using (var page = new Watching(here, ask: false))
        {
            await page.Next("the first list");
            here.Reader.Before = call => { if (call == nameof(IRemoteReader.ContinueAsync) && deleted++ == 0) throw new FileNotFoundException(); };
            here.Cloud.User.Delete(DevicePaths.Folder(Far));
            var ended = await HostWaits.Comes("the page ended", page.Call);
            Partly(ended, TextKey.DeviceHistoryIncomplete, "Following a folder that went away");
        }
        Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "A list of a folder that is gone");
        var kept = await here.Page(since, Day.AddDays(1));
        Partly(kept, TextKey.DeviceHistoryIncomplete, "The page after it");
        Check.Require(Files(kept).Length == 20, "What was downloaded went with the folder");
        Check.Require((await here.Listed(here.Account)).Devices.Length == 0, "A deleted device is still in the choice");
        var unknown = await here.Bring(since, device: Second);
        Check.Require(unknown is { Result: { Status: ApiResult.Failed, Refusal: TextKey.DeviceHistoryIncomplete }, Told.Count: 0 }, $"A device without a folder gave {unknown.Result.Status}");
        Nothing(await here.Page(since, Day.AddDays(1), device: Second), TextKey.DeviceHistoryIncomplete, "The page of a device without a folder");
    }

    private static async Task Newer()
    {
        await using var here = await new Here().Start();
        var far = await Long(here);
        await far.Send();
        await far.Put(DevicePaths.Record(Far), """{"format":2,"id":"x","name":"Desk","pairs":7}"""u8.ToArray(), new(Day));
        Check.Require((await here.Listed(here.Account)).Devices.Single() is { Name: "Desk", Problem: TextKey.DeviceFormatNewer }, "The choice does not name the device of a later format");
        int before = here.Downloads;
        var (result, told) = await here.Bring(Day.AddDays(-2));
        Partly(result, TextKey.DeviceFormatNewer, "A later format");
        Check.Require(told.Single().Device is { Name: "Desk", Problem: TextKey.DeviceFormatNewer } && here.Downloads == before, "Pieces of a later format were read");
        Check.Require(await here.Page(Day, Day.AddDays(1)) is { Status: ApiResult.Refused, Refusal: TextKey.DeviceFormatNewer }, "A page of a later format opened");
    }

    private static async Task Offline()
    {
        await using var here = await new Here().Start();
        await Days(here);
        using var log = LogFiles.OpenApp(here.F.Folder.FullName);
        Nothing(await here.Page(Day, Day.AddDays(1), pair: Moved), TextKey.DeviceHistoryOffline, "The page before anything was downloaded");
        here.Reader.Down = here.Writer.Down = true;
        Check.Require(await here.Bring(Day, ask: true) is { Result: { Status: ApiResult.Failed, Refusal: TextKey.DeviceHistoryOffline }, Told.Count: 0 }, "Without a connection and without history");
        here.Reader.Down = here.Writer.Down = false;
        await here.Bring(Day);
        here.Reader.Down = here.Writer.Down = true;
        var (result, told) = await here.Bring(Day, ask: true);
        Partly(result, TextKey.DeviceHistoryOffline, "Without a connection");
        Check.Require(told.Single() is { Latest: not null, Device.Name: "Desk" }, "The history that is here was not told");
        // The list ends without the request, and tells how that ended only when it has.
        int Refusals() => RunLogChecks.ProcessLines(here.F.Folder.FullName).Count(line => line.Contains(nameof(HttpRequestException), StringComparison.Ordinal) && line.Contains(nameof(DeviceFollow), StringComparison.Ordinal));
        foreach (var refused in new[] { true, false })
        {
            var before = Refusals();
            here.Reader.Down = false;
            here.Writer.Down = refused;
            here.Writer.Sending = refused ? null : new(TaskCreationOptions.RunContinuationsAsynchronously);
            var list = here.Reader.Listing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var watch = new Watching(here);
            if (refused) await HostWaits.Until("the refused request", () => Refusals() > before);
            list.SetException(new HttpRequestException("no connection"));
            Partly(await HostWaits.Comes("the offline report", watch.Call), TextKey.DeviceHistoryOffline, "The offline watch");
            var news = await watch.Next("the cached history");
            Check.Require(news.Latest != null && news.Device.Problem == TextKey.DeviceHistoryOffline
                && watch.Quiet, "The request hid the offline history");
            here.Writer.Sending?.SetResult();
        }
        here.Writer.Sending = null;
        here.Reader.Listing = null;
        here.Reader.Down = true;
        var page = await here.Page(Day, Day.AddDays(1));
        Partly(page, TextKey.DeviceHistoryOffline, "The page without a connection");
        Check.Require(Files(page).Contains("night.txt"), "The history that is here does not show");
    }

    private static async Task BadIds()
    {
        await using var here = await new Here().Start();
        await Days(here);
        foreach (var bad in new[] { "", "..", "../state", Far.ToUpperInvariant(), Far[1..], Far + "/x" })
            Check.Require((await here.Bring(Day, ask: true, device: bad)).Result.Status == ApiResult.Invalid && (await here.Page(Day, Day.AddDays(1), device: bad)).Status == ApiResult.Invalid, $"'{bad}' was taken for another device");
        Check.Require((await here.Bring(Day, ask: true, device: here.Own)).Result.Status == ApiResult.Invalid, "This device was followed as another one");
        Check.Require((await here.Bring(Day, account: "..")).Result.Status == ApiResult.Absent, "An unknown account was followed");
        Check.Require(await here.Page(new ActivityRequest(ActivityRead.Open, new(Day, Day.AddDays(1), ActivityFilter.AllActivity, "", [], []), Device: Far)) is { Status: ApiResult.Invalid, Refusal: TextKey.DeviceAccountRequired }, "A device was read without its account");
        Check.Require(here.Asked == 0 && here.Stored.Length == 0, "A refused call wrote something");
        // Names that no device writes, among those it does.
        foreach (var name in new[] { "notes.txt", "..-" + Second + "-0.log.gz", Moved + "-" + Second + "-01.log.gz" }) here.Cloud.User.Create(PathNames.Child(DevicePaths.Folder(Far), name), [1]);
        Check.Require((await here.Bring(Day)).Result.IsOk(), "A foreign file in the folder spoiled the history");
        var inside = Path.Combine(here.Store, here.Account, Far);
        Check.Require(here.Stored.Where(File.Exists).ToArray() is { Length: 2 } logs && logs.All(path => Path.GetDirectoryName(path) == inside), "The store holds something else: " + string.Join(", ", here.Stored));
    }

    // Empty after a start and after a disconnect, also when the account is connected again (7.3).
    private static async Task EmptyStore()
    {
        await using var here = await new Here().Start();
        await Days(here);
        var id = here.Own;
        await here.Bring(Day);
        Check.Require(here.Stored.Length != 0, "Nothing was stored, so the check proves nothing");
        here.Open();
        Check.Require(here.Stored.Length == 0 && here.Own == id, "A start left downloaded history, or took the device's ID");
        Nothing(await here.Page(Day, Day.AddDays(1)), TextKey.DeviceHistoryOffline, "The page after a start");
        await here.Bring(Day);
        await here.Bring(Day, account: here.Accounts[1]);
        await using (var page = new Watching(here, ask: false))
        {
            await page.Next("the open page");
            Check.Require((await here.Api.Call("account.disconnect", new AccountId(here.Account))).IsOk(), "The account was not disconnected");
            Check.Require(here.Stored.All(path => !path.Contains(here.Account, StringComparison.Ordinal)), "A disconnect left the history of its account");
            Check.Require(await HostWaits.Comes("the open page ended", page.Call) is { Status: ApiResult.Absent, Refusal: TextKey.AccountMissing }, "The open page of a disconnected account goes on");
        }
        Check.Require((await here.Page(Day, Day.AddDays(1), account: here.Accounts[1])).IsOk(), "The disconnect took the history of another account");
        here.Connect(here.Account);
        Nothing(await here.Page(Day, Day.AddDays(1)), TextKey.DeviceHistoryOffline, "The page of an account that is connected again");
        Check.Require(here.Stored.All(path => !path.Contains(here.Account, StringComparison.Ordinal)), "Connected again, the account has its old downloads");
        Check.Require((await here.Bring(Day)).Result.IsOk() && (await here.Page(Day, Day.AddDays(1))).IsOk(), "Connected again, the account cannot be looked at");
    }

    /// <summary>The first pieces of the device's log are here, and the others came while its file could not be written. Gives that file.</summary>
    private static async Task<string> Refused(Here here)
    {
        var far = await Long(here);
        await far.Send(number => number < 2);
        var since = Day.AddDays(-2);
        await here.Bring(since);
        Check.Require(LinesOf(await Lines(here, Moved, FirstRun)).Items.Count > 0, "The log is not here, so the check proves nothing");
        var log = here.Stored.Single(File.Exists);
        await far.Send();
        using (new FileStream(log, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "A log that could not be written");
        return log;
    }

    // A log whose lines could not be put in place counts for nothing, and comes whole at the next try.
    private static async Task RefusedDisk()
    {
        await using var here = await new Here().Start();
        var since = Day.AddDays(-2);
        var log = await Refused(here);
        await File.WriteAllTextAsync(log, "half a li"); // As a full disk can leave it.
        Partly(await here.Page(since, Day.AddDays(1)), TextKey.DeviceHistoryIncomplete, "The page after it");
        Check.Require((await here.Bring(since)).Result.IsOk(), "The log did not come again");
        Same(Files(await here.Page(since, Day.AddDays(1))).Reverse(), Enumerable.Range(0, 20).Select(number => $"{number}.txt"), "The log that came again");
    }

    private static readonly DevicePair[] Reported = [new("farpair123456789", "D:\\", "/", false, true, 3, [new(null, "FailLocalNoSpace"), new("a.txt", "FailLocalNoSpace")]), new(Moved, "Folder", "Folder", true, false, 0, [])];
    private static DeviceRecord Record(string name, IReadOnlyList<DevicePair>? report) =>
        DeviceRecord.Of(Far, name, new Dictionary<string, string> { ["farpair123456789"] = "Pair A", [Moved] = "Pair B" }, [], null) with { Report = report };
    private static void Reports(DeviceActivity told, string name, IReadOnlyList<DevicePair>? report, DateTimeOffset? changed, string what) =>
        Check.Require(told.Device.Name == name && JsonSerializer.Serialize(told.Report) == JsonSerializer.Serialize(report) && told.ChangedAt == changed, $"{what}: {told.Device.Name}, {told.ChangedAt:O}, {JsonSerializer.Serialize(told.Report)}");

    /// <summary>The device has sent one file, and at three the report of its two pairs.</summary>
    private static async Task<There> SentReport(Here here)
    {
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        await far.Put(DevicePaths.Record(Far), Record("Desk", Reported).Write(), At(3));
        return far;
    }

    // The report comes with the time of its own version to the page that follows, and never to the list of devices.
    private static async Task ReportArrives()
    {
        await using var here = await new Here().Start();
        var far = await SentReport(here);
        await using (var page = new Watching(here, ask: false))
        {
            Reports(await page.Next("the report"), "Desk", Reported, At(3), "The first report");
            await far.Put(DevicePaths.Record(Far), Record("Desk", []).Write(), At(4));
            Reports(await page.Until("no pairs", news => news.ChangedAt == At(4)), "Desk", [], At(4), "A device without current pairs");
            await far.Put(DevicePaths.Record(Far), Record("Desk", null).Write(), At(5));
            var gone = await page.Until("no report", news => news.Report == null);
            Reports(gone, "Desk", null, null, "A report that vanished");
            Check.Require(gone.Latest == At(1) && gone.Device.Problem == null, "The history went with the report");
            await far.Put(DevicePaths.Record(Far), Record("Desk", Reported).Write(), At(6));
            Reports(await page.Until("the report again", news => news.ChangedAt == At(6)), "Desk", Reported, At(6), "The report again");
        }
        var list = JsonSerializer.Serialize(await here.Api.Call("device.list", new DeviceList(here.Account)), ApiWire.Json);
        Check.Require(list.Contains("Desk", StringComparison.Ordinal) && !list.Contains("report", StringComparison.OrdinalIgnoreCase) && !list.Contains("changedAt", StringComparison.Ordinal), "The list of devices carries a report: " + list);
    }

    // The picker already knows the report. Completing the list changes only what was missing, not the history number.
    private static async Task IdleDevice()
    {
        await using var here = await new Here().Start();
        var far = new There(here, Far, Moved, FirstRun);
        await far.Put(DevicePaths.Record(Far), Record("Desk", Reported).Write(), At(3));
        var picked = (await here.Listed(here.Account)).Devices.Single();
        var list = here.Reader.Listing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new Watching(here, ask: false, device: picked.Id);
        var held = await page.Early("the picked report");
        Reports(held, "Desk", Reported, At(3), "Before the list");
        Check.Require(held is { History: 0, Latest: null, Device.Problem: TextKey.DeviceHistoryOffline }, "The unlisted device looked complete");
        Partly(await Logs(here, Moved, At(0)), TextKey.DeviceHistoryOffline, "Before the list");
        list.SetResult();
        var whole = await page.Next("the empty period");
        Reports(whole, "Desk", Reported, At(3), "After the list");
        var logs = await Logs(here, Moved, At(0));
        Check.Require(whole is { History: 0, Latest: null, Device.Problem: null } && logs.IsOk() && LogsOf(logs).Length == 0,
            "The empty period was not complete after listing");
    }

    // Another look while the list is held: what is here comes first, with its own time, and the end of the reading says that nothing came. A look that asks once tells the same.
    private static async Task HeldFirst()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        await here.Bring(Day);
        foreach (var once in new[] { true, false })
        {
            var release = here.Reader.Listing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var page = new Watching(here, ask: false, once: once);
            var held = await page.Early("the report that is here");
            Reports(held, "Desk", Reported, At(3), "The held report");
            Check.Require(held is { Reading: true, RetryAtUtc: null, Device.Problem: null } && held.Latest == At(1) && page.Quiet, "What is here was not told as such");
            release.SetResult();
            if (once) await HostWaits.Comes("the end of the call", page.Call); // Everything was told before it.
            var end = await page.Next("the end of the first list");
            Reports(end, "Desk", Reported, At(3), "The report after the list");
            Check.Require(end is { Reading: false, RetryAtUtc: null } && end.Latest == At(1), "The end of the reading claims that something came");
            if (once) Check.Require((await page.Call).IsOk(), "The look that asks once failed");
            else await here.Listening(1, page.Call);
            Check.Require(page.NothingEarly && page.Quiet, "An unchanged report was told twice");
        }
    }

    // A first look at a device whose history is large: its report does not wait for the pieces.
    private static async Task ReportBeforePieces()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        here.Reader.Content = (path, content) => path == DevicePaths.Record(Far) ? content : After(release.Task, content);
        await using var page = new Watching(here, ask: false);
        var first = await page.Early("the report");
        Reports(first, "Desk", Reported, At(3), "The report before its history");
        Check.Require(first is { Latest: null, Reading: true } && page.Quiet, "The report came as if its history were here");
        release.SetResult();
        var whole = await page.Next("the history");
        Reports(whole, "Desk", Reported, At(3), "The report with its history");
        Check.Require(whole.Latest == At(1) && whole.Reading == false, "The history did not come after its report");
    }

    private static async Task<Stream> After(Task free, Task<Stream> content)
    {
        await free;
        return await content;
    }

    // Dropbox refuses the first list: the call ends with that reason at once, also while the request is held, and nothing asks again by itself.
    private static async Task RefusedList()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        await here.Bring(Day);
        // The reason is what Dropbox answered, however long it asks to wait.
        foreach (var pause in new[] { here.Cloud.RetryAfter, TimeSpan.Zero })
        {
            var lists = here.Count(nameof(IRemoteReader.ChildrenAsync));
            here.Reader.Before = name =>
            {
                if (name == nameof(IRemoteReader.ChildrenAsync))
                    throw new RefusedReadException("refused", null, System.Net.HttpStatusCode.TooManyRequests, new(Outcome.Transient, null, null, pause));
            };
            here.Writer.Sending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var page = new Watching(here);
            Partly(await HostWaits.Comes("the end of the refused list", page.Call), TextKey.OutcomeBusy, "The refused list");
            Reports(await page.Next("the refusal"), "Desk", Reported, At(3), "The report beside the refusal");
            Check.Require(here.Count(nameof(IRemoteReader.ChildrenAsync)) == lists + 1, "The refused list was repeated");
            here.Writer.Sending.SetResult();
        }
    }

    // A read of an account that Dropbox has just slowed down: it waits as long as asked.
    private static async Task<Func<Task>> Slowed(TimeProvider clock, TimeSpan pause)
    {
        var calls = 0;
        var provider = DropboxProviderChecks.Provider(DropboxProviderChecks.BoundApi(new HttpClient(new DropboxProviderChecks.ReplyWire((_, _) =>
        {
            if (++calls > 1) return DropboxProviderChecks.Json(DropboxProviderChecks.FolderReply);
            var refusal = DispatcherChecks.SlowDown(DropboxProtocol.TooManyRequests);
            refusal.Headers.RetryAfter = new(pause);
            return Task.FromResult(refusal);
        })), clock));
        await provider.CallRouteAsync(DropboxProtocol.GetMetadata, "{}", null, 0, null, default);
        return () => provider.ReadOneAsync("/File", default);
    }

    // Reads that wait side by side are one wait, from the first that waits to the last, and its end is that of the last. The request's own wait is none of the reading.
    private static async Task BusyReads()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        var start = here.clock.GetUtcNow();
        var longer = await Slowed(here.clock, TimeSpan.FromSeconds(30));
        var shorter = await Slowed(here.clock, TimeSpan.FromSeconds(10));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registered = new TaskCompletionSource<(PairActivitySlot Slot, Task First)>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Stream> Limited(Task<Stream> content)
        {
            var first = shorter();
            var both = Task.WhenAll(first, longer());
            registered.TrySetResult((PairActivitySlot.Current.Value!, first));
            await both;
            await release.Task;
            return await content;
        }
        here.Reader.Content = (path, content) => path == DevicePaths.Record(Far) ? content : Limited(content);
        await using var page = new Watching(here, ask: false);
        var news = await page.Early("the report");
        while (news.RetryAtUtc == null) news = await page.Early("the start of the wait");
        Reports(news, "Desk", Reported, At(3), "The report beside the wait");
        // The shorter one begins first, so its end can be told before that of both.
        if (news.RetryAtUtc == start.AddSeconds(10))
        {
            news = await page.Early("the end of the longer wait");
            Reports(news, "Desk", Reported, At(3), "The report beside the wait");
        }
        Check.Require(news is { Busy: true, Reading: true } && news.RetryAtUtc == start.AddSeconds(30) && page.Quiet, $"The wait was not told with the end of the longer one, or as an answer: {news}");
        var (slot, ended) = await HostWaits.Comes("both delays registered", registered.Task, page.Call);
        Check.Require(here.clock.AdvanceToNextTimer() && here.clock.GetUtcNow() == start.AddSeconds(10), "The first delay was not ten seconds");
        await HostWaits.Comes("the end of the shorter wait", ended, page.Call);
        Check.Require(slot.Wait is { Kind: PairActivityKind.WaitForDropbox } left && left.RetryAtUtc == start.AddSeconds(30), $"The end of one wait hid the other: {slot.Wait}");
        Check.Require(here.clock.AdvanceToNextTimer() && here.clock.GetUtcNow() == start.AddSeconds(30), "The later delay was not thirty seconds");
        // The end of the shorter one changed nothing, so the next message is that the wait is over.
        news = await page.Early("the end of the wait");
        Check.Require(news is { Busy: false, Reading: true, RetryAtUtc: null } && here.clock.GetUtcNow() == start + TimeSpan.FromSeconds(30), "The wait did not end with the longer one");
        release.SetResult();
        Check.Require(await page.Next("the history") is { Reading: false, RetryAtUtc: null } whole && whole.Latest == At(1), "The history did not come after the wait");
        await here.Listening(1, page.Call);
        Check.Require(page.NothingEarly, "A second wait was told");
    }

    // Ten waits in a row while the window takes its time over one message: only the last of them is told, and only the state that is then.
    private static async Task ManyWaits()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        await here.Bring(Day);
        var start = here.clock.GetUtcNow();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new TaskCompletionSource<PairActivitySlot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var taken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        here.Reader.Listing = release;
        here.Reader.Before = name =>
        {
            if (name == nameof(IRemoteReader.ChildrenAsync)) reads.SetResult(PairActivitySlot.Current.Value!);
        };
        var told = new System.Collections.Concurrent.ConcurrentQueue<DeviceActivity>();
        using var stop = new CancellationTokenSource();
        var call = here.Api.Call("device.follow", new DeviceFollow(here.Account, Far, Day, false), stop.Token, row =>
        {
            told.Enqueue(Read<DeviceActivity>(row));
            return told.Count == 2 ? taken.Task : Task.CompletedTask;
        });
        var slot = await HostWaits.Comes("the first list", reads.Task, call);
        await HostWaits.Until("the held report", () => told.Count == 1);
        for (var wait = 1; wait <= 10; wait++)
        {
            slot.Wait = null;
            slot.Wait = new(PairActivityKind.WaitForDropbox, RetryAtUtc: start.AddSeconds(wait));
            await HostWaits.Until("the first wait", () => told.Count == 2);
        }
        taken.SetResult();
        await HostWaits.Until("the tenth wait", () => told.Count >= 3);
        slot.Wait = null;
        await HostWaits.Until("its end", () => told.Count >= 4);
        release.SetResult();
        await here.Listening(1, call);
        await HostWaits.Until("the settled history", () => told.Count >= 5);
        await stop.CancelAsync();
        await ((Task)call).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Check.Require(told.Count == 5, $"Ten waits in a row made {told.Count} messages instead of 5");
        Check.Require(told.Select(news => news.RetryAtUtc).SequenceEqual([null, start.AddSeconds(1), start.AddSeconds(10), null, null]) && told.Select(news => news.Reading).SequenceEqual([true, true, true, true, false]), "A wait that was over was told");
        foreach (var news in told) Reports(news, "Desk", Reported, At(3), "One of the messages");
    }

    // A window that is gone, seen by the message or by the call: its reading has ended when the call ends, so nothing goes on in its name.
    private static async Task LostReader()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        here.Reader.Content = (path, content) => path == DevicePaths.Record(Far) ? content : After(new TaskCompletionSource().Task, content);
        foreach (var lost in new[] { true, false })
        {
            here.Open();
            using var stop = new CancellationTokenSource();
            bool delivered = false;
            var call = here.Api.Call("device.follow", new DeviceFollow(here.Account, Far, Day, false), stop.Token, async _ =>
            {
                delivered = true;
                if (lost) throw new IOException("the window is gone");
                await stop.CancelAsync();
            });
            await HostWaits.Until("the end of the call", () => call.IsCompleted);
            Check.Require(delivered && (lost ? (await call).Status == ApiResult.Failed : call.IsCanceled), "The reader did not terminate with its window");
            // The choice asks for a device's record only while nothing else is brought from it.
            var reads = here.Count(nameof(IRemoteReader.ReadOneAsync));
            await here.Listed(here.Account);
            Check.Require(here.Count(nameof(IRemoteReader.ReadOneAsync)) == reads + 1, $"The reading went on after its window was {(lost ? "lost" : "closed")}");
        }
    }

    // The request alone waits, in the real limiter: the reading does not, so nothing is told of it.
    private static async Task RequestWait()
    {
        await using var here = await new Here().Start();
        await SentReport(here);
        await here.Bring(Day);
        here.Writer.Slow = await Slowed(here.clock, TimeSpan.FromSeconds(10));
        var release = here.Reader.Listing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var page = new Watching(here);
        Check.Require((await page.Early("the held report")).RetryAtUtc == null, "The wait of the request was told with the held report");
        release.SetResult();
        Check.Require((await page.Next("the first list")).RetryAtUtc == null, "The wait of the request was told with the list");
        await HostWaits.Comes("the wait of the request", HostWaits.Until("the wait of the request", () => here.clock.AdvanceToNextTimer()), page.Call);
        await here.Listening(1, page.Call);
        Check.Require(page.NothingEarly && page.Quiet, "The wait of the request was told");
    }

    private static async Task<Watching> RefusedPoll(Here here, System.Net.HttpStatusCode status)
    {
        await SentReport(here);
        here.Reader.Before = name =>
        {
            if (name == nameof(IRemoteBrowser.Poll) && here.Listens == 1)
                throw new RefusedReadException("refused", null, status, new(Outcome.Transient, null, null, here.Cloud.RetryAfter));
        };
        return new Watching(here, ask: false);
    }

    private static async Task RefusedPoll()
    {
        await using var here = await new Here().Start();
        await using var page = await RefusedPoll(here, System.Net.HttpStatusCode.ServiceUnavailable);
        var first = await page.Next("the held rows");
        Check.Require(first.RetryAtUtc == null && first.Device.Problem != TextKey.OutcomeBusy, "503 was a throttle");
        await HostWaits.Until("the retry delay", here.clock.AdvanceToNextTimer);
        await here.Listening(2, page.Call);
        Check.Require(page.Quiet, "A transient poll refusal announced a rate limit");
    }

    private static async Task QuietChangeEnds()
    {
        foreach (bool refused in new[] { false, true })
        {
            await using var here = await new Here().Start();
            var far = new There(here, Far, Moved, FirstRun);
            await far.Name("Desk", (Moved, "Pair"));
            await here.Bring(Day);
            here.Writer.Down = refused;
            var list = here.Reader.Listing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var page = new Watching(here, ask: refused);
            await page.Early("the held name");
            list.SetResult();
            var first = await page.Next("the empty period");
            Check.Require(first.Latest == null && first.Device.Problem == (refused ? TextKey.RequestFailed : null), "Wrong initial state");
            await here.Listening(1, page.Call);
            int asked = here.Asked;
            here.Writer.Down = false;
            here.Cloud.User.Create(PathNames.Child(DevicePaths.Folder(Far), "notes.txt"), [1]);
            await here.Listening(2, page.Call);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            here.Reader.Content = (_, content) => After(release.Task, content);
            far.Write(File_(1, "one.txt"));
            await far.Send();
            try
            {
                await page.Early("reading the chosen device");
                Check.Require(page.NothingEarly && page.Quiet && here.Asked == asked, "An unrelated change interrupted the empty page or Retry");
            }
            finally { release.TrySetResult(); }
            var end = await page.Next("the changed history");
            Check.Require(end.Latest == At(1) && page.NothingEarly && page.Quiet, "A quiet change was announced or the new piece was not told once");
        }
    }

    // A pause that Dropbox asks for behind the shown rows is told from its start to its end, beside what is here.
    private static async Task PausedWords()
    {
        await using var here = await new Here().Start();
        await using var page = await RefusedPoll(here, System.Net.HttpStatusCode.TooManyRequests);
        var pause = await page.Waiting("the start of the pause");
        Reports(pause, "Desk", Reported, At(3), "The report beside the pause");
        Check.Require(pause is { Reading: not true, Device.Problem: null } && pause.Latest == At(1) && pause.RetryAtUtc == null, "A refused poll invented a deadline");
        await HostWaits.Comes("the pause", HostWaits.Until("pause", () => page.Call.IsCompleted || here.clock.AdvanceToNextTimer()), page.Call);
        Check.Require(await page.Next("the end of the pause") is { Reading: false, RetryAtUtc: null }, "The end of the pause was not told");
        await here.Listening(2, page.Call);
        Check.Require(page.Quiet, "The pause told more than itself");
    }

    // A later version that does not arrive whole gives neither its time nor its rows to the one that is here.
    private static async Task ReportTime()
    {
        await using var here = await new Here().Start();
        var far = await SentReport(here);
        await here.Bring(Day);
        await far.Put(DevicePaths.Record(Far), Record("Study", []).Write(), At(9));
        here.Reader.Before = call => { if (call == nameof(IRemoteReader.DownloadAsync)) throw new ItemFailedException("record", TextKey.DownloadIncomplete, null); };
        var half = await here.Bring(Day);
        Partly(half.Result, TextKey.DeviceHistoryIncomplete, "A record that came by half");
        Reports(half.Told.Single(), "Desk", Reported, At(3), "The version that is here");
        here.Reader.Before = null;
        Reports((await here.Bring(Day)).Told.Single(), "Study", [], At(9), "The later version");
        here.Reader.Down = true;
        Reports((await here.Bring(Day)).Told.Single(), "Study", [], At(9), "Without a connection");
    }

    private static async Task DamagedReport()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        var hour = 3;
        foreach (var (what, bad) in new (string, DevicePair[])[] {
            ("a wrong count", [Reported[0] with { Total = 1 }, Reported[1]]), ("an unknown pair", [Reported[0], Reported[1] with { Id = "unknown" }]), ("one pair twice", [Reported[0], Reported[1] with { Id = Reported[0].Id }]) })
        {
            await far.Put(DevicePaths.Record(Far), Record("Desk", Reported).Write(), At(hour++));
            Reports((await here.Bring(Day)).Told.Single(), "Desk", Reported, At(hour - 1), "A good report before " + what);
            await far.Put(DevicePaths.Record(Far), Record("Study", bad).Write(), At(hour++));
            var (result, told) = await here.Bring(Day);
            Reports(told.Single(), "Study", null, null, "A report with " + what);
            Check.Require(result.IsOk() && told.Single().Device.Pairs.Count == 2 && Files(await here.Page(Day, Day.AddDays(1))) is ["one.txt"], "The names or the history went with a report with " + what);
        }
    }

    // As HarmonyOS writes it: these letters take two bytes there and six in a message.
    private static readonly JsonSerializerOptions Plain = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>What the follow tells of a device with this report, each message checked as the pipe checks it.</summary>
    private static async Task<DeviceActivity> Framed(Here here, DevicePair[] report)
    {
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        var record = JsonSerializer.SerializeToUtf8Bytes(Record("Desk", report), Plain);
        Check.Require(record.Length <= PipeFrame.MaximumPayload && ApiWire.Frame(PipeFrame.Output, report).Length > PipeFrame.MaximumPayload, "The sample proves nothing");
        await far.Put(DevicePaths.Record(Far), record, At(3));
        List<DeviceActivity> told = [];
        var info = ApiExchange.Required<HostInfo>(await here.Api.Call("host.get", new Empty()));
        var result = await here.Api.Call(ApiWire.CallFrame("device.follow", new DeviceFollow(here.Account, Far, Day, false, Once: true), info.Instance), default, row =>
        {
            PipeFrame.Validate(ApiWire.Frame(PipeFrame.Output, row));
            if (IsAnswer((DeviceActivity)row!)) told.Add((DeviceActivity)row!);
            return Task.CompletedTask;
        });
        Check.Require(result.IsOk() && told is [{ Latest: { } latest, Device: { Name: "Desk", Problem: null, Pairs.Count: 2 } }] && latest == At(1), $"The names or the history did not arrive: {result.Status} {result.Reason}");
        return told.Single();
    }

    private static async Task LongReport()
    {
        await using var here = await new Here().Start();
        DeviceNotice[] Notices(string start) => [.. Enumerable.Range(0, 200).Select(number => new DeviceNotice(start + number + new string('\u00e9', 1000), "FailLocalNoSpace"))];
        DevicePair[] report = [Reported[0] with { Preview = Notices("a"), Total = 5000 }, Reported[1] with { Preview = Notices("b"), Total = 200 }];
        var told = await Framed(here, report);
        Check.Require(told.ChangedAt == At(3) && told.Report is { Count: 2 } fitting && fitting[0].Total == 5000 && fitting[1] is { Total: 200, Preview.Count: 0 } &&
            fitting[0].Preview is { Count: > 0 and < 200 } rows && rows.SequenceEqual(report[0].Preview.Take(rows.Count)), "The notices do not go from the end, or a total changed");
        var one = told with { Report = [told.Report![0] with { Preview = [.. report[0].Preview.Take(told.Report[0].Preview.Count + 1)] }, told.Report[1]] };
        Check.Require(ApiWire.Frame(PipeFrame.Output, one).Length - 1 > PipeFrame.MaximumPayload, "One more notice had room");
    }

    private static async Task LongLabels()
    {
        await using var here = await new Here().Start();
        var told = await Framed(here, [Reported[0] with { Local = new string('\u00e9', 200_000) }, Reported[1]]);
        Check.Require(told is { Report: null, ChangedAt: null }, "Pairs without room did not take the report with them");
    }

    private static Task<ApiResult> Logs(Here here, string pair, DateTimeOffset? since = null, string? after = null) => here.Api.Call("run.list", new RunList(pair, after, since, here.Account, Far));
    private static Task<ApiResult> Lines(Here here, string pair, string log, long after = 0, long? end = null) => here.Api.Call("run.lines", new RunLines(pair, log, after, true, end, Account: here.Account, Device: Far));
    private static RunInfo[] LogsOf(ApiResult result) => [.. (ApiExchange.Optional<Page<RunInfo>>(result) ?? throw new InvalidDataException($"No logs: {result.Status} {result.ShownReason()}")).Items];
    private static LinePage LinesOf(ApiResult result) => ApiExchange.Optional<LinePage>(result) ?? throw new InvalidDataException($"No lines: {result.Status} {result.ShownReason()}");
    private static string[] Paths(ApiResult result) => [.. LinesOf(result).Items.Where(line => line.Event.Path.Length != 0).Select(line => line.Event.Path)];
    private static void Unavailable(ApiResult result, string what) => Check.Require(result is { Status: ApiResult.Missing, Value: null }, $"{what}: {result.Status}");

    // The pair runs here too, and writes to a log of the same ID.
    private static async Task SameIds()
    {
        await using var here = await new Here().Start();
        var pair = (await here.F.Add("Pair")).Id;
        var run = here.F.Host.CurrentLog(pair)!.Id;
        Unavailable(await Lines(here, pair, run), "A log that is only here was read as one of the other device");
        Nothing(await here.Page(Day, Day.AddDays(1), pair: pair), TextKey.DeviceHistoryOffline, "The page before anything came");
        Check.Require(await Logs(here, pair) is { Status: ApiResult.Partial, Refusal: TextKey.DeviceHistoryOffline } none && LogsOf(none).Length == 0, "The logs of this device were listed for the other one");
        var far = new There(here, Far, pair, run);
        await far.Name("Desk", (pair, "Far"));
        var names = Enumerable.Range(0, 60).Select(number => $"far {number}.txt").ToArray();
        far.Write([Starts(1), .. names.Select((name, number) => File_(2 + number / 60.0, name))]);
        await far.Send();
        Check.Require(here.F.Host.CurrentLog(pair) is { Snapshot: { Available: true } live } && live.Position < new FileInfo(far.Log).Length, "The log here is not the shorter one, so the check proves nothing");
        await here.Bring(Day);
        var list = await Logs(here, pair);
        Check.Require(list.IsOk() && LogsOf(list) is [{ Current: false } only] && only.Log == run, "The other device's log is not listed, or as one that is written here");
        var lines = await Lines(here, pair, run);
        Check.Require(lines.IsOk() && LinesOf(lines) is { Next: null, Items: [{ Open: false }, ..] }, "The other device's run counts as one that runs here: " + lines.Status);
        Same(Paths(lines), names, "The lines of the other device");
        Same(Files(await here.Page(Day, Day.AddDays(1), pair: pair)).Reverse(), names, "The page of the other device");
        var own = await here.Api.Call("run.lines", new RunLines(pair, run, ShowFiles: true));
        Check.Require(own.IsOk() && !Paths(own).Any(names.Contains), "This device's own log was not read as before");
    }

    private static async Task LogScope()
    {
        await using var here = await new Here().Start();
        await Days(here);
        await here.Bring(Day);
        foreach (var (account, device) in new (string?, string?)[] { (here.Account, null), (null, Far), ("", Far), (here.Account, "../state") })
            foreach (var result in new[] { await here.Api.Call("run.list", new RunList(Moved, Account: account, Device: device)), await here.Api.Call("run.lines", new RunLines(Moved, Second, Account: account, Device: device)) })
                Check.Require(result is { Status: ApiResult.Invalid, Value: null }, $"Account '{account}' with device '{device}' was answered: {result.Status}");
        Unavailable(await here.Api.Call("run.lines", new RunLines(Moved, "f00d0000000000000000000000000004", Account: here.Accounts[1], Device: Far)), "The log of the device under another account");
        Unavailable(await Lines(here, Moved, FirstRun), "The log of one pair under another");
        Check.Require(await Logs(here, "unknown", At(0)) is var unknown && unknown.IsOk() && LogsOf(unknown).Length == 0, "A pair that the device does not have has logs");
    }

    private static async Task LogsOfAPeriod()
    {
        await using var here = await new Here().Start();
        await Days(here);
        var third = new There(here, Far, Moved, FirstRun);
        third.Write(File_(30, "third.txt"));
        await third.Send();
        await here.Bring(Day.AddDays(-2));
        var all = await Logs(here, Moved);
        Check.Require(all.IsOk() && LogsOf(all).Select(log => log.Log).SequenceEqual([FirstRun, "f00d0000000000000000000000000004"]), "The logs are not listed by their newest line");
        var late = await Logs(here, Moved, At(24));
        Check.Require(late.IsOk() && LogsOf(late) is [{ Log: FirstRun, PreviousUtc: null }], "A log that ended before the period was listed");
        Check.Require(LogsOf(await Logs(here, Moved, At(8))).Length == 2, "A log that ends as the period begins was left out");
    }

    // A bookmark from before the lines moved reads nothing, neither the moved lines nor those of this device.
    private static async Task MovedLines()
    {
        const string pair = "farpair123456789";
        await using var here = await new Here().Start();
        await Days(here);
        var held = (await here.Bring(Day.AddDays(1))).Told.Single();
        var narrow = await Logs(here, pair, At(24));
        Check.Require(narrow.IsOk() && LogsOf(narrow) is [{ Log: FirstRun }], "The narrow period is not whole");
        Partly(await Logs(here, pair), TextKey.DeviceHistoryIncomplete, "Logs of days that were not brought");
        var whole = LinesOf(await Lines(here, pair, FirstRun));
        var first = whole.Items[0].RecordEnd!.Value;
        Check.Require(LinesOf(await Lines(here, pair, FirstRun, end: first)).Items.Count == 1, "The first page is not one line");
        Same(Paths(await Lines(here, pair, FirstRun, first, whole.Position)), Paths(await Lines(here, pair, FirstRun)).Skip(1), "The second page");
        var widened = (await here.Bring(Day.AddDays(-2))).Told.Single();
        Check.Require(widened.History > held.History && widened.Latest == held.Latest, "Earlier history did not advance independently of the newest line");
        Unavailable(await Lines(here, pair, FirstRun, first, whole.Position), "The second page after the period was widened");
        var log = LogsOf(await Logs(here, pair)).Single().Log;
        Check.Require(log != FirstRun, "The log kept its ID though its lines moved");
        Same(Paths(await Lines(here, pair, log)), ["first.txt", "before midnight.txt", "at midnight.txt", "night.txt", "last of the day.txt", "next day.txt", "after the run.txt"], "The widened log");
    }

    private static async Task DroppedLogs()
    {
        await using var here = await new Here().Start();
        await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"), File_(2, "two.txt"));
        await here.Bring(Day);
        var first = LinesOf(await Lines(here, Moved, FirstRun)).Items[0].RecordEnd!.Value;
        Same(Paths(await Lines(here, Moved, FirstRun, first)), ["two.txt"], "The second page");
        Check.Require((await here.Api.Call("account.disconnect", new AccountId(here.Account))).IsOk(), "The account was not disconnected");
        Unavailable(await Lines(here, Moved, FirstRun, first), "The second page after the disconnect");
        here.Connect(here.Account);
        Unavailable(await Lines(here, Moved, FirstRun, first), "The second page once it is connected again");
        Check.Require(await Logs(here, Moved) is { Status: ApiResult.Partial, Refusal: TextKey.DeviceHistoryOffline } none && LogsOf(none).Length == 0, "The logs stayed after the disconnect");
    }

    // What came is read, and the list of logs says that it is not all.
    private static async Task HalfALog()
    {
        await using var here = await new Here().Start();
        var far = await Long(here);
        await far.Send(number => number != 1);
        await here.Bring(Day.AddDays(-2));
        var list = await Logs(here, Moved, At(-48));
        Partly(list, TextKey.DeviceHistoryIncomplete, "The logs with a piece missing");
        var half = Paths(await Lines(here, Moved, LogsOf(list).Single().Log));
        Check.Require(half.Length is > 0 and < 20, $"With a piece missing {half.Length} files were read");
        await far.Send(number => number == 1);
        await here.Bring(Day.AddDays(-2));
        list = await Logs(here, Moved, At(-48));
        Check.Require(list.IsOk(), "The piece came and the logs are still not whole");
        Same(Paths(await Lines(here, Moved, LogsOf(list).Single().Log)), Enumerable.Range(0, 20).Select(number => $"{number}.txt"), "The whole log");
    }

    // A piece that one pair lacks says nothing about the logs of another; a list of the device that is not whole does.
    private static async Task OtherPairsGap()
    {
        const string pair = "farpair123456789";
        await using var here = await new Here().Start();
        await (await Long(here)).Send(number => number != 1);
        var whole = new There(here, Far, pair, FirstRun);
        whole.Write(File_(1, "one.txt"));
        await whole.Send();
        var since = Day.AddDays(-2);
        Partly((await here.Bring(since)).Result, TextKey.DeviceHistoryIncomplete, "The device with a piece missing");
        Partly(await Logs(here, Moved, At(-48)), TextKey.DeviceHistoryIncomplete, "The pair with a piece missing");
        var list = await Logs(here, pair, At(-48));
        Check.Require(list.IsOk() && LogsOf(list) is [{ Log: FirstRun }], $"The whole pair: {list.Status} {list.Refusal}");
        Same(Paths(await Lines(here, pair, FirstRun)), ["one.txt"], "The log of the whole pair");
        Partly(await here.Page(since, Day.AddDays(1), pair: pair), TextKey.DeviceHistoryIncomplete, "The page of the whole pair");
        here.Reader.Down = true;
        await here.Bring(since);
        list = await Logs(here, pair, At(-48));
        Partly(list, TextKey.DeviceHistoryOffline, "The whole pair without a connection");
        Check.Require(LogsOf(list).Length == 1, "The log went with the connection");
    }

    // A log that could not be written is not found by any ID until it came again, and then only by its new one.
    private static async Task RefusedLog()
    {
        await using var here = await new Here().Start();
        await Refused(here);
        Unavailable(await Lines(here, Moved, FirstRun), "The log that could not be written");
        Check.Require((await here.Bring(Day.AddDays(-2))).Result.IsOk(), "The log did not come again");
        Unavailable(await Lines(here, Moved, FirstRun), "The old ID of the log that came again");
        var log = LogsOf(await Logs(here, Moved)).Single().Log;
        Same(Paths(await Lines(here, Moved, log)), Enumerable.Range(0, 20).Select(number => $"{number}.txt"), "The log that came again");
    }

    private static async Task NewerLogs()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", File_(1, "one.txt"));
        await here.Bring(Day);
        await far.Put(DevicePaths.Record(Far), """{"format":2,"id":"x","name":"Desk","pairs":7}"""u8.ToArray(), At(3));
        await here.Bring(Day);
        foreach (var result in new[] { await Logs(here, Moved), await Lines(here, Moved, FirstRun) })
            Check.Require(result is { Status: ApiResult.Refused, Refusal: TextKey.DeviceFormatNewer, Value: null }, "The logs of a later format were read: " + result.Status);
    }

    // The wait knows only this device's logs, so it ends at once for a log of another one, and its follower does not ask again.
    private static async Task LogWait()
    {
        await using var here = await new Here().Start();
        var pair = (await here.F.Add("Pair")).Id;
        await new There(here, Far, pair, FirstRun).Name("Desk", (Moved, "Far"), (pair, "Far too"));
        foreach (var shared in new[] { Moved, pair }) // The second runs here too, with another log.
        {
            var far = new There(here, Far, shared, FirstRun);
            far.Write(File_(1, "one.txt"));
            await far.Send();
            await here.Bring(Day);
            var log = LogsOf(await Logs(here, shared)).Single();
            Check.Require(!log.Current && LinesOf(await Lines(here, shared, log.Log)).Items.Count == 1, "The log is not there to be read, or counts as one that still grows");
            int waits = 0;
            List<string> refused = [];
            var follow = ActivityClient.FollowLog(shared, log.Log, async (watch, ct) =>
            {
                waits++;
                return ApiExchange.Required<Wake>(await here.Api.Call("host.watch", watch, ct));
            }, () => 5, (_, _) => throw new InvalidDataException("The wait gave a place in the log"), refused.Add, default);
            await HostWaits.Comes("the end of the wait", follow);
            // The first answer takes the place away; the second, without a place, is the last.
            Check.Require(refused is [ApiResult.Missing] && waits == 2, $"The wait was asked {waits} times and refused with {string.Join(", ", refused)}");
        }
    }

    private static async Task CommandLine()
    {
        await using var here = await new Here().Start();
        var far = await Sent(here, FirstRun, "Pair B", (new DateTimeOffset(DateTime.Today), LogLine.Effect(nameof(Op.Download), "today.txt", "", nameof(Outcome.Done), 5)));
        async Task<(int Exit, string Output, string Error)> Command(params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            return (await FixtureCommand.Run(args, here.Api, output, error, default), output.ToString(), error.ToString());
        }
        var list = await Command("devices", "list", "--account", here.Account);
        Check.Require(list.Exit == 0 && JsonSerializer.Deserialize<DeviceInfo[]>(list.Output, ApiExchange.Reply) is [{ Id: Far, Name: "Desk" }], $"devices list gave {list}");
        var read = await Command("activity", "--account", here.Account, "--device", Far, "--search", "TODAY");
        Check.Require(read.Exit == 0 && JsonSerializer.Deserialize<ActivityPage>(read.Output, ApiExchange.Reply) is { Rows: [{ PairName: "Pair B", Line.Event.Path: "today.txt" }] }, $"activity --device gave {read}");
        Check.Require(here.Asked == 1, $"The command made {here.Asked} requests");
        here.Reader.Down = here.Writer.Down = true;
        var offline = await Command("activity", "--account", here.Account, "--device", Far);
        Check.Require(offline.Exit != 0 && offline.Output.Contains("today.txt", StringComparison.Ordinal) && offline.Error.Contains(Text.Get(TextKey.DeviceHistoryOffline), StringComparison.Ordinal), $"Without a connection the command gave {offline}");
    }
}
