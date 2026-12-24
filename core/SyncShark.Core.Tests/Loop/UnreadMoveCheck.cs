using System.Security.AccessControl;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A synced folder or file is moved to a place that cannot be read: what was at its old place is not deleted in Dropbox, whatever happens there.</summary>
internal static class UnreadMoveCheck
{
    private const string File = "A/f";

    public static Task Run() => Check.All([.. new Func<Task>[] { MovedUnlisted, MovedUnreadable, MovedBelowNew, MovedAppClosed, UnreadBeforeMove, ParentDeleted, OldNameTaken, OldNameTakenAppClosed, NumberKept, NumberKeptByRepair, FileUnreadable, NoNewPlace }
        .Select(check => new Check(check.Method.Name, check))]);

    private static Task MovedUnlisted() => Moved("B", (uint)FileSystemRights.ListDirectory);
    private static Task MovedUnreadable() => Moved("B", TestDoubles.AclFixture.MetadataAccess);
    private static Task MovedBelowNew() => Moved("N/B", (uint)FileSystemRights.ListDirectory, "CreateRemoteFolder N");

    // A synced folder is moved and cannot be read at its new place: the old one is not deleted, and is moved once the new one was listed.
    private static async Task Moved(string target, uint denied, params string[] unread)
    {
        await using var f = await SyncedPair.Synced(File);
        var original = await f.InDropbox(File);
        byte[]? rights = null;
        await f.Journal(async observed =>
        {
            try { await observed(); await f.Turns(); await f.RequireSent(unread, File); }
            finally { TestDoubles.AclFixture.Restore(f.At(target), rights!); }
            await observed(); await f.Turns();
        }, () => rights = MoveAndDeny(f, target, denied));
        await f.RequireSent(["MoveRemote " + target]);
        await RequireMoved(f, target, original);
    }

    // The folder is unread already before the move, and unread again at its new place.
    private static async Task UnreadBeforeMove()
    {
        await using var f = await SyncedPair.Synced(File);
        var original = await f.InDropbox(File);
        byte[]? open = null, unlisted = null;
        await f.Journal(async observed =>
        {
            try
            {
                await observed();
                Check.Require(f.Row("A")!.Local is { Size: -1, FileId: not 0 }, "The folder was not observed as unread before the move");
                TestDoubles.AclFixture.Restore(f.At("A"), unlisted!); // Without its attributes it could not be moved; it still cannot be listed.
                await observed();
                Directory.Move(f.At("A"), f.At("B"));
                await observed(); await f.Turns(); await f.RequireSent([], File);
            }
            finally { TestDoubles.AclFixture.Restore(f.At(Directory.Exists(f.At("B")) ? "B" : "A"), open!); }
            await observed(); await f.Turns();
        }, () =>
        {
            open = TestDoubles.AclFixture.Deny(f.At("A"), (uint)FileSystemRights.ListDirectory);
            unlisted = TestDoubles.AclFixture.Deny(f.At("A"), TestDoubles.AclFixture.MetadataAccess);
        });
        await f.RequireSent(["MoveRemote B"]);
        await RequireMoved(f, "B", original);
    }

    // A folder goes out of its parent to a place that cannot be read, and the parent is deleted: the parent stays in Dropbox with what it
    // still holds there. The new place is a new name, or the name of another synced folder that is gone.
    private static async Task ParentDeleted()
    {
        foreach (var known in new[] { false, true })
        {
            await using var f = await SyncedPair.Synced(known ? ["P/A/f", "X/g"] : ["P/A/f"]);
            var original = (await f.InDropbox("P/A/f"))!;
            byte[]? rights = null;
            await f.Journal(async observed =>
            {
                try
                {
                    await observed(); await f.Turns();
                    Check.Require((await f.InDropbox("P/A/f"))?.Id == original.Id, "The moved file was deleted in Dropbox with the old parent: " + string.Join(", ", f.sent));
                }
                finally { TestDoubles.AclFixture.Restore(f.At("X"), rights!); }
                await observed(); await f.Turns();
            }, () =>
            {
                if (known) Directory.Delete(f.At("X"), true);
                Directory.Move(f.At("P/A"), f.At("X")); Directory.Delete(f.At("P"));
                rights = TestDoubles.AclFixture.Deny(f.At("X"), (uint)FileSystemRights.ListDirectory);
            });
            Check.Require((await f.InDropbox("X/f"))?.Id == original.Id, "The moved file lost its history in Dropbox: " + string.Join(", ", f.sent));
        }
    }

    // The same while the app was closed: a whole Repair finds the folder at its new place.
    private static async Task MovedAppClosed()
    {
        await using var f = await SyncedPair.Synced(File);
        var original = await f.InDropbox(File);
        var rights = MoveAndDeny(f, "B", (uint)FileSystemRights.ListDirectory);
        try { await UnreadIdentityCheck.Listed(f); await f.Turns(); await f.RequireSent([], File); }
        finally { TestDoubles.AclFixture.Restore(f.At("B"), rights); }
        await UnreadIdentityCheck.Listed(f); await f.Turns();
        await f.RequireSent(["MoveRemote B"]);
        await RequireMoved(f, "B", original);
    }

    // Another folder or a file takes the old name, before or after the move is observed: what the moved folder held is still not deleted.
    private static async Task OldNameTaken()
    {
        foreach (var folder in new[] { true, false })
            foreach (var afterMove in new[] { false, true })
            {
                await using var f = await SyncedPair.Synced(File);
                var original = await f.InDropbox(File);
                byte[]? rights = null;
                await f.Journal(async observed =>
                {
                    try
                    {
                        if (afterMove) { await observed(); await f.Turns(); await f.RequireSent([], File); TakeOldName(f, folder); }
                        await observed(); await f.Turns(); await f.RequireSent([], File);
                    }
                    finally { TestDoubles.AclFixture.Restore(f.At("B"), rights!); }
                    await observed(); await f.Turns();
                }, () => { rights = MoveAndDeny(f, "B", (uint)FileSystemRights.ListDirectory); if (!afterMove) TakeOldName(f, folder); });
                await RequireFileMoved(f, original);
            }
    }

    private static async Task OldNameTakenAppClosed()
    {
        foreach (var folder in new[] { true, false })
        {
            await using var f = await SyncedPair.Synced(File);
            var original = await f.InDropbox(File);
            var rights = MoveAndDeny(f, "B", (uint)FileSystemRights.ListDirectory); TakeOldName(f, folder);
            try { await UnreadIdentityCheck.Listed(f); await f.Turns(); await f.RequireSent([], File); }
            finally { TestDoubles.AclFixture.Restore(f.At("B"), rights); }
            await UnreadIdentityCheck.Listed(f); await f.Turns();
            await RequireFileMoved(f, original);
        }
    }

    internal static void TakeOldName(SyncedPair f, bool folder)
    {
        if (folder) Directory.CreateDirectory(f.At("A")); else System.IO.File.WriteAllBytes(f.At("A"), [2]);
    }

    private static async Task RequireFileMoved(SyncedPair f, RemoteFacts? original) =>
        Check.Require((await f.InDropbox("B/f"))?.Id == original!.Id, "The file did not keep its history in Dropbox: " + string.Join(", ", f.sent));

    // A later look at the moved folder does not even give its number: the old place is still not deleted.
    private static Task NumberKept() => NumberKept(f => f.Observe(new LocalSeen("B", LocalFacts.Unread(true))));
    private static Task NumberKeptByRepair() => NumberKept(async f =>
    {
        await using var session = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, null, default);
        await session.AddLocalAsync([new("B", LocalFacts.Unread(true))], default);
        await session.MergeAsync(true, false, default);
    });

    private static async Task NumberKept(Func<SyncedPair, Task> look)
    {
        await using var f = await SyncedPair.Synced(File);
        var number = f.Row("A")!.Local!.FileId;
        Directory.Move(f.At("A"), f.At("B"));
        await f.Observe(new("A", null), new("B", LocalFacts.Unread(true, listedId: number)));
        await look(f);
        await f.Turns();
        await f.RequireSent([], File);
    }

    // A file is moved, its old folder stays or is deleted, and the file cannot be read at its new place until later.
    private static async Task FileUnreadable()
    {
        foreach (var parentDeleted in new[] { false, true })
        {
            await using var f = await SyncedPair.Synced(File);
            var original = await f.InDropbox(File);
            var number = f.Row(File)!.Local!.FileId;
            System.IO.File.Move(f.At(File), f.At("g"));
            if (parentDeleted) Directory.Delete(f.At("A"));
            // Told to the store as the reader tells it: the change journal names a file nobody may look at only to an administrator.
            await f.Observe([new(File, null), .. parentDeleted ? [new LocalSeen("A", null)] : Array.Empty<LocalSeen>(), new("g", LocalFacts.Unread(false) with { FileId = number })]);
            await f.Denied("g", TestDoubles.AclFixture.MetadataAccess, async () =>
            {
                await f.Turns();
                Check.Require(f.Row("g")!.Local is { IsFolder: false, Size: -1, FileId: not 0 }, "The moved file was not observed as unread");
                await f.RequireSent([], File);
            });
            await f.Observe(f.Seen("g")); await f.Turns();
            Check.Require((await f.InDropbox("g"))?.Id == original!.Id && await f.InDropbox(File) == null, "The file did not keep its history in Dropbox: " + string.Join(", ", f.sent));
            Check.Require(f.Row("g") is { Local: not null, Base: not null }, "The moved file is not settled on both sides");
            if (!parentDeleted) await f.RequireSent(["MoveRemote g"], "A");
        }
    }

    // Only an unread item of the same kind whose number is known can be the one that left. Any other holds no deletion back.
    private static async Task NoNewPlace()
    {
        foreach (var (path, folder) in new[] { ("A", true), ("g", false) })
            foreach (var known in new[] { true, false })
            {
                await using var f = await SyncedPair.Synced(File, "g");
                var row = f.Row(path)!; var number = known ? row.Local!.FileId : 0;
                await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Synced, row.Local! with { FileId = number }, row.Remote, null, null, 0)], default);
                if (folder) Directory.Delete(f.At(path), true); else System.IO.File.Delete(f.At(path));
                await f.Observe(new(path, null), new("B", LocalFacts.Unread(known ? !folder : folder, listedId: number)));
                await f.Turns();
                Check.Require(await f.InDropbox(path) == null, $"The deletion of {path} was held back by an unread item {(known ? "of the other kind" : "without a number")}");
            }
    }

    private static byte[] MoveAndDeny(SyncedPair f, string target, uint mask)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(f.At(target))!);
        Directory.Move(f.At("A"), f.At(target));
        return TestDoubles.AclFixture.Deny(f.At(target), mask);
    }

    private static async Task RequireMoved(SyncedPair f, string target, RemoteFacts? original)
    {
        Check.Require(await f.InDropbox(target + "/f") is { } now && now.Id == original!.Id && await f.InDropbox("A") == null, "The file did not keep its history in Dropbox");
        Check.Require(f.Row(target + "/f") is { Local: not null, Base: not null }, "The moved file is not settled on both sides");
    }
}
