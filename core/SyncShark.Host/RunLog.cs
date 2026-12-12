using System.Globalization;
using System.Text;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Append six-column records and publish the last flushed boundary to repair watchers.</summary>
public sealed partial class RunLog : ILog, IDisposable
{
    internal ILogFiles Files { get; }
    public string Path { get; }
    private readonly object gate = new();
    private readonly int bufferCharacters;
    private TextWriter? writer;
    private Action<RunEvent, long>? watchers;
    private readonly CancellationTokenSource ended = new();
    internal CancellationToken Ended => ended.Token;
    internal void End() { lock (gate) if (!disposed) ended.Cancel(); }
    private readonly Action<bool>? publish;
    internal string Id { get; }
    private RepairSpan? full,last;
    internal (long Position,bool Available,RepairSpan? Full,RepairSpan? Last) Snapshot { get { lock(gate) return (offset,writer != null,full,last); } }
    private long offset;
    private bool partial, disposed;

    public RunLog(ILogFiles files, string path, int bufferCharacters,string id = "",Action<bool>? publish = null)
    {
        Id = id; this.publish = publish;
        Files = files; Path = path; this.bufferCharacters = bufferCharacters;
        try {
            writer = files.Open(path, bufferCharacters);
            if (writer is StreamWriter stream) offset = stream.BaseStream.Position;
        } catch (Exception e) when (LogFailure(e)) { }
    }

    private static bool LogFailure(Exception e) => e is IOException or UnauthorizedAccessException or ObjectDisposedException;

    public void Line(string text)
    {
        lock (gate) {
            if (disposed) return;
            var before = offset; var recordStart = before; var available = writer != null; var at = DateTimeOffset.UtcNow;
            try {
                writer ??= Files.Open(Path, bufferCharacters);
                var record = at.ToString(LogLine.TimestampFormat, CultureInfo.InvariantCulture) + LogLine.FieldSeparator + text;
                if (partial && (writer is not StreamWriter reopened || reopened.BaseStream.Position != offset)) {
                    // Extra columns make even a torn final field unreadable as a complete event.
                    var separator = LogLine.TearMarker + writer.NewLine;
                    recordStart = writer is StreamWriter streamAt ? streamAt.BaseStream.Position + Encoding.UTF8.GetByteCount(separator) : before;
                    record = separator + record;
                }
                writer.WriteLine(record);
                writer.Flush();
                offset = writer is StreamWriter stream ? stream.BaseStream.Position :
                    offset + Encoding.UTF8.GetByteCount(record) + Encoding.UTF8.GetByteCount(writer.NewLine);
                partial = false;
            } catch (Exception e) when (LogFailure(e)) {
                if (writer != null) { partial = true; CloseWriter(); }
            }
            // Repair completion is an engine event even if the file never opened or the flush failed.
            if (session != null || watchers != null || publish != null) {
                var item = RunEvent.Parse(text);
                bool marker = item.FullRepair && item.Outcome is LogLine.InProgressOutcome or LogLine.EndedOutcome;
                if (marker && item.Outcome == LogLine.InProgressOutcome) full = before < offset ? new(Id,recordStart,StartTime:at) : null;
                else if (marker) { if (full != null && before < offset) last = full with { End = offset,EndTime = at,Successful = item.SuccessfulRepairEnd }; full = null; }
                watchers?.Invoke(item,offset);
                if (marker || before != offset || available != (writer != null)) publish?.Invoke(marker);
                Track(item, at);
            }
        }
    }

    public IDisposable Watch(Action<RunEvent, long> seen, out long start)
    {
        lock (gate) {
            ObjectDisposedException.ThrowIf(disposed, this);
            start = offset; watchers += seen;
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
            ended.Cancel(); ended.Dispose();
            disposed = true; watchers = null;
            CloseWriter();
        }
    }
    private void CloseWriter()
    {
        try { writer?.Dispose(); } catch (Exception e) when (LogFailure(e)) { }
        writer = null;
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
            var method = frame.GetMethod(); var type = method?.DeclaringType;
            names.Add(type?.Name + "." + method?.Name);
            if (type?.Namespace?.StartsWith(nameof(System), StringComparison.Ordinal) != true) break;
        }
        return "; " + string.Join(">", names);
    }

}
