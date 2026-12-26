using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>The pair is stopped while a folder that Dropbox no longer has goes to the bin, file by file or in one move: each file that is there has its record and its recovery entry, and the next start goes on from them.</summary>
internal static class StopDuringFolderCheck
{
    private const string Folder = "Big", First = Folder + "/a", Second = Folder + "/b";

    public static Task Run() => Check.All([new(nameof(FileByFile), FileByFile), new(nameof(InOneMove), InOneMove)]);

    private static async Task FileByFile()
    {
        await using var f = await SyncedPair.Synced(First, Second);
        var first = (await f.InDropbox(First))!; var second = (await f.InDropbox(Second))!;
        f.cloud.User.Delete("/Parent/" + Folder); await f.ObserveDropbox();

        var stop = new CancellationTokenSource(); var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new BinInOtherStorage(f.pc.Files, path => { if (path == Second) { reached.TrySetResult(); stop.Cancel(); } });
        await StopDuringDownloadsCheck.Session(f, f.cloud, stopping, stop, (_, running, _) => Host.HostWaits.Comes("the turn of the second file", reached.Task, running));
        await f.Reopen();
        Check.Require(!File.Exists(f.At(First)) && f.Row(First) == null && await InBin(f, first), $"The file in the bin has no record or no recovery entry after the stop: {f.Row(First)}");
        Check.Require(File.Exists(f.At(Second)) && f.Row(Second) is { LastError: null, Base: not null } && !await InBin(f, second), $"The file whose turn was stopped was recorded: {f.Row(Second)}");

        await StopDuringDownloadsCheck.Session(f, f.cloud, new BinInOtherStorage(f.pc.Files), new(), (loop, running, ended) => RepairChecks.Until("the folder was gone after the next start",
            Task.CompletedTask, running, ended, () => f.Row(Folder) == null && RepairChecks.Quiet(loop, f.db, f.pair, ended)));
        Check.Require(!Directory.Exists(f.At(Folder)) && await f.InDropbox(Folder) == null && f.Row(Second) == null, $"The folder did not end as without a stop: {f.Row(Second)}");
        Check.Require(await InBin(f, first) && await InBin(f, second) && new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Count() == 2, "The bin cannot give back each file of the folder once");
    }

    // The user moves the folder out of the pair's Dropbox folder, and back once the pair was stopped: the next start takes the files from the bin.
    private static async Task InOneMove()
    {
        await using var f = await SyncedPair.Synced(First, Second);
        var first = (await f.InDropbox(First))!; var second = (await f.InDropbox(Second))!;
        f.cloud.User.Move("/Parent/" + Folder, "/" + Folder); await f.ObserveDropbox();

        var stop = new CancellationTokenSource(); var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopping = new StopsAfterBin(f.pc.Files, path => { if (path == Folder) { gone.TrySetResult(); stop.Cancel(); } });
        await StopDuringDownloadsCheck.Session(f, f.cloud, stopping, stop, (_, running, _) => Host.HostWaits.Comes("the folder in the bin", gone.Task, running));
        await f.Reopen();
        foreach (var (path, version) in new[] { (First, first), (Second, second) })
            Check.Require(!File.Exists(f.At(path)) && f.Row(path) == null && await InBin(f, version), $"{path} is in the bin without its record or its recovery entry after the stop: {f.Row(path)}");

        f.cloud.User.Move("/" + Folder, "/Parent/" + Folder); await f.ObserveDropbox();
        var reader = new PairLoopChecks.Reader(f.cloud);
        await StopDuringDownloadsCheck.Session(f, reader, f.pc.Files, new(), (loop, running, ended) => RepairChecks.Until("the folder was back after the next start",
            Task.CompletedTask, running, ended, () => f.Row(First)?.Base != null && f.Row(Second)?.Base != null && RepairChecks.Quiet(loop, f.db, f.pair, ended)));
        Check.Require(File.ReadAllBytes(f.At(First)) is [1] && File.ReadAllBytes(f.At(Second)) is [1] && reader.Calls[nameof(IRemoteReader.DownloadAsync)] == 0, "A file was downloaded although the bin had it");
    }

    // This device's own files; it says when an item is in the bin, before that is recorded.
    private sealed class StopsAfterBin(ILocalFiles files, Action<string> taken) : PortableNames(files), ILocalFiles
    {
        async Task<(string Entry, string Path)?> ILocalFiles.Recycle(PairDef pair, string path, LocalFacts expected, CancellationToken ct, Func<IContentHash>? newHash)
        {
            var copy = await Recycle(pair, path, expected, ct, newHash);
            taken(path);
            return copy;
        }
    }

    // Whether the store names a bin entry for this version, and the entry holds it.
    private static async Task<bool> InBin(SyncedPair f, RemoteFacts version) =>
        await f.db.Observed.RecoveryAsync(version.Id, version.Hash!, "", default) is { } copy && File.ReadAllBytes(Path.Combine(f.pc.OwnBin, copy.Entry, copy.Path)) is [1];
}
