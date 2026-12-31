using SyncShark.Cases.Tests.Convergence;
using System.Reflection;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder that syncs again and whose scan is over: what happens before that first sync ends, edits of copied files included; and a folder deleted while a move out of it waits.</summary>
internal static class SyncAgainCheck
{
    private const string Item = "item";

    public static Task Run() => Check.All([.. new Func<Task>[] { PcFileWins, PcFolderWins, DropboxFolderWins, DropboxFileWins, DeletedOnPc, DeletedInDropbox, MovedOutFirst, MovedOutTogether, EditedWhileTakenApart, FilledWhileTakenApart, TakenApart, KeptOnPcThenEdited, KeptInDropboxThenEdited, NewOnPcThenEdited, NewInDropboxThenEdited }
        .Select(check => new Check(check.Method.Name, check))]);

    // A file against a folder: the app ends after the loser was removed and before that is recorded. The winner has not changed since it was synced.
    private static Task PcFileWins() => Interrupted(FirstRunPolicy.LocalWins, false);
    private static Task PcFolderWins() => Interrupted(FirstRunPolicy.LocalWins, true);
    private static Task DropboxFolderWins() => Interrupted(FirstRunPolicy.DropboxWins, true);
    private static Task DropboxFileWins() => Interrupted(FirstRunPolicy.DropboxWins, false);

    // The losing side made the other kind of the item: before the scan who wins decides, after it the change is an ordinary one and goes to the other side.
    private static Task Interrupted(FirstRunPolicy wins, bool folder) => Check.All([.. new[] { false, true }.Select(scanned => new Check("made after the scan " + scanned, async () =>
    {
        const string item = "D/" + Item;
        await using var f = await SyncedPair.Synced(folder ? item + "/" : item);
        var range = await MovedIntoRangeCheck.SyncAgain(f, "D", OneSidePolicy.RespectDeletes, wins);
        if (scanned) await MovedIntoRangeCheck.Listed(f, range);
        var pcWins = wins == FirstRunPolicy.LocalWins;
        if (pcWins)
        {
            f.cloud.User.Delete("/Parent/" + item);
            if (folder) f.cloud.User.Create("/Parent/" + item, [2]); else f.cloud.User.CreateFolder("/Parent/" + item);
        }
        else if (folder) { Directory.Delete(f.At(item)); File.WriteAllBytes(f.At(item), [2]); } else { File.Delete(f.At(item)); Directory.CreateDirectory(f.At(item)); }
        if (scanned) { await f.Observe(f.Seen(item)); await f.ObserveDropbox(); } else await MovedIntoRangeCheck.Listed(f, range);
        await f.StopAfter((pcWins != scanned ? "DeleteRemote " : "DeleteLocal ") + item);
        await f.Observe(f.Seen(item));
        await f.Turns();
        var left = folder != scanned;
        Check.Require((left ? Directory.Exists(f.At(item)) : File.Exists(f.At(item))) && (await f.InDropbox(item))?.IsFolder == left,
            $"The winner was removed after a stop: PC={f.Seen(item).Facts}, Dropbox={await f.InDropbox(item)}; {string.Join(", ", f.sent)}");
    }))]);

    private static Task DeletedOnPc() => Deleted(async f => { Directory.Delete(f.At("Big"), true); await f.Observe(new LocalSeen("Big", null)); }, "DeleteRemote Big");
    private static Task DeletedInDropbox() => Deleted(async f => { f.cloud.User.Delete("/Parent/Big"); await f.ObserveDropbox(); }, "DeleteLocal Big");

    // A synced folder is deleted: one deletion on the other side, whatever it held.
    private static async Task Deleted(Func<SyncedPair, Task> delete, string effect)
    {
        var requests = new List<string>();
        await SyncedPair.AtTwoSizes("Big", async (f, files, statements) =>
        {
            await f.Range(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything);
            await delete(f);
            var writer = DispatchProxy.Create<IRemoteWriter, CountedWriter>(); var counted = (CountedWriter)(object)writer;
            counted.Account = f.cloud; f.Writer = writer;
            statements();
            await f.Turns();
            Console.WriteLine($"{effect} of {files} files: {f.sent.Count} deletions, {counted.Requests} write requests with {counted.Items} items, {statements()} statements");
            requests.Add(counted.Requests + "/" + counted.Items);
            Check.Require(await f.InDropbox("Big") == null && !Directory.Exists(f.At("Big")), "The deleted folder is still there");
            await f.RequireSent([effect]);
        });
        Check.Require(requests.Distinct().Count() == 1, "The requests grew with the files of the folder: " + string.Join(", ", requests));
    }

    // The bin takes the deleted folder apart, and while it copies the first file the user edits the other one: that edit stays on the PC.
    private static async Task EditedWhileTakenApart()
    {
        await using var f = await SyncedPair.Synced("Big/a", "Big/b");
        await f.Range(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything);
        string? taken = null, edited = null;
        f.Files = new TestDoubles.BinInOtherStorage(Convergence.PcUser.Device(), path => { if (taken != null) return; taken = path; edited = path == "Big/a" ? "Big/b" : "Big/a"; File.WriteAllBytes(f.At(edited), [2, 3]); });
        f.cloud.User.Delete("/Parent/Big"); await f.ObserveDropbox();
        await f.Turns();
        Check.Require(taken != null && edited != null && !File.Exists(f.At(taken)) && File.Exists(f.At(edited)) && File.ReadAllBytes(f.At(edited)) is [2, 3],
            $"The edit of {edited} went into the bin unsent, or {taken} stayed: {string.Join(", ", f.sent)}");
    }

    // The deleted folder holds no file, and while the bin takes it, or the folder inside it, a file comes in: it stays and syncs as a new one.
    private static async Task FilledWhileTakenApart()
    {
        foreach (var filled in new[] { "Big", "Big/Sub" })
        {
            await using var f = await SyncedPair.Synced("Big/Sub/");
            await f.Range(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything);
            var late = filled + "/late"; var taken = false;
            f.Files = new TestDoubles.BinInOtherStorage(Convergence.PcUser.Device(), path => { if (taken || path != filled) return; taken = true; File.WriteAllBytes(f.At(late), [2, 3]); });
            f.cloud.User.Delete("/Parent/Big"); await f.ObserveDropbox();
            await f.HoldClock(); // The next try comes only after the PC has told of the new file, as the app waits for its journal.
            await f.Turns();
            Check.Require(taken && File.Exists(f.At(late)), $"The file that came into {filled} went into the bin unsent: {string.Join(", ", f.sent)}");
            await f.Observe(f.Seen("Big/Sub"), f.Seen(late)); // The inner folder may have gone before the outer one was filled.
            await Check.Within("nothing is due", async ct =>
            {
                while (await f.db.Observed.NextDueAsync(f.pair.Id, ct) is not (null or long.MaxValue))
                {
                    f.TimePasses(f.cloud.RetryAfter);
                    await f.Turns();
                    ct.ThrowIfCancellationRequested();
                }
            }, state: () => "Something is still due: " + string.Join(", ",
                DueBatch.Read(f.db, f.pair.Id, long.MaxValue - 1, f.TurnSize, default).Batch.Rows.Select(row => row.Path)));
            Check.Require(File.ReadAllBytes(f.At(late)) is [2, 3] && await f.InDropbox(late) is { Size: 2 }, $"The file that came into {filled} did not sync: {string.Join(", ", f.sent)}");
        }
    }

    // Without an edit such a bin still gets all of the deleted folder, an ignored file and a folder inside included.
    private static async Task TakenApart()
    {
        await using var f = await SyncedPair.Synced("Big/a", "Big/Sub/b");
        await f.Range(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything);
        f.Files = new TestDoubles.BinInOtherStorage(Convergence.PcUser.Device(f.pc.OwnBin));
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = IgnoreRule.Defaults }, default);
        File.WriteAllText(f.At("Big/~$lock"), "ignored"); await f.Observe(f.Seen("Big/~$lock")); // Without the rule it is a new file, and stays.
        f.cloud.User.Delete("/Parent/Big"); await f.ObserveDropbox();
        await f.Turns();
        Check.Require(!Directory.Exists(f.At("Big")) && await f.InDropbox("Big") == null, "The deleted folder is still there: " + string.Join(", ", f.sent));
        var kept = new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).ToArray();
        Check.Require(kept.Count(v => v == VersionLedger.Id([1])) == 2 && kept.Contains(VersionLedger.Id("ignored"u8.ToArray())),
            "The bin cannot give back every file of the deleted folder: " + string.Join(", ", kept));
    }

    private static Task MovedOutFirst() => MovedOut(false);
    private static Task MovedOutTogether() => MovedOut(true);

    // A file is moved out of a folder that is then deleted, and Dropbox makes the move wait: the folder in Dropbox still holds the file until then.
    private static async Task MovedOut(bool together)
    {
        await using var f = await SyncedPair.Synced("A/f");
        await f.HoldClock();
        var original = (await f.InDropbox("A/f"))!;
        f.cloud.Faults.Add(new(nameof(IRemoteWriter.MoveAsync), 0, 1, FaultKind.RateLimited));
        File.Move(f.At("A/f"), f.At("moved")); var moved = f.Seen("moved");
        if (!together)
        {
            await f.Observe(new("A/f", null), moved);
            await f.BusyTurns();
        }
        Directory.Delete(f.At("A"));
        await f.Observe(new("A/f", null), moved, new("A", null));
        await f.BusyTurns();
        Check.Require(await f.InDropbox("A/f") == original, "The waiting file was deleted in Dropbox with its old folder: " + string.Join(", ", f.sent));
        await f.NamedWaitPasses("A/f");
        await f.Turns();
        Check.Require(await f.InDropbox("moved") != null, "The move was not tried again after its wait: " + string.Join(", ", f.sent));
        var end = DateTime.UtcNow + Check.HangLimit;
        while (await f.InDropbox("A") != null)
        {
            Check.Require(DateTime.UtcNow < end, "The old folder was not deleted: " + string.Join(", ", f.sent));
            f.TimePasses(f.cloud.RetryAfter);
            await f.Turns();
        }
        Check.Require((await f.InDropbox("moved"))!.Id == original.Id, "The moved file lost its history in Dropbox");
    }

    private static Task KeptOnPcThenEdited() => EditedAfterCopy(FirstRunPolicy.LocalWins, OneSidePolicy.CopyOnly, true);
    private static Task KeptInDropboxThenEdited() => EditedAfterCopy(FirstRunPolicy.DropboxWins, OneSidePolicy.CopyOnly, false);
    private static Task NewOnPcThenEdited() => EditedAfterCopy(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, true);
    private static Task NewInDropboxThenEdited() => EditedAfterCopy(FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, false);

    // A file is copied to the side that lacked it, and before that first sync ends it is edited on either side: the edit is what both sides hold.
    // The same when the app was closed after the copy; it then finds the edit by listing both sides.
    private static async Task EditedAfterCopy(FirstRunPolicy wins, OneSidePolicy oneSide, bool fromPc)
    {
        foreach (var onPc in new[] { true, false })
            foreach (var closed in new[] { false, true })
            {
                await using var f = await SyncedPair.Synced();
                await f.Range(wins, oneSide);
                var made = DateTimeOffset.UtcNow.AddHours(-1); // Newest wins compares whole seconds: the edit is clearly later.
                if (fromPc) { File.WriteAllBytes(f.At(Item), [1]); File.SetLastWriteTimeUtc(f.At(Item), made.UtcDateTime); await f.Observe(f.Seen(Item)); }
                else { f.cloud.User.Create("/Parent/" + Item, [1], made.ToUnixTimeSeconds()); await f.ObserveDropbox(); }
                await f.Turns();
                await f.RequireSent([(fromPc ? "Upload " : "Download ") + Item], Item);
                if (closed) await f.Reopen();
                if (onPc) File.WriteAllBytes(f.At(Item), [2, 3]); else f.cloud.User.Edit("/Parent/" + Item, [2, 3]);
                if (closed) await UnreadIdentityCheck.Listed(f); else if (onPc) await f.Observe(f.Seen(Item)); else await f.ObserveDropbox();
                Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs.Count == 1, "The first sync ended before the edit was decided");
                await f.Turns();
                Check.Require(File.ReadAllBytes(f.At(Item)) is [2, 3] && await f.InDropbox(Item) is { Size: 2 },
                    $"The edit {(onPc ? "on the PC" : "in Dropbox")} {(closed ? "after a restart " : "")}was lost: PC={f.Seen(Item).Facts}, Dropbox={await f.InDropbox(Item)}; {string.Join(", ", f.sent)}");
            }
    }

    /// <summary>The account, with each write request and its items counted.</summary>
    public class CountedWriter : DispatchProxy
    {
        internal IRemoteWriter Account = null!;
        internal int Requests, Items;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (args is [System.Collections.ICollection items, ..]) { Requests++; Items += items.Count; }
            return method!.Invoke(Account, BindingFlags.DoNotWrapExceptions, null, args, null);
        }
    }
}
