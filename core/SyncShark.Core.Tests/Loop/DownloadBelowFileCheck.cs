namespace SyncShark.Core.Tests.Loop;

/// <summary>A new Dropbox file waits below a local file through a restart, then comes down when the user moves the local file away.</summary>
internal static class DownloadBelowFileCheck
{
    private const string Folder = "A/D";

    /// <summary>Checks both a change after the scan and a clash the scan itself finds.</summary>
    public static Task Run() => Check.All([.. from path in new[] { Folder + "/new", Folder + "/sub/new" }
        from choice in new (OneSidePolicy OneSide, FirstRunPolicy Differs, TextKey Notice)[]
        {
            (OneSidePolicy.KeepEverything, FirstRunPolicy.LocalWins, TextKey.FailKindDiffers),
            (OneSidePolicy.CopyOnly, FirstRunPolicy.DropboxWins, TextKey.FailBothCopiesKept)
        }
        select new Check($"{choice.OneSide} {choice.Differs}: {path}", () => Blocked(path, choice.OneSide, choice.Differs, choice.Notice))]);

    private static async Task Blocked(string path, OneSidePolicy oneSide, FirstRunPolicy differs, TextKey reason)
    {
        await using var f = await SyncedPair.Synced(Folder + "/");
        var reader = new PairLoopChecks.Reader(f.cloud);
        f.Reader = reader;
        f.Files = f.pc.Files;
        // A child due on its own cannot rely on a failed folder creation in the same batch.
        f.TurnSize = 1;
        var range = await MovedIntoRangeCheck.SyncAgain(f, "A", oneSide, differs);
        // Keep everything needs the synced folder record. Copy only decides the clash itself, without a record.
        var afterScan = oneSide == OneSidePolicy.KeepEverything;
        if (afterScan) await MovedIntoRangeCheck.Listed(f, range);
        Directory.Delete(f.At(Folder));
        await File.WriteAllBytesAsync(f.At(Folder), [2, 3]);
        if (afterScan) await f.Observe(f.Seen(Folder));
        else await MovedIntoRangeCheck.Listed(f, range);
        var version = f.cloud.User.Create(f.pair.RemoteRoot + "/" + path, [7]);
        await f.ObserveDropbox();
        await f.Turns();
        int Waiting()
        {
            var downloads = reader.Calls[nameof(reader.DownloadAsync)];
            var notice = f.db.Pairs.VisibleNotice(f.pair.Id, Folder)?.LastError;
            var child = f.Row(path);
            Check.Require(downloads == 0 && notice == reason.ToString() && File.ReadAllBytes(f.At(Folder)) is [2, 3] &&
                child is { Base: null, LastError: null, Tries: > 0 } && child.Remote == version, $"{downloads} downloads, {Folder}: {notice}, {path}: {child}");
            return child!.Tries;
        }
        var tries = Waiting();
        await f.Reopen();
        await StopDuringDownloadsCheck.Session(f, reader, f.Files, new(), async (loop, running, ct) =>
        {
            await RepairChecks.Until("the child retried after restart", Task.CompletedTask, running, ct,
                () => loop.Status.Phase == PairPhase.Idle && f.Row(path)?.Tries > tries);
            Waiting();
            File.Move(f.At(Folder), f.At("away"));
            await f.Observe(f.Seen(Folder), f.Seen("away"));
            loop.Signal();
            await RepairChecks.Until("the child arrived", Task.CompletedTask, running, ct,
                () => f.Row(path)?.Base?.RemoteRev == version.Rev);
            // This session has no journal to report folders made by the download itself.
            await f.Observe([.. PathNames.Ancestors(path).Select(f.Seen)]);
            loop.Signal();
            await RepairChecks.Until("the pair settled", Task.CompletedTask, running, ct,
                () => loop.Activity?.Kind == PairActivityKind.Idle && f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 0);
        });
        Check.Require(reader.Calls[nameof(reader.DownloadAsync)] == 1 && File.ReadAllBytes(f.At(path)) is [7] &&
            File.ReadAllBytes(f.At("away")) is [2, 3] && await f.InDropbox(path) == version && f.Row(path)?.LastError == null &&
            RepairOwedChecks.Bytes(f.cloud, await f.InDropbox("away")) is [2, 3] && f.Row(Folder) is { Base.IsFolder: true, LastError: null or nameof(TextKey.InfoFolderKept) },
            $"After the move: {f.Row(Folder)}, {f.Row(path)}");
    }
}
