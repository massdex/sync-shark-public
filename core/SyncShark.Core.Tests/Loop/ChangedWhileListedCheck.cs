using SyncShark.Core.LocalFeed;

namespace SyncShark.Core.Tests.Loop;

/// <summary>The user renames or deletes a folder while a scan lists it: Windows allows both, and Dropbox then holds what the PC holds.</summary>
internal static class ChangedWhileListedCheck
{
    private const string Folder = "A", Other = "C/x";
    // More names than one read of a folder brings (4 KB, and a name takes more than 100 bytes), so the scan still has to read on after the change.
    private static readonly string[] Files = [.. Enumerable.Range(0, 100).Select(i => Folder + "/" + i)];

    // The scan does not come to B any more and still comes to D, so it finds the files of D under both names.
    public static Task Run() => Check.All([.. new[] { "B", "D", null }.Select(name => new Check(name == null ? "deleted" : "renamed to " + name, () => Changed(name)))]);

    private static async Task Changed(string? name)
    {
        await using var f = await SyncedPair.Synced([.. Files, Other]);
        var original = await Ids(f, Folder);
        // The change history is read from where it stood before the scan, as after every scan.
        await f.Journal(observed => observed(), () => Scan(f, name).GetAwaiter().GetResult());
        await f.Settled();
        if (name == null)
            Check.Require(f.sent.Count != 0 && f.sent.All(s => s.StartsWith("DeleteRemote " + Folder, StringComparison.Ordinal)), "Not just the deleted folder went: " + string.Join(", ", f.sent));
        else
        {
            await f.RequireSent(["MoveRemote " + name]);
            Check.Require((await Ids(f, name)).SequenceEqual(original) && Directory.GetFiles(f.At(name)).Length == Files.Length, "A file of the renamed folder is not on both sides with its history");
        }
        Check.Require(await f.InDropbox(Folder) == null && !Path.Exists(f.At(Folder)), "The old name came back");
        Check.Require(await f.InDropbox(Other) != null && File.Exists(f.At(Other)), "Another file went");
    }

    // The scan of the pair's PC folder; the folder changes once its first file is read.
    private static async Task Scan(SyncedPair f, string? name)
    {
        await using var session = await f.db.Observed.OpenRepairAsync(f.pair.Id, false, null, default);
        var found = new HashSet<string>();
        await foreach (var batch in LocalWalk.WalkAsync(f.pair.LocalRoot, f.pair.Roots!, session.Scope, null, default, settings: SettingsParser.Load() with { StoreBatchRows = 1 }))
        {
            await session.AddLocalAsync([.. batch.Seen, .. batch.Unread], default);
            found.UnionWith(batch.Seen.Select(s => s.Path));
            if (!batch.Seen.Any(s => s.Path == Files[0])) continue;
            if (name == null) Directory.Delete(f.At(Folder), true); else Directory.Move(f.At(Folder), f.At(name));
        }
        Check.Require(name == null || found.IsSupersetOf(Files), "The scan lost files of the folder that was renamed under it");
        await session.MergeAsync(true, false, default);
    }

    private static async Task<string?[]> Ids(SyncedPair f, string folder) => await Task.WhenAll(Files.Select(async path => (await f.InDropbox(folder + path[Folder.Length..]))?.Id));
}
