using System.Reflection;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.LocalFeed;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Something is moved while its old or its new folder syncs again: at every deletion Dropbox still holds the moved file under one of its names, also when only Dropbox has its content.</summary>
internal static class MovedIntoRangeCheck
{
    private const string Old = "A", New = "N", File = "A/f";
    private static readonly byte[] Bytes = [1];

    public static Task Run() => Check.All([.. new Func<Task>[] { FolderMovedThenTurnThenNewParentListed, FileMovedThenTurnThenNewParentListed, FileMovedThenMoveWaitsThenFolderSyncsAgainThenOldFolderDeleted, Cost }
        .Select(check => new Check(check.Method.Name, check))]);

    private static Task FolderMovedThenTurnThenNewParentListed() => MovedBeforeListing(folder: true);
    private static Task FileMovedThenTurnThenNewParentListed() => MovedBeforeListing(folder: false);

    // The new parent still waits for the listing of its first sync when something is moved into it and a turn runs. Dropbox refuses the first uploads.
    private static Task MovedBeforeListing(bool folder) => Check.All([.. new[] { false, true }.Select(online => new Check("online-only " + online, async () =>
    {
        await using var f = await SyncedPair.Synced(File, New + "/x");
        var to = folder ? "N/A/f" : "N/f";
        await Watched(f, to, online, async () =>
        {
            var range = await SyncAgain(f, New, OneSidePolicy.RespectDeletes);
            if (folder) { Directory.Move(f.At(Old), f.At("N/A")); await f.Observe(new(Old, null), f.Seen("N/A"), f.Seen(to)); }
            else { System.IO.File.Move(f.At(File), f.At(to)); await f.Observe(new(File, null), f.Seen(to)); }
            await f.Turns();
            var early = string.Join(", ", f.sent);
            Check.Require(await f.InDropbox(File) != null, "The moved file was deleted in Dropbox while its new parent waits: " + early);
            await Listed(f, range);
            await UploadRefused(f, to);
            await Finished(f, to);
            Console.WriteLine($"{(folder ? "Folder" : "File")} moved, turn [{early}], new parent listed; online-only {online}: {string.Join(", ", f.sent)}");
            Check.Require(await f.InDropbox(File) == null && (await f.InDropbox(Old) == null) == folder, "The old name stayed in Dropbox");
        });
    }))]);

    // Dropbox is busy at the move; when the new folder syncs again, it also refuses the first uploads.
    private static Task FileMovedThenMoveWaitsThenFolderSyncsAgainThenOldFolderDeleted() => Check.All([..
        from again in new[] { Old, New }
        from oneSide in new[] { OneSidePolicy.RespectDeletes, OneSidePolicy.KeepEverything }
        from listedFirst in new[] { false, true }
        from online in new[] { false, true }
        where !online || oneSide == OneSidePolicy.RespectDeletes
        let name = $"{again} syncs again with {oneSide}, listed before the deletion {listedFirst}, online-only {online}"
        select new Check(name, async () =>
        {
            await using var f = await SyncedPair.Synced(File, New + "/x");
            await f.HoldClock();
            const string to = "N/f";
            await Watched(f, to, online, async () =>
            {
                Refuse(f, false);
                f.cloud.Faults.Add(new(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.RateLimited));
                System.IO.File.Move(f.At(File), f.At(to));
                await f.Observe(new(File, null), f.Seen(to));
                await f.BusyTurns();
                await f.RequireSent([], File);
                await f.NamedWaitPasses(File);
                Refuse(f, again == New);
                var range = await SyncAgain(f, again, oneSide);
                if (listedFirst) await Listed(f, range);
                Directory.Delete(f.At(Old)); await f.Observe(new LocalSeen(Old, null)); await f.Turns();
                if (!listedFirst) await Listed(f, range);
                if (again == New) await UploadRefused(f, to);
                await Finished(f, to);
                Console.WriteLine($"File moved, move waits, {name}: {string.Join(", ", f.sent)}");
                // Sync again of the old folder brings back what Dropbox still has there; that of the new one leaves the deletion to run.
                Check.Require(await f.InDropbox(File) != null == (again == Old), "The old name is wrong in Dropbox: " + string.Join(", ", f.sent));
            });
        })]);

    // Files are deleted, or moved into a folder that waits for its listing: one question for the turn, whatever their number.
    private static async Task Cost()
    {
        foreach (var moved in new[] { false, true })
        {
            foreach (var files in new[] { 50, 500 })
            {
                int statements = 0, questions = 0, turns = 0;
                await TraceOpened(sql => { Interlocked.Increment(ref statements); if (sql.StartsWith("SELECT k.value FROM json_each", StringComparison.Ordinal)) Interlocked.Increment(ref questions); }, async () =>
                {
                    await using var f = await SyncedPair.Synced([.. Enumerable.Range(0, files).Select(i => "A/" + i), New + "/x"]);
                    await SyncAgain(f, New, OneSidePolicy.RespectDeletes);
                    foreach (var i in Enumerable.Range(0, files)) if (moved) System.IO.File.Move(f.At("A/" + i), f.At("N/" + i)); else System.IO.File.Delete(f.At("A/" + i));
                    await f.Observe([.. Enumerable.Range(0, files).SelectMany(i => moved ? new LocalSeen[] { new("A/" + i, null), f.Seen("N/" + i) } : [new("A/" + i, null)])]);
                    Interlocked.Exchange(ref statements, 0); Interlocked.Exchange(ref questions, 0);
                    f.AfterTurn = () =>
                    {
                        turns++;
                        // What the turn refused has its next try by the real clock: it never comes due here, however slow the PC is. What the turn left stays due.
                        Store.SettingsFileChecks.Raw(f.db, $"UPDATE item SET next_try={long.MaxValue} WHERE dirty=1 AND tries>0");
                        return Task.CompletedTask;
                    };
                    await f.Turns();
                    Console.WriteLine($"{files} files {(moved ? "moved into a waiting folder" : "deleted")}: {f.sent.Count} sent, {Volatile.Read(ref statements)} statements, {Volatile.Read(ref questions)} of them the question, {turns} turns");
                    Check.Require(turns == 1 && Volatile.Read(ref questions) == 1, $"Not one turn with one question: {Volatile.Read(ref questions)} questions in {turns} turns, {files} files");
                    Check.Require(f.sent.Count == (moved ? 0 : files), "Not exactly the deleted files were deleted in Dropbox: " + f.sent.Count);
                    if (!moved) return;
                    var tries = await f.db.Observed.SubtreeAsync(f.pair.Id, PathNames.Key(Old), default).Where(r => r.Path != Old).Select(r => r.Tries).ToArrayAsync();
                    Check.Require(tries.Length == files && tries.All(n => n == 1), $"Not every moved file was refused exactly once: {tries.Count(n => n == 1)} of {files}, with [{string.Join(", ", tries.Distinct())}] tries");
                });
            }
        }
    }

    /// <summary>The folder is left out and synced again, as two Saves write it.</summary>
    internal static async Task<FirstSyncRange> SyncAgain(SyncedPair f, string folder, OneSidePolicy oneSide, FirstRunPolicy differs = FirstRunPolicy.NewestWins)
    {
        var since = DateTimeOffset.UtcNow; var range = new FirstSyncRange(folder, differs, oneSide, since); var key = PathNames.Key(folder);
        Task Save(PairRules rules, RangeEffect effect) => f.db.Pairs.SaveRulesAsync<int>(f.pair.Id, null, (_, _, _) => (rules, [effect], 0), default);
        await Save(new([new(folder, Kept.Both, since)], []), new(key, BaseClear.Unclean, false));
        f.TimePasses(TimeSpan.FromTicks(1)); // Each save of the settings needs a time of its own.
        await Save(new([], []) { FirstSyncs = [range] }, new(key, oneSide == OneSidePolicy.RespectDeletes ? BaseClear.None : BaseClear.All, true));
        return range;
    }

    /// <summary>The listing of the range on both sides, as the pair's turn makes it.</summary>
    internal static async Task Listed(SyncedPair f, FirstSyncRange range, Func<ILocalObserver, ILocalObserver>? through = null)
    {
        var log = new RepairChecks.Log(); var pair = f.db.Pairs.Find(f.pair.Id)!;
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, f.db.Observed, log);
        await f.db.Pairs.BeginFirstSyncAsync(pair.Id, PathNames.Key(range.Path), default);
        var result = await Repair.RunAsync(pair, through?.Invoke(volume) ?? volume, f.db.Observed, f.cloud, range.OneSide == OneSidePolicy.RespectDeletes, range.Path, log, default);
        Check.Require(result is { LocalComplete: true, RemoteComplete: true }, "The range was not listed");
        await f.db.Pairs.MarkScannedAsync(pair.Id, range, default);
    }

    private static void Refuse(SyncedPair f, bool uploads) => ((Account)(object)f.Writer!).Refuses = uploads;

    // The upload or the move to the new name has failed three times, so whatever waited one try for it has been decided again meanwhile.
    private static Task UploadRefused(SyncedPair f, string to) => Check.Within("the uploads are refused", async ct =>
    {
        while (f.Row(to) is not { Tries: > 2 } && f.Row(File) is not { Tries: > 2 } && f.Row(Old) is not { Tries: > 2 }) { ct.ThrowIfCancellationRequested(); await Turns(f, to); }
        Refuse(f, false);
    }, default, () => string.Join(", ", f.sent));

    // Turns run until nothing is due any more, now or at a next try.
    private static Task Finished(SyncedPair f, string to) => Check.Within("the move is finished", async ct =>
    {
        do { ct.ThrowIfCancellationRequested(); await Turns(f, to); } while (await f.db.Observed.NextDueAsync(f.pair.Id, ct) != null);
        Check.Require(!f.sent.Any(s => s.StartsWith(nameof(Op.DeleteLocal), StringComparison.Ordinal)), "Something went to the bin: " + string.Join(", ", f.sent));
        Check.Require((await f.InDropbox(to))?.Size == Bytes.Length && System.IO.File.ReadAllBytes(f.At(to)).SequenceEqual(Bytes), "The moved file is not on both sides: " + string.Join(", ", f.sent));
    }, default, () => string.Join(", ", f.sent));

    // Before the turns the PC's changes by the ones before are seen, as the change journal tells them: a folder made for a download, and a file
    // whose content was fetched.
    private static async Task Turns(SyncedPair f, string to)
    {
        await f.Observe(Directory.Exists(f.At(Old)) ? [f.Seen(Old), f.Seen(to)] : [f.Seen(to)]);
        await f.Turns();
        await Task.Yield();
        f.TimePasses(f.cloud.RetryAfter);
    }

    /// <summary>Runs the check on an account that says after each deletion whether the moved file is still in it; with online the PC holds the file without its content.</summary>
    private static async Task Watched(SyncedPair f, string to, bool online, Func<Task> check)
    {
        await Run(f, to, online, check);
        Check.Require(!((Account)(object)f.Writer!).Lost, "The moved file was deleted in Dropbox before it was there under its new name: " + string.Join(", ", f.sent));
    }

    private static async Task Run(SyncedPair f, string to, bool online, Func<Task> check)
    {
        var writer = DispatchProxy.Create<IRemoteWriter, Account>(); var reader = DispatchProxy.Create<IRemoteReader, Account>();
        foreach (var account in new[] { (Account)(object)writer, (Account)(object)reader }) { account.Pair = f; account.To = to; }
        (f.Writer, f.Reader) = (writer, reader);
        if (!online) { await check(); return; }
        if (!PlaceholdersChecks.RegistrationAvailable(f.pair.LocalRoot, nameof(MovedIntoRangeCheck))) return;
        var log = new RepairChecks.Log(line => { if (line.Contains(nameof(RecordKind.Failed), StringComparison.Ordinal)) Console.WriteLine("Fetch: " + line); });
        var actor = new Actor(f.pair, () => new(f.pair), f.db.Observed, f.db.Base, Convergence.PcUser.Device(), reader, writer, SettingsParser.Load(), log, TimeProvider.System, () => { });
        CloudFiles.Register(f.pair);
        try
        {
            var key = CloudFiles.CfConnectSyncRoot(f.pair.LocalRoot, (request, path, version, at, length) =>
                actor.FetchAsync(request, Path.GetRelativePath(f.pair.LocalRoot, path).Replace(Path.DirectorySeparatorChar, '/'), version, at, length, default).GetAwaiter().GetResult(), _ => { }, log);
            try
            {
                var remote = f.Row(File)!.Remote!;
                using (var handle = LocalWrites.Hold(f.At(File), LocalNative.ReadData | LocalNative.WriteData | LocalNative.MarkAccess, f.Row(File)!.Local))
                    CloudFiles.CfConvertToPlaceholder(handle, (remote.Rev!, remote.Hash!, remote.Size), dehydrate: true);
                await f.Observe(f.Seen(File));
                var row = f.Row(File)!;
                Check.Require(LocalFacts.IsPointer(row.Local), "The file is not online-only");
                await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
                await check();
            }
            finally { CloudFiles.CfDisconnectSyncRoot(key); }
        }
        finally { CloudFiles.Unregister(f.pair.Id); }
    }

    /// <summary>The account; it gives a version by its revision, as Dropbox does, also when no file has it any more.</summary>
    public class Account : DispatchProxy
    {
        internal SyncedPair Pair = null!;
        internal string To = "";
        internal bool Lost;
        /// <summary>Every upload and every move is refused.</summary>
        internal bool Refuses = true;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IRemoteReader.DownloadAsync)) return Task.FromResult(Pair.cloud.OpenRevision((string)args![1]!));
            if (Refuses && args is [IReadOnlyList<UploadItem> or IReadOnlyList<MoveItem>, ..])
                return Task.FromResult<IReadOnlyList<WriteResult>>([.. ((IEnumerable<object>)args[0]!).Select(_ => new WriteResult(Outcome.Permanent, null, nameof(TextKey.FailDropboxNoPermission), null))]);
            var result = method.Invoke(Pair.cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
            return method.Name == nameof(IRemoteWriter.DeleteAsync) ? Kept((Task<IReadOnlyList<WriteResult>>)result!) : result;
        }
        private async Task<IReadOnlyList<WriteResult>> Kept(Task<IReadOnlyList<WriteResult>> deletion)
        {
            var answer = await deletion;
            if (await Pair.InDropbox(File) == null && await Pair.InDropbox(To) == null) Lost = true;
            return answer;
        }
    }
}
