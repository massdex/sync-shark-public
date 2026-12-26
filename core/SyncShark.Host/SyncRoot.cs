#if WINDOWS
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using Request = (long Connection, long Transfer, long RequestKey);
using FileVersion = (string Rev, string Hash, long Size);
#else
using SyncShark.Core.Loop;
#endif

namespace SyncShark.Host;

// The connection belongs to the pair, not its running loop: paused pairs still serve opens.
// Cloud Files exists only on Windows; elsewhere no root is bound, so nothing registers or connects.
#if !WINDOWS
#pragma warning disable CS9113 // The log reports Cloud Files connections only.
#endif
internal sealed class SyncRoot(PairDef pair, ILog log)
#if !WINDOWS
#pragma warning restore CS9113
#endif
{
#if WINDOWS
    private readonly Dictionary<Request, CancellationTokenSource> active = [];
    private bool closing;
    private long? connection;
#endif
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
        !paths.Any(p => p.Key != id && (PathNames.SameSpelling(path, p.Value) || PathNames.RelativeUnderLocalRoot(path, p.Value) != null ||
            PathNames.RelativeUnderLocalRoot(p.Value, path) != null));

    internal static bool? Binding(PairDef pair) =>
#if WINDOWS
        CloudFiles.Binding(pair.LocalRoot, pair.Id);
#else
        null;
#endif

    internal (bool Eligible, bool? Binding) State(bool eligible)
    {
#if !WINDOWS
        return (false, null);
#else
        var binding = CloudFiles.Binding(pair.LocalRoot, pair.Id, out bool supported, out _);
        if (binding != true) {
            Disconnect();
            // Cloud Files also reports a foreign registration on every descendant of its root.
            if (binding == false && Path.GetDirectoryName(Physical(pair.LocalRoot)) is {} parent && CloudFiles.Binding(parent, pair.Id) != null)
                return (false, null);
        }
        return (supported && eligible, binding);
#endif
    }

    internal static void RefreshRegistration(PairDef pair, Action? onRegistered = null)
    {
        if (Binding(pair) != true) return;
#if WINDOWS
        try {
            CloudFiles.Register(pair);
            Cli.Shared.LogFiles.Result(nameof(RefreshRegistration),nameof(Outcome.Done),detail:pair.Id);
        }
        finally { onRegistered?.Invoke(); }
#endif
    }

    internal void RefreshIcon(PairDef updated)
    {
        lock (this) {
            pair = updated;
            RefreshRegistration(pair);
        }
    }

    internal Task SetBound(bool bound, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (bound) {
            lock (this) {
                var binding = Binding(pair);
                if (binding == false) throw new IOException(pair.LocalRoot);
#if WINDOWS
                if (binding == null) {
                    CloudFiles.Register(pair);
                    Cli.Shared.LogFiles.Result(nameof(CloudFiles.Register),nameof(Outcome.Done),detail:pair.Id);
                }
#endif
                Connect();
            }
        } else Unregister();
        return Task.CompletedTask;
    }

    internal void Connect()
    {
#if WINDOWS
        lock (this) {
            if (connection != null) return;
            lock (active) closing = false;
            connection = CloudFiles.CfConnectSyncRoot(pair.LocalRoot, Fetch, Cancel, log);
            Cli.Shared.LogFiles.Result(nameof(Connect),nameof(Outcome.Done),detail:pair.Id);
        }
#endif
    }
#if WINDOWS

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
        finally {
            lock (active) {
                active.Remove(request);
                Monitor.PulseAll(active);
            }
        }
    }

    private void Cancel(Request request) { lock (active) active.GetValueOrDefault(request)?.Cancel(); }
#endif

    internal void Disconnect()
    {
#if WINDOWS
        lock (this) {
            if (connection is not {} key) return;
            lock (active) {
                closing = true;
                foreach (var stop in active.Values) stop.Cancel();
                while (active.Count != 0) Monitor.Wait(active);
            }
            CloudFiles.CfDisconnectSyncRoot(key);
            connection = null;
            Cli.Shared.LogFiles.Result(nameof(Disconnect),nameof(Outcome.Done),detail:pair.Id);
        }
#endif
    }

    internal void Unregister()
    {
        Disconnect();
        if (Binding(pair) != true) throw new IOException(pair.LocalRoot);
#if WINDOWS
        CloudFiles.Unregister(pair.Id);
        Cli.Shared.LogFiles.Result(nameof(Unregister),nameof(Outcome.Done),detail:pair.Id);
        if (CloudFiles.Binding(pair.LocalRoot, pair.Id, out bool supported, out _) != null || !supported) throw new IOException(pair.LocalRoot);
#endif
    }
}
