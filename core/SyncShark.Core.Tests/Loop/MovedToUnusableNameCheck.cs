using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced item is moved in Dropbox to a name this PC cannot use: its PC copy stays exactly as long as Dropbox has the item under that name.</summary>
internal static class MovedToUnusableNameCheck
{
    private const string Bad = "N/f:";

    public static Task Run() => Check.All([
        .. from folder in new[] { false, true } from closed in new[] { false, true } select new Check($"renamed, then deleted; folder {folder}, app closed {closed}", () => RenamedThenDeleted(folder, closed)),
        .. from folder in new[] { false, true } from first in new[] { false, true } from closed in new[] { false, true } from end in Enum.GetValues<End>()
           select new Check($"moved out, old folder deleted; folder {folder}, move refused first {first}, app closed {closed}, then {end}", () => MovedOutThenOldFolderDeleted(folder, first, closed, end)),
        new(nameof(MoveInUseThenOldFolderDeleted), MoveInUseThenOldFolderDeleted)]);

    private enum End { Deleted, Renamed }

    private static async Task RenamedThenDeleted(bool folder, bool closed)
    {
        await using var f = await SyncedPair.Synced("A/d/f", "A/x");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var old = folder ? "A/d" : "A/d/f"; var bad = old + ":";
        await InDropbox(f, () => f.cloud.User.Move("/Parent/" + old, "/Parent/" + bad)); await f.Settled();
        Check.Require(File.Exists(f.At("A/d/f")) && Notice(f, old), "The refused rename has no notice or took the PC copy: " + string.Join(", ", f.sent));
        await f.RequireSent([], bad);
        if (closed) await f.Reopen();
        await InDropbox(f, () => f.cloud.User.Delete("/Parent/" + bad)); await f.Settled();
        await f.RequireSent(["DeleteLocal " + old], "A/x");
        Check.Require(!Path.Exists(f.At(old)) && f.Row(old) == null && File.Exists(f.At("A/x")), "The PC copy or its notice stayed");
        RequireInBin(f, 1);
    }

    private static async Task MovedOutThenOldFolderDeleted(bool folder, bool first, bool closed, End end)
    {
        await using var f = await SyncedPair.Synced("A/s/d/f", "A/s/x", "A/y", "N/z");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var old = folder ? "A/s/d" : "A/s/d/f"; var original = (await f.InDropbox("A/s/d/f"))!;
        void Move() => f.cloud.User.Move("/Parent/" + old, "/Parent/" + Bad);
        if (first) { await InDropbox(f, Move); await f.Settled(); if (closed) await f.Reopen(); await InDropbox(f, () => f.cloud.User.Delete("/Parent/A")); }
        else await InDropbox(f, () => { Move(); f.cloud.User.Delete("/Parent/A"); });
        await f.Settled();
        Check.Require(File.Exists(f.At("A/s/d/f")) && Notice(f, old), "The PC copy went although Dropbox has the file under its new name: " + string.Join(", ", f.sent));
        Check.Require(!File.Exists(f.At("A/s/x")) && !File.Exists(f.At("A/y")) && await f.InDropbox("A") == null, "The rest of the old folder stayed, or came back to Dropbox: " + string.Join(", ", f.sent));
        RequireInBin(f, 2);
        if (closed) await f.Reopen();
        if (end == End.Deleted) await InDropbox(f, () => f.cloud.User.Delete("/Parent/" + Bad));
        else await InDropbox(f, () => f.cloud.User.Move("/Parent/" + Bad, "/Parent/N/good"));
        await f.Settled();
        Check.Require(!Path.Exists(f.At("A")) && f.Row("A") == null && f.Row(old) == null && await f.InDropbox("A") == null, "The old folder or its notice stayed: " + string.Join(", ", f.sent));
        if (end == End.Deleted) RequireInBin(f, 3);
        else Check.Require(File.Exists(f.At(folder ? "N/good/f" : "N/good")) && (await f.InDropbox(folder ? "N/good/f" : "N/good"))?.Id == original.Id, "The usable name did not finish the move: " + string.Join(", ", f.sent));
    }

    // The new name is a good one and only the PC file is in use: the old folder waits for the move as well.
    private static async Task MoveInUseThenOldFolderDeleted()
    {
        await using var f = await SyncedPair.Synced("A/f", "A/x", "N/z");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        using (File.Open(f.At("A/f"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await InDropbox(f, () => { f.cloud.User.Move("/Parent/A/f", "/Parent/N/f"); f.cloud.User.Delete("/Parent/A"); });
            await f.Turns();
        }
        await f.Settled();
        Check.Require(File.Exists(f.At("N/f")) && !Path.Exists(f.At("A")), "The move did not finish: " + string.Join(", ", f.sent));
        RequireInBin(f, 1);
    }

    private static Task InDropbox(SyncedPair f, Action change) { change(); return f.ObserveDropbox(); }
    private static bool Notice(SyncedPair f, string path) => SavedNotice.Read(f.db.Pairs.VisibleNotice(f.pair.Id, path)?.LastError).Reason == nameof(TextKey.FailNameForbidden);
    // Every file of the fixture has the same content, so the bin tells how many went.
    private static void RequireInBin(SyncedPair f, int files)
    {
        var kept = new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Count(v => v == VersionLedger.Id([1]));
        Check.Require(kept == files, $"The recovery bin has {kept} files, not {files}: {string.Join(", ", f.sent)}");
    }
}
