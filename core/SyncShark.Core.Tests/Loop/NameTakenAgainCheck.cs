using System.Reflection;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using static SyncShark.Core.Tests.Harness.SqlTrace;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A first sync with Respect deletes is scanned and still open: what the user makes under a name that was just given up stays on the PC and goes to Dropbox, and a deletion made in Dropbox is still followed.</summary>
internal static class NameTakenAgainCheck
{
    private const string Item = "D/x", Moved = "D/prev/x", Keep = "D/keep";
    private static readonly byte[] Old = [1], Other = [2, 3];

    /// <summary>When the item under the old name is seen: while its deletion or move in Dropbox is not recorded yet, after a restart, or after a stop between that and its record.</summary>
    private enum Seen { WhileDeleting, AfterRestart, AfterStop }

    public static Task Run() => Check.All([
        ..from whole in new[] { true, false }
          from scan in new[] { false, true }
          from moved in new[] { true, false }
          from same in new[] { true, false }
          from seen in Enum.GetValues<Seen>()
          select new Check($"{(whole ? "whole pair" : "one folder")}, name from the {(scan ? "scan" : "report")}, {(moved ? "moved" : "deleted")}, {(same ? "same" : "other")} bytes, seen {seen}", () => TakenAgain(whole, scan, moved, same ? Old : Other, seen)),
        ..from moved in new[] { true, false } select new Check($"folder {(moved ? "moved" : "deleted")}", () => FolderTakenAgain(moved)),
        ..from moved in new[] { true, false } from seen in new[] { Seen.WhileDeleting, Seen.AfterRestart }
          select new Check($"older file in a folder {(moved ? "moved" : "deleted")}, seen {seen}", () => OlderFileTakenAgain(moved, seen)),
        new(nameof(OnlyRecorded), OnlyRecorded),
        ..from whole in new[] { true, false } from inUse in new[] { false, true } select new Check($"deleted in Dropbox before the scan, whole pair {whole}, in use {inUse}", () => DeletedBeforeScan(whole, inUse)),
        ..from whole in new[] { true, false } from synced in new[] { true, false } select new Check($"deleted in Dropbox after the scan, whole pair {whole}, synced {synced}", () => DeletedAfterScan(whole, synced)),
        new(nameof(Cost), Cost)]);

    private static async Task TakenAgain(bool whole, bool scan, bool moved, byte[] bytes, Seen seen)
    {
        await using var f = await SyncedPair.Synced(scan ? [Keep] : [Keep, Item]);
        if (scan)
        {
            f.cloud.User.Create("/Parent/" + Item, Old); f.cloud.User.Delete("/Parent/" + Item);
            File.WriteAllBytes(f.At(Item), Old);
            File.SetLastWriteTimeUtc(f.At(Item), DateTime.UtcNow); // Made after that deletion, so it goes to Dropbox; Windows stamps a write by a coarser clock.
        }
        await Open(f, whole, scan ? [Item] : []);
        await f.Turns();
        Check.Require(f.Row(Item) is { Base: not null } && await f.InDropbox(Item) != null, "The file is not synced: " + string.Join(", ", f.sent));
        f.sent.Clear();

        if (moved) { Directory.CreateDirectory(f.At("D/prev")); File.Move(f.At(Item), f.At(Moved)); } else File.Delete(f.At(Item));
        await f.Observe([new(Item, null), .. moved ? new[] { f.Seen("D/prev"), f.Seen(Moved) } : []]);
        File.WriteAllBytes(f.At(Item), bytes);
        if (seen == Seen.AfterStop) await f.StopAfter(moved ? "MoveRemote " + Moved : "DeleteRemote " + Item);
        else
        {
            AfterDelete(f, async () => { if (!scan) await f.ObserveDropbox(); if (seen == Seen.WhileDeleting) await f.Observe(f.Seen(Item)); });
            await f.Turns();
            f.Writer = null;
        }
        if (seen != Seen.WhileDeleting) { await f.Reopen(); await f.Observe(f.Seen(Item)); await f.Turns(); }
        await RequireBoth(f, Item, bytes);
        if (moved) await RequireBoth(f, Moved, Old);
    }

    private static async Task FolderTakenAgain(bool moved)
    {
        await using var f = await SyncedPair.Synced(Keep, "D/F/x");
        await Open(f, true); await f.Turns(); f.sent.Clear();
        if (moved) Directory.Move(f.At("D/F"), f.At("D/G")); else Directory.Delete(f.At("D/F"), true);
        await f.Observe([new("D/F", null), .. moved ? new[] { f.Seen("D/G"), f.Seen("D/G/x") } : []]);
        Directory.CreateDirectory(f.At("D/F")); File.WriteAllBytes(f.At("D/F/x"), Old);
        AfterDelete(f, async () => { await f.ObserveDropbox(); await f.Observe(f.Seen("D/F"), f.Seen("D/F/x")); });
        await f.Turns();
        await RequireBoth(f, "D/F/x", Old);
        if (moved) await RequireBoth(f, "D/G/x", Old);
    }

    // The folder is moved or deleted in Dropbox and Dropbox reports that before the result is recorded. The user then makes it again with a copy of the same,
    // older file. The names on the list stand for a file the scan found deleted, too: it goes with its folder.
    private static async Task OlderFileTakenAgain(bool moved, Seen seen)
    {
        const string known = "D/F/x", earlier = "D/F/earlier";
        await using var f = await SyncedPair.Synced(Keep, known);
        f.cloud.User.Create("/Parent/" + earlier, Old); f.cloud.User.Delete("/Parent/" + earlier);
        await Open(f, true, earlier); await f.Turns(); f.sent.Clear();
        var time = DateTime.UtcNow.AddDays(-1); // Older than each deletion, so the list alone decides.
        if (moved) Directory.Move(f.At("D/F"), f.At("D/G")); else Directory.Delete(f.At("D/F"), true);
        await f.Observe([new("D/F", null), .. moved ? new[] { f.Seen("D/G"), f.Seen("D/G/x") } : []]);
        LocalSeen[] Again()
        {
            Directory.CreateDirectory(f.At("D/F"));
            foreach (var path in new[] { known, earlier }) { File.WriteAllBytes(f.At(path), Old); File.SetLastWriteTimeUtc(f.At(path), time); }
            return [f.Seen("D/F"), f.Seen(known), f.Seen(earlier)];
        }
        AfterDelete(f, async () => { await f.ObserveDropbox(); if (seen == Seen.WhileDeleting) await f.Observe(Again()); });
        await f.Turns();
        f.Writer = null;
        if (seen == Seen.AfterRestart) { await f.Reopen(); await f.Observe(Again()); await f.Turns(); }
        foreach (var path in new[] { known, earlier }) await RequireBoth(f, path, Old);
        if (moved) await RequireBoth(f, "D/G/x", Old);
    }

    // A folder that is only recorded as synced says nothing about what the scan found deleted in it.
    private static async Task OnlyRecorded()
    {
        await using var f = await SyncedPair.Synced(Keep);
        f.cloud.User.Create("/Parent/" + Item, Old); f.cloud.User.Delete("/Parent/" + Item);
        await Open(f, true, Item);
        var folder = f.Row("D")!;
        await f.db.Base.RecordAsync(f.pair.Id, [new(folder, RecordKind.Synced, folder.Local, folder.Remote, null, null, 0)], default);
        Check.Require(await f.db.Observed.IsDeletedNameAsync(f.pair.Id, PathNames.Key(Item), default), "A folder recorded as synced took the deleted name below it off the list");
    }

    // The file was on the PC at the scan; a program that has it open puts the decision off, and the deletion still counts afterwards.
    private static async Task DeletedBeforeScan(bool whole, bool inUse)
    {
        await using var f = await SyncedPair.Synced(Keep);
        File.WriteAllBytes(f.At(Item), Old);
        f.cloud.User.Create("/Parent/" + Item, Old); f.cloud.User.Delete("/Parent/" + Item);
        await Open(f, whole, Item);
        if (inUse)
        {
            using (File.Open(f.At(Item), FileMode.Open, FileAccess.Read, FileShare.None)) await f.Turns();
            Check.Require(f.sent.Count == 0 && f.Row(Item) is { Tries: > 0 }, "The open file was decided: " + string.Join(", ", f.sent));
        }
        await RequireRecycled(f);
    }

    // The deletion of a file that both sides had, before or after the two were compared.
    private static async Task DeletedAfterScan(bool whole, bool synced)
    {
        await using var f = await SyncedPair.Synced(Keep);
        await Open(f, whole); await f.Turns();
        File.WriteAllBytes(f.At(Item), Old); await f.Observe(f.Seen(Item));
        if (synced) await f.Turns(); else { f.cloud.User.Create("/Parent/" + Item, Old); await f.ObserveDropbox(); }
        Check.Require(f.Row(Item) is { Local: not null, Remote: not null } row && row.Base != null == synced, "The file is not ready");
        f.sent.Clear();
        f.cloud.User.Delete("/Parent/" + Item); await f.ObserveDropbox();
        await RequireRecycled(f);
    }

    // A turn takes the names it settles off the list by one statement, whatever the number of files.
    private static async Task Cost()
    {
        var asked = new List<int>();
        foreach (var files in new[] { 50, 500 })
        {
            int statements = 0, names = 0;
            await TraceOpened(sql => { Interlocked.Increment(ref statements); if (sql.StartsWith("DELETE FROM first_sync_deleted", StringComparison.Ordinal)) Interlocked.Increment(ref names); }, async () =>
            {
                string[] items = [.. Enumerable.Range(0, files).Select(i => "D/" + i)];
                await using var f = await SyncedPair.Synced(items);
                await Open(f, true); await f.Turns(); f.sent.Clear();
                foreach (var item in items) File.WriteAllBytes(f.At(item), Other);
                await f.Observe([.. items.Select(f.Seen)]);
                Interlocked.Exchange(ref statements, 0); Interlocked.Exchange(ref names, 0);
                await f.Turns();
                Console.WriteLine($"{files} changed files in an open first sync: {f.sent.Count} sent, {Volatile.Read(ref statements)} statements, {Volatile.Read(ref names)} of them for the deleted names");
                asked.Add(names);
                await f.RequireSent([.. items.Select(item => "Upload " + item)]);
            });
        }
        Check.Require(asked is [1, 1], "Not one statement of a turn was for the deleted names: " + string.Join(", ", asked));
    }

    /// <summary>Scans the first sync, which then stays open; these names come from Dropbox's deleted files.</summary>
    private static async Task Open(SyncedPair f, bool whole, params string[] deleted)
    {
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var range = new FirstSyncRange(whole ? "" : "D", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, whole ? null : DateTimeOffset.UtcNow.AddHours(-1));
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { FirstSyncs = [range] }, default);
        await MovedIntoRangeCheck.Listed(f, range);
        foreach (var name in deleted) Check.Require(await f.db.Observed.IsDeletedNameAsync(f.pair.Id, PathNames.Key(name), default), "The scan did not find the deletion of " + name);
    }

    private static void AfterDelete(SyncedPair f, Func<Task> then)
    {
        f.Writer = DispatchProxy.Create<IRemoteWriter, Account>();
        ((Account)(object)f.Writer).Cloud = f.cloud; ((Account)(object)f.Writer).Deleted = then;
    }

    private static async Task RequireBoth(SyncedPair f, string path, byte[] bytes)
    {
        var bin = new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Count();
        using var hash = f.cloud.NewHash(); hash.Append(bytes);
        Check.Require(File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual(bytes) && (await f.InDropbox(path))?.Hash == hash.Finish() && bin == 0,
            $"{path} is not on both sides: on the PC {File.Exists(f.At(path))}, in Dropbox {await f.InDropbox(path)}, {bin} files in the recovery folder; {string.Join(", ", f.sent)}");
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: true }], "The first sync did not stay open");
    }

    private static async Task RequireRecycled(SyncedPair f)
    {
        var end = DateTime.UtcNow + Check.HangLimit;
        while (f.sent.Count == 0) { Check.Require(DateTime.UtcNow < end, "Nothing was decided"); await Task.Yield(); await f.Turns(); }
        await f.RequireSent(["DeleteLocal " + Item]);
        Check.Require(!File.Exists(f.At(Item)) && await f.InDropbox(Item) == null, "The deleted file came back");
        Check.Require(new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual([VersionLedger.Id(Old)]), "The recovery folder does not hold the file");
    }

    /// <summary>The account; something happens after each deletion or move it made and before the app hears of it.</summary>
    public class Account : DispatchProxy
    {
        internal IRemoteWriter Cloud = null!;
        internal Func<Task> Deleted = null!;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var result = method!.Invoke(Cloud, BindingFlags.DoNotWrapExceptions, null, args, null);
            return method.Name is nameof(IRemoteWriter.DeleteAsync) or nameof(IRemoteWriter.MoveAsync) ? Answered((Task<IReadOnlyList<WriteResult>>)result!) : result;
        }
        private async Task<IReadOnlyList<WriteResult>> Answered(Task<IReadOnlyList<WriteResult>> made)
        {
            var answer = await made;
            await Deleted();
            return answer;
        }
    }
}
