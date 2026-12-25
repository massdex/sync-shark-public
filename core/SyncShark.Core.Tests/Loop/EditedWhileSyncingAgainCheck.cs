using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A first sync is scanned and still open: who wins decides what the scan found different, and an edit made afterwards is an ordinary change.</summary>
internal static class EditedWhileSyncingAgainCheck
{
    private const string File = "A/f", Other = "A/x";
    private static readonly byte[] Old = [1], New = [2, 3], Later = [4, 5, 6];

    public static Task Run() => Check.All([
        ..from whole in new[] { true, false }
          from differs in Enum.GetValues<FirstRunPolicy>()
          from onPc in new[] { true, false }
          from hours in new[] { -1, 1 }
          from again in new[] { false, true }
          select new Check($"{(whole ? "whole pair" : "one folder")}, {differs}, edited {(onPc ? "on the PC" : "in Dropbox")} after the scan, {hours} h, scanned again {again}", () => AfterTheScan(whole, differs, onPc, hours, again)),
        ..from whole in new[] { true, false } from differs in Enum.GetValues<FirstRunPolicy>() from hours in new[] { -1, 0, 1 }
          select new Check($"{(whole ? "whole pair" : "one folder")}, {differs}, edited on both sides after the scan, Dropbox {hours} h", () => BothAfterTheScan(whole, differs, hours)),
        ..from whole in new[] { true, false } from differs in Enum.GetValues<FirstRunPolicy>() from onPc in new[] { true, false } from hours in new[] { -1, 0, 1 } from sameSize in new[] { false, true }
          where !(onPc && sameSize && hours == 0) // One size and one time: nothing tells of such an edit.
          select new Check($"{(whole ? "whole pair" : "one folder")}, {differs}, edited {(onPc ? "on the PC" : "in Dropbox")} before the scan, {hours} h, same size {sameSize}", () => BeforeTheScan(whole, differs, onPc, hours, sameSize)),
        new(nameof(Cost), Cost)]);

    // One side was edited: its version goes to the other side without a notice, also when its time is older.
    private static async Task AfterTheScan(bool whole, FirstRunPolicy differs, bool onPc, int hours, bool again)
    {
        await using var f = await Start();
        var range = await Range(f, whole, differs);
        await MovedIntoRangeCheck.Listed(f, range);
        await Edit(f, onPc, New, hours); await Observe(f);
        if (again) await MovedIntoRangeCheck.Listed(f, range); // As a phone does at every start.
        var held = await Revisions(f);
        await f.Turns();
        await Result(f, held, onPc, New, null);
    }

    // Both sides were edited: a conflict like any other, whoever wins the first sync.
    private static async Task BothAfterTheScan(bool whole, FirstRunPolicy differs, int hours)
    {
        await using var f = await Start();
        await MovedIntoRangeCheck.Listed(f, await Range(f, whole, differs));
        await Edit(f, true, New, 0); await Edit(f, false, Later, hours); await Observe(f);
        var held = await Revisions(f);
        await f.Turns();
        await Result(f, held, hours < 0, hours < 0 ? New : Later, hours < 0 ? TextKey.InfoNewestPcWon : hours == 0 ? TextKey.InfoTieRemoteWon : TextKey.InfoNewestRemoteWon);
        if (hours >= 0) Check.Require(Bin(f).Contains(VersionLedger.Id(New)), "The version of the PC is not in the recovery folder");
    }

    // Respect deletes keeps the records of the folder, so the scan sees which side was edited. Who wins decides all the same, and the next edit is an ordinary one.
    private static async Task BeforeTheScan(bool whole, FirstRunPolicy differs, bool onPc, int hours, bool sameSize)
    {
        await using var f = await Start();
        var range = await Range(f, whole, differs);
        var edited = sameSize ? new byte[] { 9 } : New;
        await Edit(f, onPc, edited, hours);
        await MovedIntoRangeCheck.Listed(f, range);
        var held = await Revisions(f);
        await f.Turns();
        // A first sync takes one size and one second for the same, so the scan found nothing different; the record still tells of the edit.
        if (sameSize && hours == 0) { await Result(f, held, false, edited, null); return; }
        var pcWins = differs == FirstRunPolicy.LocalWins || differs == FirstRunPolicy.NewestWins && hours != 0 && onPc == hours > 0;
        TextKey? note = differs != FirstRunPolicy.NewestWins ? null : hours == 0 ? TextKey.InfoTieRemoteWon : pcWins ? TextKey.InfoNewestPcWon : TextKey.InfoNewestRemoteWon;
        await Result(f, held, pcWins, pcWins == onPc ? edited : Old, note);
        if (!pcWins && onPc) Check.Require(Bin(f).SequenceEqual([VersionLedger.Id(edited)]), "The version of the PC is not in the recovery folder");
        await Edit(f, pcWins != onPc, Later, -2); await Observe(f);
        held = await Revisions(f);
        await f.Turns();
        await Result(f, held, pcWins != onPc, Later, null);
    }

    /// <summary>Outside a first sync, on a device whose clock is behind Dropbox's: its later edit wins, is sent with Dropbox's time and leaves nothing to do.</summary>
    internal static async Task SlowClock()
    {
        await using var f = await SyncedPair.Synced(File);
        var behind = TimeSpan.FromSeconds(68);
        f.cloud.Clock = (behind, TimeSpan.FromSeconds(1));
        var edited = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(-1).ToUnixTimeSeconds());
        System.IO.File.WriteAllBytes(f.At(File), New);
        System.IO.File.SetLastWriteTimeUtc(f.At(File), edited.UtcDateTime);
        f.cloud.User.Edit("/Parent/" + File, Later, edited.AddSeconds(30).ToUnixTimeSeconds());
        await Observe(f);
        await f.Turns();
        await f.RequireSent(["Upload " + File]);
        var held = (await f.InDropbox(File))!;
        using var hash = f.cloud.NewHash(); hash.Append(New);
        Check.Require(held.Hash == hash.Finish() && held.Modified == (edited + behind).ToUnixTimeSeconds(), $"Dropbox holds {held}");
        await Observe(f);
        await f.Turns();
        await f.RequireSent([]);
    }

    private static async Task<SyncedPair> Start()
    {
        var f = await SyncedPair.Synced(File, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        // Synced a day ago, so an edit can be older or newer and still lies in the past.
        await Edit(f, true, Old, 0); await Edit(f, false, Old, 0); await Observe(f);
        var row = f.Row(File)!;
        await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        return f;
    }

    private static async Task<FirstSyncRange> Range(SyncedPair f, bool whole, FirstRunPolicy differs)
    {
        if (!whole) return await MovedIntoRangeCheck.SyncAgain(f, "A", OneSidePolicy.RespectDeletes, differs);
        var range = new FirstSyncRange("", differs, OneSidePolicy.RespectDeletes);
        await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { FirstSyncs = [range] }, default);
        return range;
    }

    // The time of the edit counts from the time both sides had, a day before the other file was made.
    private static async Task Edit(SyncedPair f, bool onPc, byte[] bytes, int hours)
    {
        var modified = DateTimeOffset.FromUnixTimeSeconds((await f.InDropbox(Other))!.Modified).AddDays(-1).AddHours(hours);
        if (!onPc) { f.cloud.User.Edit("/Parent/" + File, bytes, modified.ToUnixTimeSeconds()); return; }
        System.IO.File.WriteAllBytes(f.At(File), bytes);
        System.IO.File.SetLastWriteTimeUtc(f.At(File), modified.UtcDateTime);
    }

    private static async Task Observe(SyncedPair f) { await f.Observe(f.Seen(File)); await f.ObserveDropbox(); }

    // Every version of the file that Dropbox has, the one that may lose included.
    private static async Task<string[]> Revisions(SyncedPair f)
    {
        var id = (await f.InDropbox(File))!.Id;
        return [.. f.cloud.History.Where(v => v.Id == id).Select(v => v.Rev!)];
    }

    private static async Task Result(SyncedPair f, string[] held, bool upload, byte[] bytes, TextKey? note)
    {
        var row = f.Row(File)!; var found = SavedNotice.Read(row.LastError).Reason;
        using var hash = f.cloud.NewHash(); hash.Append(bytes);
        Check.Require(System.IO.File.ReadAllBytes(f.At(File)).SequenceEqual(bytes) && (await f.InDropbox(File))!.Hash == hash.Finish(), $"Not the expected version on both sides: {string.Join(", ", f.sent)}, notice {found}");
        Check.Require((found ?? "") == (note?.ToString() ?? ""), $"The notice is {found} instead of {note}");
        Check.Require(held.Length > 0 && held.All(rev => f.cloud.History.Any(v => v.Rev == rev)), "Dropbox lost a version of the file");
        await f.RequireSent([(upload ? "Upload " : "Download ") + File], Other);
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: true }], "The first sync did not stay open");
    }

    private static IEnumerable<string> Bin(SyncedPair f) => new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin);

    // The scan of a folder whose files were edited before it, and the turn that decides them.
    private static async Task Cost()
    {
        await SyncedPair.AtTwoSizes("A", async (f, files, statements) =>
        {
            var range = await MovedIntoRangeCheck.SyncAgain(f, "A", OneSidePolicy.RespectDeletes, FirstRunPolicy.LocalWins);
            foreach (var i in Enumerable.Range(0, files)) System.IO.File.WriteAllBytes(f.At("A/" + i), New);
            statements();
            await MovedIntoRangeCheck.Listed(f, range);
            var scan = statements();
            await f.Turns();
            Console.WriteLine($"{files} files edited before the scan: scan {scan} statements, turn {statements()}, {f.sent.Count} sent");
            await f.RequireSent([.. Enumerable.Range(0, files).Select(i => "Upload A/" + i)]);
        });
    }
}
