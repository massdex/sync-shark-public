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
        public override void WriteLine(string? value) { Write(value![..^1]); Flush(); throw new IOException(); }
    }
    private sealed class BrokenWriter : StringWriter { public override void Flush() => throw new IOException(); }
    private sealed class BrokenFiles(Func<string, int, TextWriter> open) : ILogFiles
    {
        public TextWriter Open(string path, int buffer) => open(path, buffer);
        public async IAsyncEnumerable<(string? Text, bool WellFormed)> ReadAsync(string path, long from, long end, int buffer,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
            await Task.Yield(); ct.ThrowIfCancellationRequested(); if (from < end) throw new IOException(); yield break;
        }
        public string? Resolve(string folder, string pair, string run) => throw new NotSupportedException();
        public void Prune(string folder, TimeSpan age, DateTimeOffset at) => throw new NotSupportedException();
    }
    public static async Task Run()
    {
        var settings = SettingsParser.Load();
        var folder = Directory.CreateTempSubdirectory();
        var good = Stage("local=1; remote=1", LogLine.EndedOutcome);
        try {
            using var log = new RunLog(new LogFiles(), Path.Combine(folder.FullName, "run.log"), settings.LogBufferCharacters);
            // The loop ending after the records bounds this check even if the completion marker is missed.
            using (var loopEnd = new CancellationTokenSource())
            using (var capture = new StringWriter()) {
                var code = await new LiveOutput().FollowAsync(log, () => {
                    log.Line(Stage("start", LogLine.InProgressOutcome));
                    log.Line(LogLine.Of(nameof(RunEventKind.Failed), nameof(TextKey.StageLocalWalk), "", "", nameof(Outcome.Transient)));
                    log.Line(Stage("wrong-range", LogLine.EndedOutcome, "child"));
                    log.Line(good); log.Line(good);
                    loopEnd.Cancel();
                }, false, e => capture.WriteLineAsync(e.ToString()), settings, loopEnd.Token, default);
                Check.Require(code == RunEvent.Parse(good) && !capture.ToString().Contains("local=1; remote=1"),
                    "only the first matching full repair end may release the waiter");
            }
            foreach (bool show in new[] { false, true }) {
                using var writer = new SlowOutput();
                var waiting = new LiveOutput().FollowAsync(log, () => log.Line(Stage("pending")), show, item => writer.WriteLineAsync((item is {} e ? LogText.Format(e) : "").AsMemory()),
                    settings, default, default);
                if (await Task.WhenAny(writer.Entered.Task, waiting) == waiting)
                    throw new InvalidDataException($"live output ended before its first stage: {await waiting}");
                log.Line(LogLine.Of(nameof(RunEventKind.Effect), "operation", "visible-file", "", nameof(Side.Local)));
                log.Line(good); log.Line(Stage("after-terminal"));
                Check.Require(!waiting.IsCompleted, "slow reader did not pace command output");
                writer.Continue.SetResult();
                Check.Require(await waiting == RunEvent.Parse(good), "completed repair failed");
                var text = writer.ToString();
                Check.Require(text.Contains("pending") && text.Contains("visible-file") == show && !text.Contains("local=1; remote=1") && !text.Contains("after-terminal"), "wrong live prefix or duplicated completion");
            }
            foreach (bool canWrite in new[] { false, true }) {
                using var broken = new RunLog(new BrokenFiles((_, _) => canWrite ? new StringWriter() : new BrokenWriter()), "unused", settings.LogBufferCharacters);
                using var writer = new StringWriter();
                var waiting = new LiveOutput().FollowAsync(broken, () => { }, false, e => writer.WriteLineAsync(e.ToString()), settings, default, default);
                broken.Line(good); broken.Line(Stage("range", path: "child")); broken.Line(Stage("range", LogLine.EndedOutcome, "child"));
                Check.Require(!waiting.IsCompleted, "previous or range repair released the waiter");
                broken.Line(Stage("started")); broken.Line(Stage("local=1; remote=0", LogLine.EndedOutcome));
                Check.Require(await waiting == RunEvent.Parse(Stage("local=1; remote=0", LogLine.EndedOutcome)), "log failure hid partial repair completion");
            }
            var path = Path.Combine(folder.FullName, "resume.log");
            var opens = 0;
            var offsets = new List<long>();
            long start;
            using (var resumed = new RunLog(new BrokenFiles((name, buffer) => ++opens switch {
                1 => new TornWriter(name), 2 => throw new IOException(), _ => new LogFiles().Open(name, buffer)
            }), path, settings.LogBufferCharacters)) {
                using var watch = resumed.Watch((_, end) => offsets.Add(end), out start);
                resumed.Line(Stage("torn")); resumed.Line(Stage("unavailable")); resumed.Line(good);
            }
            var rows = await File.ReadAllLinesAsync(path);
            Check.Require(rows.Length == 2 && !RunEvent.TryParseStored(rows[0], out _, out _) &&
                RunEvent.TryParseStored(rows[1], out _, out var last) && last == RunEvent.Parse(good) &&
                offsets.SequenceEqual(new[] { start, start, new FileInfo(path).Length }),
                "recovery must publish only flushed bytes and leave a torn event unreadable");
            using var loop = new CancellationTokenSource();
            var stopped = new LiveOutput().FollowAsync(log, loop.Cancel, false, _ => Task.CompletedTask, settings, loop.Token, default);
            Check.Require(await stopped == null, "loop termination did not end the repair wait");
            using var client = new CancellationTokenSource();
            var departed = new LiveOutput().FollowAsync(log, client.Cancel, false, _ => Task.CompletedTask, settings, default, client.Token);
            try { await departed; throw new InvalidDataException("departed client remained attached"); }
            catch (OperationCanceledException) when (client.IsCancellationRequested) { }
        } finally { folder.Delete(true); }
    }
}
