using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using Request = (long Connection, long Transfer, long RequestKey);
using FileVersion = (string Rev, string Hash, long Size);

namespace SyncShark.Host;

// The connection belongs to the pair, not its running loop: paused pairs still serve opens.
internal sealed class SyncRoot(PairDef pair, ILog log)
{
    private readonly Dictionary<Request, CancellationTokenSource> active = [];
    private bool closing;
    private long? connection;
    internal PairLoop Entry { get; set; } = null!;

    internal static string Physical(string path)
    {
        var dir = new DirectoryInfo(path);
        if (dir.Parent == null) return dir.FullName;
        var child = new DirectoryInfo(Path.Combine(Physical(dir.Parent.FullName), dir.Name));
        return child.LinkTarget == null ? child.FullName : child.ResolveLinkTarget(true)!.FullName;
    }

    internal static Dictionary<string, string> Paths(IReadOnlyList<PairDef> pairs) => pairs.ToDictionary(p => p.Id, p => Physical(p.LocalRoot));

    internal static bool Eligible(string id, Dictionary<string, string> paths) => paths.TryGetValue(id, out var path) &&
        new DriveInfo(Path.GetPathRoot(path)!) is { DriveType: DriveType.Fixed, IsReady: true, DriveFormat: "NTFS" } &&
        !paths.Any(p => p.Key != id && (PathNames.Same(path, p.Value) || PathNames.RelativeUnderLocalRoot(path, p.Value) != null ||
            PathNames.RelativeUnderLocalRoot(p.Value, path) != null));

    internal static bool? Binding(PairDef pair) => CloudFiles.Binding(pair.LocalRoot, pair.Id);

    internal (bool Eligible, bool? Binding) State(bool eligible)
    {
        var binding = CloudFiles.Binding(pair.LocalRoot, pair.Id, out bool supported);
        if (binding != true) {
            Disconnect();
            // Cloud Files also reports a foreign registration on every descendant of its root.
            if (binding == false && Path.GetDirectoryName(Physical(pair.LocalRoot)) is {} parent && CloudFiles.Binding(parent, pair.Id) != null)
                return (false, null);
        }
        return (supported && eligible, binding);
    }

    internal void RefreshIcon(PairDef updated)
    {
        lock (this) {
            pair = updated;
            try { if (Binding(pair) == true) CloudFiles.Register(pair); }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException)) {
                log.Line(RunLog.FailureTag(e)); // Shell presentation is best-effort; the saved pair is authoritative.
            }
        }
    }

    internal Task SetBound(bool bound, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (bound) {
            lock (this) {
                var binding = Binding(pair);
                if (binding == false) throw new IOException(pair.LocalRoot);
                if (binding == null) CloudFiles.Register(pair);
                Connect();
            }
        } else Unregister();
        return Task.CompletedTask;
    }

    internal void Connect()
    {
        lock (this) {
            if (connection != null) return;
            lock (active) closing = false;
            connection = CloudFiles.CfConnectSyncRoot(pair.LocalRoot, Fetch, Cancel, log);
        }
    }

    private void Fetch(Request request, string full, FileVersion? version, long offset, long length)
    {
        var path = PathNames.RelativeUnderLocalRoot(pair.LocalRoot, full) ?? PathNames.RelativeUnderLocalRoot(Physical(pair.LocalRoot), full)
            ?? throw new InvalidDataException(full);
        using var stop = new CancellationTokenSource();
        lock (active) {
            if (closing) throw new OperationCanceledException();
            active.Add(request, stop);
        }
        try { Entry.FetchAsync(request, path, version, offset, length, stop.Token).GetAwaiter().GetResult(); }
        finally { lock (active) { active.Remove(request); Monitor.PulseAll(active); } }
    }

    private void Cancel(Request request) { lock (active) active.GetValueOrDefault(request)?.Cancel(); }

    internal void Disconnect()
    {
        lock (this) {
            if (connection is not {} key) return;
            lock (active) {
                closing = true;
                foreach (var stop in active.Values) stop.Cancel();
                while (active.Count != 0) Monitor.Wait(active);
            }
            CloudFiles.CfDisconnectSyncRoot(key); connection = null;
        }
    }

    internal void Unregister()
    {
        Disconnect();
        if (Binding(pair) != true) throw new IOException(pair.LocalRoot);
        CloudFiles.Unregister(pair.Id);
        if (CloudFiles.Binding(pair.LocalRoot, pair.Id, out bool supported) != null || !supported) throw new IOException(pair.LocalRoot);
    }
}
