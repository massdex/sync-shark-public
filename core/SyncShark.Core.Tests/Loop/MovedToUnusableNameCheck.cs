using SyncShark.Cases.Tests.Convergence;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced item is moved in Dropbox to a name this PC cannot use: its PC copy stays exactly as long as Dropbox has the item under that name.</summary>
internal static class MovedToUnusableNameCheck
{
    private const string Bad = "N/f:";

    public static Task Run() => Check.All([
        .. from folder in new[] { false, true } from closed in new[] { false, true } select new Check($"renamed, then deleted; folder {folder}, app closed {closed}", () => RenamedThenDeleted(folder, closed)),
        .. from folder in new[] { false, true } from first in new[] { false, true } from closed in new[] { false, true } from end in Enum.GetValues<End>()
           select new Check($"moved out, old folder deleted; folder {folder}, move refused first {first}, app closed {closed}, then {end}", () => MovedOutThenOldFolderDeleted(folder, first, closed, end)),
        .. from nested in new[] { false, true } from first in new[] { false, true }
           select new Check($"moved out, a file takes the old folder's name; left-out item in a subfolder {nested}, move refused first {first}", () => FileTakesFolderWithLeftOut(nested, first)),
        new(nameof(MoveInUseThenOldFolderDeleted), MoveInUseThenOldFolderDeleted),
        new(nameof(RefusedFolderThenOldParentDeleted), RefusedFolderThenOldParentDeleted),
        .. from folder in new[] { false, true } select new Check($"kept file deleted on the PC; folder {folder}", () => KeptFileDeletedOnPc(folder))]);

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

    // The old folder has a left-out item, so it stays: only what was synced and did not change goes to the bin.
    private static async Task FileTakesFolderWithLeftOut(bool nested, bool first)
    {
        const string folder = "A/d", sub = folder + "/sub", moved = folder + "/m";
        var leftOut = (nested ? sub : folder) + "/out";
        string[] unchanged = [folder + "/same", sub + "/same"], edited = [folder + "/edited", sub + "/edited"], changed = [.. edited, folder + "/new", sub + "/new"];
        static byte[] Synced(string path) => System.Text.Encoding.UTF8.GetBytes(path);
        static byte[] Changed(string path) => Synced(path + " changed");
        await using var f = await SyncedPair.Synced(Synced, [moved, leftOut, "N/z", .. unchanged, .. edited]);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await f.Exclude(leftOut);
        void Move() => f.cloud.User.Move("/Parent/" + moved, "/Parent/" + Bad);
        if (first) { await InDropbox(f, Move); await f.Settled(); }
        foreach (var path in changed) File.WriteAllBytes(f.At(path), Changed(path));
        await f.Observe([.. changed.Select(f.Seen)]);
        await InDropbox(f, () => { if (!first) Move(); f.cloud.User.Delete("/Parent/" + folder); f.cloud.User.Create("/Parent/" + folder, [4]); });
        await f.Turns();
        var sent = string.Join(", ", f.sent);
        foreach (var path in changed) Check.Require(File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual(Changed(path)), $"{path} did not stay on the PC: {sent}");
        foreach (var path in new[] { moved, leftOut }) Check.Require(File.Exists(f.At(path)), $"Gone from the PC: {path}; {sent}");
        var bin = new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).ToArray();
        Check.Require(bin.Order().SequenceEqual(unchanged.Select(p => VersionLedger.Id(Synced(p))).Order()), "The bin does not hold exactly unchanged files: " + sent);
        Check.Require(f.Row(folder)?.LastError == nameof(TextKey.FailKindDiffers) && Notice(f, moved), $"The folder's notice is {f.Row(folder)?.LastError}, that of the moved file {f.Row(moved)?.LastError}");
        Check.Require(await f.InDropbox(folder) is { IsFolder: false, Size: 1 }, "Dropbox's file did not stay: " + sent);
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

    private static async Task RefusedFolderThenOldParentDeleted()
    {
        await using var f = await SyncedPair.Synced("A/d/", "B/");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        await f.Publish(f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = IgnoreRule.Defaults }, default));
        var id = f.Row("A/d")!.Local!.FileId;
        File.WriteAllText(f.At("A/d/desktop.ini"), "ignored");
        await f.Observe(f.Seen("A/d/desktop.ini"));
        await f.Denied("B", (uint)System.Security.AccessControl.FileSystemRights.CreateDirectories, async () =>
        {
            await InDropbox(f, () => f.cloud.User.Move("/Parent/A/d", "/Parent/B/d"));
            await f.Turns();
            Check.Require(f.Row("A/d")?.LastError != null && !Notice(f, "A/d"), "The usable destination was not refused for access");
            await InDropbox(f, () => f.cloud.User.Delete("/Parent/A"));
            await f.Turns();
            Check.Require(File.Exists(f.At("A/d/desktop.ini")) && !Path.Exists(f.At("B/d")), "The refused move lost its old folder: " + string.Join(", ", f.sent));
            var waits = await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).ToDictionaryAsync(d => d.Key, d => d.NextTryMs);
            Check.Require(waits[PathNames.Key("A/d")] == waits[PathNames.Key("B/d")], "The two names did not wait together");
        });
        await f.Settled();
        Check.Require(!Path.Exists(f.At("A")) && f.Seen("B/d").Facts?.FileId == id && File.ReadAllText(f.At("B/d/desktop.ini")) == "ignored",
            "The original folder and its ignored file did not move together: " + string.Join(", ", f.sent));
    }

    // Moved out to a name this PC cannot use, old folder deleted in Dropbox: the kept copy waits on the PC. The user deletes
    // that kept file here; the emptied old folder does not stay waiting for its item.
    private static async Task KeptFileDeletedOnPc(bool folder)
    {
        const string kept = "A/s/d/f";
        await using var f = await SyncedPair.Synced(kept, "A/s/x", "A/y", "N/z");
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var old = folder ? "A/s/d" : kept;
        await InDropbox(f, () => { f.cloud.User.Move("/Parent/" + old, "/Parent/" + Bad); f.cloud.User.Delete("/Parent/A"); });
        await f.Settled();
        Check.Require(File.Exists(f.At(kept)) && Notice(f, old), "The kept copy was not kept: " + string.Join(", ", f.sent));
        File.Delete(f.At(kept));
        await f.Observe(new LocalSeen(kept, null));
        await f.Settled();
        Check.Require(!Path.Exists(f.At("A")) && f.Row("A") == null && f.Row(old) == null, "The emptied old folder or its row stayed: " + string.Join(", ", f.sent));
        Check.Require(await f.InDropbox(Bad) != null, "Dropbox's copy under the unusable name went");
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
