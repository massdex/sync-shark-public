using System.Diagnostics;
using System.Threading.Channels;
using SyncShark.Android.Runtime;
using SyncShark.Android.Screens;

namespace SyncShark.Android.Tests;

/// <summary>Interrupts the real pair at a file boundary, independent of provider request counts.</summary>
internal sealed class ManySmallFilesTests : IRemoteReader, IRemoteWriter
{
    private const string Id = "pair", Root = "/files";
    private const int Count = 1_000, Half = Count / 2, Size = 80 * 1024; // Small-file release workload, each way.
    private static readonly string[] Folders = ["red", "blue", "green", "gold"];
    // Bound turns by a page and the remaining files before the cut, so all 500 have committed.
    private readonly FakeDropbox cloud = new(TimeProvider.System) { UploadBatchMaximum = ScreenHost.PageSize, PageSize = ScreenHost.PageSize };
    private readonly HashSet<string> confirmed = new(PathNames.Comparer);
    private readonly HashSet<string> transferred = new(PathNames.Comparer);
    private readonly Channel<int?> progress = Channel.CreateBounded<int?>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
    private bool resumed;
    private int repeats;
    private long peakProcess, peakHeap;

    internal async Task Run(Context context, Action<string> report) {
        await using var host = new TestHost(context);
        await host.Open(provider: _ => (this, this));
        await host.Add(Id, Root, cloud);
        foreach (var i in Enumerable.Range(0, Count)) cloud.User.Create(Remote(Name(i)), Content(i));
        cloud.Faults.Add(new(nameof(ListAsync), 0, 2, FaultKind.ListingFailed)); // Only the initial listing is needed.
        await Direction(host, context, false, report);
        await Direction(host, context, true, report);
    }

    private static string Remote(string name) => PathNames.RootedDropboxPath(Root, name);
    private static string Name(int i) => PathNames.Child(Folders[i % Folders.Length], $"{i}.bin");
    private static byte[] Content(int i) {
        var bytes = new byte[Size];
        new Random(i).NextBytes(bytes);
        return bytes;
    }

    private async Task Direction(TestHost host, Context context, bool upload, Action<string> report) {
        Task Network(bool online) => StageLimit.Run("apply network policy", ct => SyncService.Hold(context,
            host.ServiceEndpoint.Host, NetworkPolicy.Evaluate(online, online, false, false), ct).WaitAsync(ct));
        transferred.Clear();
        resumed = false;
        var process = peakProcess = Environment.WorkingSet;
        var heap = peakHeap = GC.GetTotalMemory(false);
        var watch = Stopwatch.StartNew();
        if (upload) {
            // Publish closed files: the observer must never race the fixture writing their contents.
            var source = Path.Combine(host.Disk.Root, "source");
            foreach (var i in Enumerable.Range(Count, Count)) {
                await File.WriteAllBytesAsync(source, Content(i));
                File.Move(source, host.At(Name(i)));
            }
        } else await host.Start();
        await UntilProgress(null, upload); // The next file is held until the runner cancels it.
        if (upload) {
            await Network(false);
            Check.Require(!ScreenHost.Value<PairInfo>(await host.Call("pair.get", new PairId(Id))).Running, "Uploads still running");
        } else {
            await host.Stop();
            await host.Open(provider: _ => (this, this));
        }
        await StageLimit.Run("saved agreements", ct => Remember(host, upload ? Count : 0, ct));
        resumed = true;
        if (upload) await Network(true);
        else await host.Start();
        await UntilProgress(Count, upload);
        await host.Settle();
        watch.Stop();
        Sample();
        report($"Small files {(upload ? "UP" : "DOWN")}: {watch.Elapsed.TotalSeconds:F2}s process B={process}/{peakProcess} heap B={heap}/{peakHeap} (start/peak) repeated={repeats}");
        await Verify(host, upload);
    }

    private async Task Remember(TestHost host, int before, CancellationToken ct) {
        await foreach (var row in host.Store.Observed.SubtreeAsync(Id, "", ct))
            if (row.Base?.RemoteRev != null) confirmed.Add(Remote(row.Path));
        Check.Require(confirmed.Count == before + Half, $"Wrong number of agreements at interruption: {confirmed.Count}");
    }

    private async Task Verify(TestHost host, bool upload) {
        var count = upload ? Count + Count : Count;
        var files = cloud.Snapshot(Root).Entries.Where(e => e.Facts?.IsFolder == false).ToDictionary(e => e.Path);
        var local = Directory.EnumerateFiles(host.Parent, "*", SearchOption.AllDirectories).ToHashSet();
        Check.Require(files.Count == count && local.Count == count, "Extra or missing file, conflict or leaked stage");
        foreach (var i in Enumerable.Range(0, count)) {
            var path = host.At(Name(i));
            var expected = Content(i);
            Check.Require(local.Contains(path) && (await File.ReadAllBytesAsync(path)).AsSpan().SequenceEqual(expected), path);
            using var hash = cloud.NewHash();
            hash.Append(expected);
            Check.Require(files[Remote(Name(i))].Facts!.Hash == hash.Finish(), Name(i));
        }
        Check.Require(host.Definition(Id).FirstSyncDone && !await host.Store.Observed.DirtyKeysAsync(Id, default).AnyAsync() &&
            (await host.Store.Notices.NoticeCountsAsync(Id, false, default))?.Count == 0, "Unfinished work");
        // Android logs its required local walk as StageRepair on each launch, even with a sound Dropbox cursor.
        Check.Require(host.RepairCount(LogLine.InProgressOutcome) == (upload ? 3 : 2) && cloud.Faults.PendingCount == 1 &&
            host.Store.Pairs.RepairOwed(Id) == null && repeats == 0, "Extra repair, listing or confirmed transfer");
    }

    private void Sample() {
        peakProcess = Math.Max(peakProcess, Environment.WorkingSet);
        peakHeap = Math.Max(peakHeap, GC.GetTotalMemory(false));
    }

    private async Task UntilProgress(int? target, bool upload) {
        var step = target == null ? $"the first transfer held after {Half}" : $"all {target} transfers";
        int? admitted;
        do {
            admitted = null;
            await Check.Within(step, async ct => { admitted = await progress.Reader.ReadAsync(ct); }, state: () => {
                lock (transferred) return $"{(upload ? "UP" : "DOWN")} admitted {transferred.Count}/{Count}, listing fault pending={cloud.Faults.PendingCount}";
            });
        } while (admitted != target);
    }

    private Task Admit(IEnumerable<string> paths, CancellationToken ct) {
        lock (transferred) {
            Sample();
            var waiting = !resumed && transferred.Count >= Half;
            if (!waiting) foreach (var path in paths) {
                if (confirmed.Contains(path)) repeats++;
                transferred.Add(path);
            }
            progress.Writer.TryWrite(waiting ? null : transferred.Count);
            return waiting ? new TaskCompletionSource().Task.WaitAsync(ct) : Task.CompletedTask;
        }
    }

    public async Task<Stream> DownloadAsync(string path, string revision, CancellationToken ct) {
        await Admit([path], ct);
        return await cloud.DownloadAsync(path, revision, ct);
    }
    public async Task<IReadOnlyList<WriteResult>> UploadAsync(IReadOnlyList<UploadItem> items, CancellationToken ct) {
        await Admit(items.Select(item => item.RemotePath), ct);
        return await cloud.UploadAsync(items, ct);
    }
    public IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct) => cloud.ListAsync(path, deleted, ct);
    public string Provider => cloud.Provider;
    public (TimeSpan Offset, TimeSpan Uncertainty)? Clock => cloud.Clock;
    public IRemoteReader ForObserver() => this; // The pair uses this reader for downloads too.
    public IContentHash NewHash() => cloud.NewHash();
    public Task<(string FolderId, string NamespaceId)> RootIdAsync(string path, CancellationToken ct) => cloud.RootIdAsync(path, ct);
    public Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct) => cloud.ReadOneAsync(path, ct);
    public IAsyncEnumerable<RemotePage> ChildrenAsync(string path, CancellationToken ct, bool retry = true) => cloud.ChildrenAsync(path, ct, retry);
    public Task<RemotePage> ContinueAsync(string cursor, CancellationToken ct, bool retry = true) => cloud.ContinueAsync(cursor, ct, retry);
    public Task<bool> WaitForChangeAsync(string cursor, CancellationToken ct) => cloud.WaitForChangeAsync(cursor, ct);
    public Task<DeletionRecord?> LastDeletionAsync(string path, CancellationToken ct) => cloud.LastDeletionAsync(path, ct);
    public int UploadBatchMaximum => !resumed && (Half - transferred.Count) is > 0 and var left
        ? Math.Min(cloud.UploadBatchMaximum, left) : cloud.UploadBatchMaximum;
    public Task<IReadOnlyList<WriteResult>> CreateFoldersAsync(IReadOnlyList<string> paths, CancellationToken ct) => cloud.CreateFoldersAsync(paths, ct);
    public Task<IReadOnlyList<WriteResult>> MoveAsync(IReadOnlyList<MoveItem> items, CancellationToken ct) => cloud.MoveAsync(items, ct);
    public Task<IReadOnlyList<WriteResult>> DeleteAsync(IReadOnlyList<DeleteItem> items, CancellationToken ct) => cloud.DeleteAsync(items, ct);
}
