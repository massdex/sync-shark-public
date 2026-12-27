using System.Globalization;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Append six-column records and publish the last flushed boundary to repair watchers.</summary>
public sealed class RunLog : ILog, IDisposable
{
    internal ILogFiles Files { get; }
    public string Path { get; }
    private readonly object gate = new();
    private readonly LogFiles stream;
    private Action<RunEvent, long>? watchers;
    private readonly CancellationTokenSource ended = new();
    internal CancellationToken Ended => ended.Token;
    internal void End() { lock (gate) if (!disposed) ended.Cancel(); }
    private readonly Action<bool>? publish;
    private readonly RunTracker tracker;
    private readonly string? first;
    internal string? StopReason { set => tracker.StopReason = value; }
    internal bool IsOpen(RunHistory run)
    {
        lock (gate) return tracker.IsOpen(run);
    }
    internal void StartSession(bool requested)
    {
        lock (gate) tracker.Start(requested);
    }
    internal void FinishSession()
    {
        lock (gate) tracker.Finish();
    }
    internal string Id { get; }
    private RepairSpan? full,last;
    internal (long Position,bool Available,RepairSpan? Full,RepairSpan? Last) Snapshot { get { lock(gate) return (stream.Position,stream.Available,full,last); } }
    private bool disposed;

    /// <summary>Opens the log at the path. An empty one starts with a line that names the account, when one is given.</summary>
    public RunLog(ILogFiles files, string path, int bufferCharacters,string id = "",Action<bool>? publish = null,string? account = null)
    {
        if (account != null) first = LogLine.Of(LogLine.StageKind, LogLine.LogAccount, "", account, LogLine.EndedOutcome);
        Id = id;
        this.publish = publish;
        tracker = new(Line);
        Files = files;
        Path = path;
        stream = new(files, path, bufferCharacters);
    }

    /// <inheritdoc/>
    public Exception? LastFailure { get { lock (gate) return stream.LastFailure; } }
    public void Line(string text)
    {
        lock (gate) {
            if (disposed) return;
            var before = stream.Position;
            var available = stream.Available;
            var (at, recordStart) = stream.Append(text, first);
            var offset = stream.Position;
            // Repair completion is an engine event even if the file never opened or the flush failed.
            if (tracker.Active || watchers != null || publish != null) {
                var item = RunEvent.Parse(text);
                bool marker = item.FullRepair && item.Outcome is LogLine.InProgressOutcome or LogLine.EndedOutcome;
                if (marker && item.Outcome == LogLine.InProgressOutcome) full = before < offset ? new(Id,recordStart,StartTime:at) : null;
                else if (marker) {
                    if (full != null && before < offset) last = full with { End = offset,EndTime = at,Outcome = item.RepairEnd };
                    full = null;
                }
                watchers?.Invoke(item,offset);
                if (marker || before != offset || available != stream.Available) publish?.Invoke(marker);
                tracker.Track(item, at);
            }
        }
    }

    public IDisposable Watch(Action<RunEvent, long> seen, out long start)
    {
        lock (gate) {
            ObjectDisposedException.ThrowIf(disposed, this);
            start = stream.Position;
            watchers += seen;
            return new Subscription(this, seen);
        }
    }

    private sealed class Subscription(RunLog log, Action<RunEvent,long> seen) : IDisposable
    {
        public void Dispose() { lock (log.gate) log.watchers -= seen; }
    }

    public void Dispose()
    {
        lock (gate) {
            if (disposed) return;
            ended.Cancel();
            ended.Dispose();
            disposed = true;
            watchers = null;
            stream.Dispose();
        }
    }
    /// <summary>The exception's type name and, for a full disk, the no-space text, otherwise its HResult and throwing frames.</summary>
    public static string FailureTag(Exception error) => error.GetType().Name + "; " + (error switch
    {
        InsufficientSpaceException => Text.Get(TextKey.FailLocalNoSpace),
        _ => error.HResult.ToString(CultureInfo.InvariantCulture) + Frames(error)
    });

    // The throwing frames up to the first one outside System, as Type.Method names only, so an escaped fault names its thrower without paths or text.
    private static string Frames(Exception error)
    {
        var names = new List<string>();
        foreach (var frame in new System.Diagnostics.StackTrace(error).GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType;
            names.Add(type?.Name + "." + method?.Name);
            if (type?.Namespace?.StartsWith(nameof(System), StringComparison.Ordinal) != true) break;
        }
        return "; " + string.Join(">", names);
    }

}
