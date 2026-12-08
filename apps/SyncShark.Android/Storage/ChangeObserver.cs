#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using SyncShark.Core.Contracts;
using SyncShark.Core.Store;

namespace SyncShark.Android.Storage;

/// <summary>Observes primary-storage pairs independently using the kernel facility behind Android FileObserver.</summary>
public sealed class ChangeObserver(IObservedStore store, EngineSettings settings) : ILocalObserver
{
    // linux/inotify.h: file data, attribute, close-write, rename, create, delete and watch lifetime events.
    private const uint FileChanges = 0x2 | 0x4 | 0x8 | 0x40 | 0x80 | 0x100 | 0x200;
    private const uint SelfChanges = 0x400 | 0x800, Unmount = 0x2000, Overflow = 0x4000, Ignored = 0x8000, DirectoryEvent = 0x40000000;
    private const uint Arrived = 0x80 | 0x100, MoveSelf = 0x800;
    // Android bionic fcntl.h: O_NONBLOCK and O_CLOEXEC. read() on an empty nonblocking queue returns EAGAIN.
    private const int Nonblocking = 0x800, CloseOnExec = 0x80000, Again = 11, Interrupted = 4;
    [DllImport("libc", SetLastError = true)] private static extern int inotify_init1(int flags);
    [DllImport("libc", SetLastError = true)] private static extern int inotify_add_watch(SafeFileHandle fd, string path, uint mask);
    [DllImport("libc", SetLastError = true)] private static extern nint read(SafeFileHandle fd, byte[] buffer, nuint count);

    private readonly Dictionary<string, Member> pairs = [];
    private readonly ulong generation = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray());
    private ulong position;
    // Head also serves idle/caught-up probes; retain no per-probe history.
    // Repair takes Head and invokes its walk in the same async flow.
    private readonly AsyncLocal<ulong?> boundary = new();
    private readonly CancellationTokenSource lifetime = new();
    private bool closed;

    private sealed class Member(PairDef pair, SafeFileHandle fd, int bufferSize)
    {
        internal readonly PairDef Pair = pair;
        internal readonly SafeFileHandle Fd = fd;
        internal readonly SafeFileHandle Wake = Descriptor(eventfd(0, Nonblocking | CloseOnExec));
        internal readonly byte[] Buffer = new byte[bufferSize];
        internal readonly Dictionary<int, string> Folders = [];
        // Only paths touched since the last successful attach. When the store batch bound is reached,
        // observation is explicitly lost instead of discarding a path or allocating an unbounded queue.
        internal readonly Dictionary<string, (ulong First, bool Arrival)> Pending = new(StringComparer.Ordinal);
        internal ulong? Recording, LastApplied;
        internal bool Walking;
        internal readonly SemaphoreSlim Writer = new(1);
        internal readonly CancellationTokenSource Stop = new();
        internal TaskCompletionSource Progress = NewSignal();
        internal Action? Repair, Changed;
        internal Func<PathScope>? Scope;
        internal bool Lost;
        internal Task? Pump;
    }

    private static SafeFileHandle Descriptor(int fd) => fd < 0 ? throw new Win32Exception(Marshal.GetLastPInvokeError()) : new((IntPtr)fd, true);
    [DllImport("libc", SetLastError = true)] private static extern int eventfd(uint initial, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int eventfd_write(SafeFileHandle fd, ulong value);
    [DllImport("libc", SetLastError = true)] private static extern int eventfd_read(SafeFileHandle fd, out ulong value);

    private static void Wake(Member m)
    {
        while (eventfd_write(m.Wake, 1) < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == Again) return; // Already readable.
            if (error != Interrupted) throw new Win32Exception(error);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool WalksEveryStart => true;

    public JournalPosition Head()
    {
        lock (pairs)
        {
            foreach (var member in pairs.Values)
            {
                Drain(member);
                if (member.Pending.Count != 0 && !member.Walking) Wake(member);
            }
            boundary.Value = position;
            return new(generation, position);
        }
    }

    public bool CaughtUp(string pairId, JournalPosition head)
    {
        lock (pairs) return pairs.TryGetValue(pairId, out var m) && !m.Lost && m.Scope != null &&
            head.JournalId == generation && !m.Walking && !(m.Recording <= head.NextUsn) && !m.Pending.Values.Any(p => p.First <= head.NextUsn);
    }

    public async Task ReachedAsync(string pairId, JournalPosition head)
    {
        while (true)
        {
            Task signal;
            lock (pairs)
            {
                if (!pairs.TryGetValue(pairId, out var m) || m.Lost || CaughtUp(pairId, head)) return;
                signal = m.Progress.Task;
            }
            await signal.ConfigureAwait(false);
        }
    }

    public LocalSeen? ReadRangeRoot(PairDef pair, string rangeKey, bool owned, PathScope scope, Action<string, long, bool>? reconcile)
    {
        var m = MemberFor(pair);
        lock (pairs) BeginWalk(m);
        try { return LocalInventory.RangeRoot(pair, rangeKey, scope); }
        catch { lock (pairs) Lose(m); throw; }
    }

    private void BeginWalk(Member m)
    {
        var start = boundary.Value ?? position;
        if (m.LastApplied > start || m.Recording != null) Lose(m);
        m.Walking = true;
    }

    public async IAsyncEnumerable<WalkBatch> WalkAsync(PairDef pair, PathScope scope, string? rangeKey, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        bool owned = false, Action<string, long, bool>? reconcile = null)
    {
        var m = MemberFor(pair);
        await m.Writer.WaitAsync(ct).ConfigureAwait(false);
        try { lock (pairs) BeginWalk(m); }
        finally { m.Writer.Release(); }
        bool complete = false;
        try
        {
            await foreach (var batch in LocalInventory.Walk(pair, scope, rangeKey, folder => Watch(m, folder), settings.StoreBatchRows, ct))
                yield return batch;
            complete = true;
        }
        finally
        {
            if (!complete) lock (pairs) Lose(m);
        }
    }

    private Member MemberFor(PairDef pair)
    {
        lock (pairs)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (pairs.TryGetValue(pair.Id, out var existing)) return existing;
            var fd = inotify_init1(Nonblocking | CloseOnExec);
            if (fd < 0) throw new IOException(pair.LocalRoot, new Win32Exception(Marshal.GetLastPInvokeError()));
            var descriptor = Descriptor(fd);
            Member m;
            try { m = new Member(pair, descriptor, settings.JournalPageBufferBytes); }
            catch { descriptor.Dispose(); throw; }
            pairs.Add(pair.Id, m);
            return m;
        }
    }

    private void Watch(Member m, string folder)
    {
        lock (pairs)
        {
            if (m.Lost) return;
            int wd = inotify_add_watch(m.Fd, Path.Combine(m.Pair.LocalRoot, folder), FileChanges | SelfChanges);
            if (wd < 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (folder.Length != 0 && error == global::Android.Systems.OsConstants.Enoent) return; // Already removed; its parent remains watched.
                Lose(m); throw new IOException(folder, new Win32Exception(error));
            }
            if (!m.Folders.TryAdd(wd, folder) && m.Folders[wd] != folder) Lose(m);
        }
    }

    private static void Pulse(Member m)
    {
        m.Progress.TrySetResult();
        m.Progress = NewSignal();
    }

    private static void Lose(Member m)
    {
        if (m.Lost) return;
        m.Lost = true;
        Pulse(m);
        m.Repair?.Invoke();
    }

    private void Drain(Member m)
    {
        while (!m.Lost)
        {
            int count = (int)read(m.Fd, m.Buffer, (nuint)m.Buffer.Length);
            if (count < 0 && Marshal.GetLastPInvokeError() == Interrupted) continue;
            if (count < 0 && Marshal.GetLastPInvokeError() == Again) return;
            if (count <= 0) { Lose(m); return; }
            var bytes = m.Buffer.AsSpan(0, count);
            // struct inotify_event: int wd; uint32_t mask, cookie, len; char name[len].
            const int word = sizeof(uint), header = 4 * word;
            while (!bytes.IsEmpty && !m.Lost)
            {
                int wd = BinaryPrimitives.ReadInt32LittleEndian(bytes);
                uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes[word..]);
                int length = BinaryPrimitives.ReadInt32LittleEndian(bytes[(3 * word)..]);
                var name = bytes.Slice(header, length);
                bytes = bytes[(header + length)..];
                if ((mask & (Overflow | Unmount | MoveSelf)) != 0) { Lose(m); return; }
                if (!m.Folders.TryGetValue(wd, out var folder))
                {
                    if ((mask & Ignored) != 0) continue; // DELETE_SELF retired this watch.
                    Lose(m); return;
                }
                if ((mask & SelfChanges) != 0 && folder.Length != 0) { m.Folders.Remove(wd); continue; }
                if ((mask & (Ignored | SelfChanges)) != 0) { Lose(m); return; }
                if (!name.IsEmpty)
                {
                    var leaf = Encoding.UTF8.GetString(name[..name.IndexOf((byte)0)]);
                    if (!StageNames.IsStage(leaf))
                    {
                        var path = PathNames.Child(folder, leaf);
                        bool arrival = (mask & DirectoryEvent) != 0 && (mask & Arrived) != 0;
                        ++position;
                        m.Pending[path] = m.Pending.TryGetValue(path, out var prior)
                            ? (prior.First, prior.Arrival || arrival) : (position, arrival);
                        if (m.Pending.Count >= settings.StoreBatchRows) { Lose(m); return; }
                    }
                }
            }
        }
    }

    public async Task<Func<bool>> AttachAsync(PairDef pair, Func<PathScope> scope, JournalPosition start,
        Action changed, Action repair, CancellationToken ct, bool owned = false, Action<string, long, bool>? reconcile = null)
    {
        var m = MemberFor(pair);
        await m.Writer.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (pairs)
            {
                m.Scope = scope; m.Repair = repair; m.Changed = changed;
                Drain(m);
                if (m.Lost || start.JournalId != generation || !m.Walking || start.NextUsn > position) { repair(); return () => false; }
                m.Walking = false;
            }
            try { await Record(m, ct, start).ConfigureAwait(false); }
            catch { lock (pairs) Lose(m); throw; }
            lock (pairs) m.Pump ??= Task.Run(() => Pump(m));
            return () => false;
        }
        finally { m.Writer.Release(); }
    }

    private async Task Record(Member m, CancellationToken ct, JournalPosition? start = null)
    {
        KeyValuePair<string, (ulong First, bool Arrival)>[] paths; JournalPosition end;
        lock (pairs)
        {
            Drain(m);
            if (m.Lost) return;
            if (m.Walking || m.Pending.Count == 0 && start == null) return;
            paths = m.Pending.ToArray();
            m.Recording = paths.Length == 0 ? null : m.Pending.Values.Min(p => p.First);
            m.Pending.Clear();
            end = new(generation, position);
        }
        LocalInventory.CheckRoot(m.Pair);
        var scope = m.Scope!();
        var rows = new List<LocalSeen>(paths.Length);
        foreach (var (path, change) in paths)
        {
            ct.ThrowIfCancellationRequested();
            var facts = LocalInventory.Read(m.Pair, path);
            if (scope.Hides(path, null, facts?.IsFolder)) continue;
            rows.Add(new(path, facts));
            if (change.Arrival && facts is { IsFolder: true, Size: >= 0 } && !scope.IsRuleRoot(PathNames.Key(path)))
            {
                // Store the arrived folder before its children so the store can carry a renamed exclusion.
                LocalInventory.CheckRoot(m.Pair);
                await store.ApplyLocalAsync(m.Pair.Id, rows, null, ct).ConfigureAwait(false);
                rows.Clear();
                await foreach (var batch in LocalInventory.Walk(m.Pair, scope, path, folder => Watch(m, folder), settings.StoreBatchRows, ct, exact: true))
                    await store.ApplyLocalAsync(m.Pair.Id, batch.Seen, null, ct).ConfigureAwait(false);
            }
        }
        LocalInventory.CheckRoot(m.Pair);
        await store.ApplyLocalAsync(m.Pair.Id, rows, end, ct).ConfigureAwait(false);
        lock (pairs)
        {
            m.Recording = null;
            if (paths.Length != 0) m.LastApplied = end.NextUsn;
            Pulse(m);
        }
        m.Changed!();
    }

    private async Task Pump(Member m)
    {
        var ct = m.Stop.Token;
        try
        {
            // poll sleeps in the kernel until this queue is readable; it never scans files or uses a timer.
            using var stop = ct.Register(() => Wake(m));
            var fds = new[] { new PollFd(m.Fd), new PollFd(m.Wake) };
            while (!ct.IsCancellationRequested)
            {
                bool pending;
                lock (pairs) { if (m.Lost) return; pending = !m.Walking && m.Pending.Count != 0; }
                if (!pending && poll(fds, (nuint)fds.Length, -1) < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == Interrupted) continue;
                    throw new Win32Exception(error);
                }
                if (fds[1].Revents != 0) _ = eventfd_read(m.Wake, out _);
                await m.Writer.WaitAsync(ct).ConfigureAwait(false);
                try { ct.ThrowIfCancellationRequested(); await Record(m, ct).ConfigureAwait(false); }
                finally { m.Writer.Release(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception) when (!ct.IsCancellationRequested) { lock (pairs) Lose(m); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd(SafeHandle handle)
    {
        private int fd = handle.DangerousGetHandle().ToInt32();
        private short events = 1; // poll.h POLLIN
        internal short Revents = 0;
    }
    [DllImport("libc", SetLastError = true)] private static extern int poll([In, Out] PollFd[] fds, nuint count, int timeout);

    public void Detach(string pairId)
    {
        lock (pairs)
        {
            if (!pairs.Remove(pairId, out var m)) return;
            m.Lost = true;
            m.Stop.Cancel();
            Pulse(m);
            _ = CloseAsync(m);
        }
    }

    private static async Task CloseAsync(Member m)
    {
        try { if (m.Pump != null) await m.Pump.ConfigureAwait(false); }
        finally { m.Fd.Dispose(); m.Wake.Dispose(); m.Stop.Dispose(); }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        try { await Task.Delay(Timeout.Infinite, stop.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        await DisposeAsync();
    }

    public ValueTask DisposeAsync()
    {
        lock (pairs)
        {
            if (closed) return ValueTask.CompletedTask;
            closed = true;
            lifetime.Cancel();
            foreach (var id in pairs.Keys.ToArray()) Detach(id);
        }
        return ValueTask.CompletedTask;
    }
}
