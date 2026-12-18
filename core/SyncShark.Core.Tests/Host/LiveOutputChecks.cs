using SyncShark.Cli.Shared;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class LiveOutputChecks
{
    private static string Stage(string detail, string outcome = LogLine.InProgressOutcome, string path = "") =>
        LogLine.Of(nameof(RunEventKind.Stage), nameof(TextKey.StageRepair), path, detail, outcome);
    private sealed class SlowOutput : StringWriter
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int pending;
        public override async Task WriteLineAsync(ReadOnlyMemory<char> value, CancellationToken ct = default) {
            Check.Require(Interlocked.Increment(ref pending) == 1, "more than one live write in flight");
            try { Entered.TrySetResult(); await Continue.Task.WaitAsync(ct); WriteLine(value.ToString()); }
            finally { Interlocked.Decrement(ref pending); }
        }
    }
    private sealed class TornWriter(string path) : StreamWriter(path, append: true)
    {
        public override void WriteLine(string? value) { if (RunEvent.TryParseStored(value,out _,out var item) && item.FullRepair) { base.WriteLine(value); return; }
            Write(value); Flush(); BaseStream.WriteByte(System.Text.Encoding.UTF8.GetBytes("é")[0]); throw new IOException(); }
    }
    private sealed class BrokenWriter : StringWriter { public override void Flush() => throw new IOException(); }
    private sealed class BrokenFiles(Func<string, int, TextWriter> open) : ILogFiles
    {
        public TextWriter Open(string path, int buffer) => open(path, buffer);
        public async IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long from, long end, int buffer,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
            await Task.Yield(); ct.ThrowIfCancellationRequested(); if (from < end) throw new IOException(); yield break;
        }
        public long Length(string path) => throw new NotSupportedException();
        public string? Resolve(string folder, string pair, string run) => throw new NotSupportedException();
    }
    public static async Task Run()
    {
        var settings = SettingsParser.Load();
        var folder = Directory.CreateTempSubdirectory();
        var good = Stage("local=1; remote=1", LogLine.EndedOutcome);
        try {
            using var log = new RunLog(new LogFiles(), Path.Combine(folder.FullName, "run.log"), settings.LogBufferCharacters);
            // A requested Repair must reply while the pair loop is still running.
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var save = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pulses = 0;
            var refused = new LiveOutput().FollowAsync(log, () => save.Task, false, _ => { pulses++; return Task.CompletedTask; }, settings, default, deadline.Token);
            log.Line(Stage(LogLine.Requested)); log.Line(good);
            Check.Require(!refused.IsCompleted && pulses == 0, "Progress or completion escaped before acceptance");
            save.SetException(new IOException("not saved"));
            try { await refused; throw new InvalidDataException("A failed save acknowledged a scan"); }
            catch (IOException e) when (e.Message == "not saved") { }
            log.Line(Stage(LogLine.Requested));
            Check.Require(pulses == 0, "Failed acceptance left a subscriber sending progress");
            using (var capture = new StringWriter()) {
                var code = await new LiveOutput().FollowAsync(log, () => {
                    log.Line(Stage(LogLine.Automatic)); log.Line(Stage("local=1; remote=skipped", LogLine.EndedOutcome));
                    log.Line(Stage(LogLine.Requested));
                    log.Line(LogLine.Of(nameof(RunEventKind.Issue),nameof(Op.Upload),"held-item","","Waiting"));
                    log.Line(LogLine.Of(nameof(RunEventKind.Failed), nameof(TextKey.StageLocalWalk), "", "", nameof(Outcome.Transient)));
                    log.Line(Stage("wrong-range", LogLine.EndedOutcome, "child"));
                    log.Line(good); log.Line(good); return Task.CompletedTask;
                }, false, e => capture.WriteLineAsync(e.ToString()), settings, default, deadline.Token);
                Check.Require(code == RunEvent.Parse(good) && !capture.ToString().Contains("held-item") && !capture.ToString().Contains("local=1; remote=1"),
                    "only the first matching full repair end may release the waiter");
            }
            var retry = LogLine.Of(nameof(RunEventKind.Wait), nameof(SyncShark.Core.Loop.PairLoop), "root", "session failed", nameof(Outcome.Transient));
            var failed = await new LiveOutput().FollowAsync(log, () => {
                log.Line(LogLine.Of(nameof(RunEventKind.Wait), nameof(SyncShark.Core.Loop.Repair), "child", "range failed", nameof(Outcome.Transient)));
                log.Line(retry); return Task.CompletedTask;
            }, false, _ => Task.CompletedTask, settings, default, deadline.Token);
            Check.Require(failed == RunEvent.Parse(retry) && !failed.Value.SuccessfulRepairEnd,
                "A session failure before the requested scan must answer the command while the loop retries");
            foreach (bool show in new[] { false, true }) {
                using var writer = new SlowOutput();
                var waiting = new LiveOutput().FollowAsync(log, () => {
                    log.Line(Stage(LogLine.Requested));
                    log.Line(LogLine.Of(nameof(RunEventKind.Effect), "operation", "visible-file", "", nameof(Side.Local)));
                    log.Line(good); log.Line(Stage("after-terminal")); return Task.CompletedTask;
                }, show, item => {
                    if (!writer.Entered.Task.IsCompleted)
                        Check.Require(item == RunEvent.Parse(Stage(LogLine.Requested)), "first output was not the requested stage");
                    return writer.WriteLineAsync(LogText.Format(item!.Value).AsMemory());
                }, settings, default, deadline.Token);
                try {
                    if (await Task.WhenAny(writer.Entered.Task, waiting).WaitAsync(deadline.Token) == waiting)
                        throw new InvalidDataException($"live output ended before its first stage: {await waiting}");
                    Check.Require(!waiting.IsCompleted, "slow reader did not pace command output");
                } finally { writer.Continue.TrySetResult(); }
                Check.Require(await waiting == RunEvent.Parse(good), "completed repair failed");
                var text = writer.ToString();
                Check.Require(text.Contains(LogLine.Requested) && text.Contains("visible-file") == show && !text.Contains("local=1; remote=1") && !text.Contains("after-terminal"), "wrong live prefix or duplicated completion");
            }
            foreach (bool canWrite in new[] { false, true }) {
                using var broken = new RunLog(new BrokenFiles((_, _) => canWrite ? new StringWriter() : new BrokenWriter()), "unused", settings.LogBufferCharacters);
                using var writer = new StringWriter();
                var waiting = new LiveOutput().FollowAsync(broken, () => Task.CompletedTask, false, e => writer.WriteLineAsync(e.ToString()), settings, default, deadline.Token);
                broken.Line(good); broken.Line(Stage("range", path: "child")); broken.Line(Stage("range", LogLine.EndedOutcome, "child"));
                Check.Require(!waiting.IsCompleted, "previous or range repair released the waiter");
                broken.Line(Stage(LogLine.Requested)); broken.Line(Stage("local=1; remote=0", LogLine.EndedOutcome));
                Check.Require(await waiting == RunEvent.Parse(Stage("local=1; remote=0", LogLine.EndedOutcome)), "log failure hid partial repair completion");
            }
            using (var broken = new RunLog(new BrokenFiles((_,_)=>new BrokenWriter()),"unused",settings.LogBufferCharacters)) {
                var cancelled = new LiveOutput().FollowAsync(broken,()=>Task.CompletedTask,false,_=>Task.CompletedTask,settings,default,deadline.Token);
                broken.Line(Stage(LogLine.Requested)); broken.Line(Stage(LogLine.Stopped,LogLine.EndedOutcome));
                Check.Require(await cancelled is { Detail: LogLine.Stopped, SuccessfulRepairEnd: false }, "Cancel lost the terminal event without a writable log");
            }
            var id = ResourceNames.NewId();
            var path = new LogFiles().Resolve(folder.FullName,"pair",id)!;
            var opens = 0;
            var offsets = new List<long>();
            long start;
            using (var resumed = new RunLog(new BrokenFiles((name, buffer) => ++opens switch {
                1 => new TornWriter(name), 2 => throw new IOException(), _ => new LogFiles().Open(name, buffer)
            }), path, settings.LogBufferCharacters)) {
                using var watch = resumed.Watch((_, end) => offsets.Add(end), out start);
                resumed.Line(Stage("started")); resumed.Line(Stage("torn",path:"child")); resumed.Line(Stage("unavailable",path:"child")); resumed.Line(good);
            }
            var rows = await File.ReadAllLinesAsync(path);
            Check.Require(RunEvent.TryParseStored(rows[^1], out var endTime, out var last) && last == RunEvent.Parse(good) &&
                rows.Length == 3 && !RunEvent.TryParseStored(rows[1], out _, out _) &&
                offsets[0] > start && offsets.SequenceEqual(new[] { offsets[0], offsets[0], offsets[0], new FileInfo(path).Length }),
                "recovery must publish only flushed bytes and leave a torn event unreadable");
            var host = new SyncShark.Host.Host(_ => throw new InvalidOperationException());
            host.Attach(null,null,"",folder.FullName,()=>{});
            var page = await host.RunReader.Lines(new("pair",id),default);
            Check.Require(page is { Status: "ok", Value: SyncShark.Cli.Shared.Api.LinePage { Items: [var first,var row], Next: null } lines } && first.Event == RunEvent.Parse(Stage("started")) && row.Event == RunEvent.Parse(good) && lines.Position == offsets[^1], "Tear hid the following event or stalled the cursor");
            var history = await host.RunReader.History("pair",default);
            Check.Require(history.Complete && history.Latest == null && history.Success == endTime, "A tear must retain the successful end without guessing its start");
            using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None))
                Check.Require(await host.RunReader.History("pair",default) == history, "A cached Repair reread the locked log");
            using var loop = new CancellationTokenSource();
            var stopped = new LiveOutput().FollowAsync(log, () => { loop.Cancel(); return Task.CompletedTask; }, false, _ => Task.CompletedTask, settings, loop.Token, deadline.Token);
            Check.Require(await stopped == null, "loop termination did not end the repair wait");
            using var client = new CancellationTokenSource();
            var departed = new LiveOutput().FollowAsync(log, () => { client.Cancel(); return Task.CompletedTask; }, false, _ => Task.CompletedTask, settings, default, client.Token);
            try { await departed; throw new InvalidDataException("departed client remained attached"); }
            catch (OperationCanceledException) when (client.IsCancellationRequested) { }
        } finally { folder.Delete(true); }
    }
}
