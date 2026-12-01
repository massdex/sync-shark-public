using System.Globalization;
using System.Text;
using SyncShark.Cli.Shared;

namespace SyncShark.Host;

/// <summary>Append six-column records and publish the last flushed boundary to repair watchers.</summary>
public sealed class RunLog : ILog, IDisposable
{
    internal ILogFiles Files { get; }
    public string Path { get; }
    private readonly object gate = new();
    private readonly TextWriter? writer;
    private Action<RunEvent, long>? watchers;
    private long offset;
    private bool failed, disposed;

    public RunLog(ILogFiles files, string path, int bufferCharacters)
    {
        Files = files; Path = path;
        try {
            writer = files.Open(path, bufferCharacters);
            if (writer is StreamWriter stream) offset = stream.BaseStream.Position;
        } catch (Exception e) when (LogFailure(e)) { failed = true; }
    }

    private static bool LogFailure(Exception e) => e is IOException or UnauthorizedAccessException or ObjectDisposedException;

    public void Line(string text)
    {
        lock (gate) {
            if (disposed) return;
            if (!failed && writer != null) {
                try {
                    var record = DateTimeOffset.UtcNow.ToString(LogLine.TimestampFormat, CultureInfo.InvariantCulture) + LogLine.FieldSeparator + text;
                    writer.WriteLine(record);
                    writer.Flush();
                    offset = writer is StreamWriter stream ? stream.BaseStream.Position :
                        offset + Encoding.UTF8.GetByteCount(record) + Encoding.UTF8.GetByteCount(writer.NewLine);
                } catch (Exception e) when (LogFailure(e)) { failed = true; }
            }
            // Repair completion is an engine event even if the file never opened or the flush failed.
            watchers?.Invoke(RunEvent.Parse(text), offset);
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
            disposed = true; watchers = null;
            try { writer?.Dispose(); } catch (Exception e) when (LogFailure(e)) { }
        }
    }
    public static string FailureTag(Exception error) => error.GetType().Name + "; " + (error switch
    {
        InsufficientSpaceException => Text.Get(TextKey.RepairStoppedNoSpace),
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
