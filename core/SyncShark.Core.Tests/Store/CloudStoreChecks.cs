using SyncShark.Core.Decide;
using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>The Windows cloud attributes of an item through reopening, records, lists and moves.</summary>
internal static class CloudStoreChecks
{
    internal static async Task CloudStore(string root)
    {
        var path = Path.Combine(root, "cloud.db");
        var pair = new PairDef("cloud", "Cloud", root, "", "dropbox", "account", new([], [], FirstSyncs: [new FirstSyncRange("",FirstRunPolicy.NewestWins,OneSidePolicy.RespectDeletes,Scanned:true)]), null, null);
        var p = pair.Id;
        var resident = new LocalFacts(false, 11, 20, 30);
        var pointer = resident with { Cloud = FileAttributes.ReparsePoint | FileAttributes.Offline };
        var remote = new RemoteFacts(false, "file", "rev", "hash", 20, 1);
        await using (var fresh = await Db.OpenAsync(path, default))
        {
            await fresh.Pairs.AddAsync(pair, default);
            await Local(fresh, p, "file", pointer);
            Check.Require((await Row(fresh, p, "file"))?.Local == pointer, "Fresh store lost cloud attributes");
            using var c = fresh.Connect();
            using var cmd = c.Connection.CreateCommand();
            cmd.CommandText = "DROP INDEX item_online_only";
            cmd.ExecuteNonQuery();
        }
        await using (var existing = await Db.OpenAsync(path, default))
        {
            using var c = existing.Connect();
            using var cmd = c.Cmd(SqlKey.OnlineOnlyList, ("p", p),("after",""));
            cmd.CommandText = "EXPLAIN QUERY PLAN " + cmd.CommandText;
            using (var plan = cmd.ExecuteReader())
                Check.Require(plan.Read() && plan.GetString(3).Contains("SEARCH item USING INDEX item_online_only (pair_id=? AND key>?)", StringComparison.Ordinal) && !plan.Read(),
                    "Online-only list must seek the candidate index in key order on an upgraded store");
            cmd.Parameters.Clear();
            cmd.CommandText = "UPDATE item SET local_cloud=0";
            cmd.ExecuteNonQuery();
        }
        await using var db = await Db.OpenAsync(path, default);
        StoreLookupChecks.LookupPlans(db, p);
        var original = (await Row(db, p, "file"))!;
        Check.Require(original.Local == resident, "Reopening changed existing PC facts");
        var o = db.Observed;
        await o.ApplyLocalAsync(p, [new("file", pointer)], new(1, 2), default);
        await o.ApplyRemoteAsync(p, [], "remote-page", default);
        await o.ForgetLocalCursorAsync(p, default);
        Check.Require(await o.LocalCursorAsync(p, default) == null && await o.RemoteCursorAsync(p, default) == "remote-page", "Forgot the wrong cursor");
        await db.Base.RecordAsync(p, [new(original, RecordKind.Synced, resident, remote, null, null, 0)], default);
        var current = (await Row(db, p, "file"))!;
        Check.Require(current.Local == pointer && await o.NextDueAsync(p, default) <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "Stale receipt overwrote a cloud-only change");
        var pushed = resident with { Cloud = LocalFacts.Unpinned };
        await db.Base.RecordAsync(p, [new(current, RecordKind.Synced, pushed, remote, null, null, 0, Again: true)], default);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().Local == pushed, "Representation work did not stay due");
        await using (var repair = await o.OpenRepairAsync(p, false, current.Key, default))
        {
            await repair.AddLocalAsync([new("file", pointer)], default);
            await repair.MergeAsync(true, false, default);
        }
        var folder = pushed with { IsFolder = true };
        await Local(db, p, "dir", folder);
        await Local(db, p, "dir/kept", folder with { Cloud = LocalFacts.Pinned });
        await Local(db, p, "unbased", pushed with { FileId = 13 });
        await Local(db, p, "plain", resident);
        Check.Require(await o.PinnedAncestorAsync(p, PathNames.Key("dir/kept/file"), default) == false &&
            await o.PinnedAncestorAsync(p, PathNames.Key("dir/kept"), default) == true &&
            await o.PinnedAncestorAsync(p, PathNames.Key("dir2/file"), default) == null, "Nearest folder pin did not respect path boundaries");
        var exclusions = new Exclusion[] { new("file"), new("unobserved") };
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = exclusions }, default);
        var listed = new List<string>();
        await foreach (var row in o.OnlineOnlyListAsync(p, default)) listed.Add(row.Path);
        Check.Require(listed.SequenceEqual(["dir", "file", "unbased"]), "List omitted a since-excluded row or returned unrelated rows");
        var restore = new List<ItemRow>();
        await foreach (var row in db.Base.RestoreRowsAsync(p, default)) restore.Add(row);
        Check.Require(restore.Count == 1 && restore[0].Path == "file" && restore[0].Local == pointer && restore[0].Base?.RemoteRev == remote.Rev,
            "Restore lost staged cloud facts or selected an unbased file or folder");
        using (var c = db.Connect())
        {
            // Restoration reads only the online-only candidates, never every row of the pair.
            using var plan = c.Connection.CreateCommand();
            plan.CommandText = "EXPLAIN QUERY PLAN " + Sql.Get(SqlKey.RestoreRows);
            plan.Parameters.AddWithValue("$p", p);
            using var steps = plan.ExecuteReader();
            var detail = new List<string>();
            while (steps.Read()) detail.Add(steps.GetString(steps.GetOrdinal("detail")));
            Check.Require(detail.Contains("SEARCH item USING INDEX item_online_only (pair_id=?)"), $"Restore does not seek the pair in the online-only index: {string.Join(" | ", detail)}");
        }
        // An unread file keeps the cloud attributes it had, by both ways of observing it; another file at the name does not get them.
        var unread = LocalFacts.Unread(false, listedId: pointer.FileId);
        await Local(db, p, "file", unread);
        Check.Require((await Row(db, p, "file"))!.Local == unread with { Cloud = pointer.Cloud }, "An unread file lost its cloud attributes");
        await Local(db, p, "file", pointer);
        await using (var walk = await o.OpenRepairAsync(p, false, current.Key, default))
        {
            await walk.AddLocalAsync([new("file", unread)], default);
            await walk.MergeAsync(true, false, default);
        }
        Check.Require((await Row(db, p, "file"))!.Local == unread with { Cloud = pointer.Cloud }, "A scan took the cloud attributes from an unread file");
        await Local(db, p, "file", unread with { FileId = pointer.FileId + 1 });
        Check.Require((await Row(db, p, "file"))!.Local == unread with { FileId = pointer.FileId + 1 }, "Another unread file got the cloud attributes of the one before it");
        await db.Pairs.SetRulesAsync(p, r => r with { Exclusions = [] }, default);
        await Local(db, p, "file", null);
        restore.Clear();
        await foreach (var row in db.Base.RestoreRowsAsync(p, default)) restore.Add(row);
        Check.Require(restore.Count == 0, "Restore included an observed absence");
        await Moved(db, p, pointer with { FileId = 14 }, remote);
        const string bmp = "dir/\uE000", supplementary = "dir/\U0001F4C4";
        await Local(db,p,bmp,pushed); await Local(db,p,supplementary,pushed);
        foreach (var rows in new[] { o.SubtreeAsync(p,PathNames.Key("dir"),default,PathNames.Key(bmp)), o.OnlineOnlyListAsync(p,default,PathNames.Key(bmp)) }) {
            await using var page = rows.GetAsyncEnumerator();
            Check.Require(await page.MoveNextAsync() && page.Current.Path == supplementary,"Resume must follow SQLite key order across the BMP boundary");
        }
        await Local(db,p,"muted",resident);
        Check.Require(await db.Pairs.IgnoreAsync(p,"MUTED",default,mute:true),"Mute on a healthy item");
        var muted = (await Row(db,p,"muted"))!;
        await db.Base.RecordAsync(p,[new(muted,RecordKind.Failed,resident,null,null,nameof(TextKey.FailLocalUnreadable),1)],default);
        var visible = db.Pairs.Lookup(p,(_,find,load) => { var direct = find("muted"); load([PathNames.Key("muted")]); return direct == null ? null : find("muted"); });
        Check.Require(visible?.LastError == nameof(TextKey.FailLocalUnreadable) && db.Pairs.VisibleNotice(p,"muted") == null,
            "Always ignoring an item kept its rename or folder choice from it, or showed its notice");
        muted = (await Row(db,p,"muted"))!;
        await db.Base.RecordAsync(p,[new(muted,RecordKind.Synced,resident,null,"Muted",null,0)],default);
        Check.Require((await db.Notices.NoticesAsync(p,default,true,search:"MUTED").SingleAsync()).Path=="Muted", "Case-only rename lost mute");
        await Local(db,p,"Muted",null);
        await db.Base.RecordAsync(p,[new((await Row(db,p,"Muted"))!,RecordKind.Synced,null,null,null,null,0)],default);
        Check.Require(await Row(db,p,"Muted")==null,"Mute prevented pruning");
        await Local(db,p,"Muted",resident);
        Check.Require(!await db.Notices.NoticesAsync(p,default,true,search:"MUTED").AnyAsync(),"A recreated item inherited mute");
        await CloudMove(db, p, pointer, remote, false);
        await CloudMove(db, p, resident with { Cloud = LocalFacts.Pinned }, remote, true);
        foreach (var isFolder in new[] { false, true })
            foreach (var noticed in new[] { false, true })
                await SameCapitals(db, p, isFolder, noticed);
    }

    // Both sides get the same new capitals, at once or after each had its own, which leaves a notice. Then the PC changes them again. Notices an old
    // spelling that is still the agreed one: the PC would get its capitals back instead of Dropbox following.
    private static async Task SameCapitals(Db db, string p, bool folder, bool noticed)
    {
        var name = $"capitals {folder} {noticed}".ToLowerInvariant();
        var (same, own, next) = (name.ToUpperInvariant(), "C" + name[1..], "CA" + name[2..]);
        var pc = new LocalFacts(folder, 61, folder ? 0 : 2, 3);
        var dropbox = new RemoteFacts(folder, "id:" + name, folder ? null : "rev", folder ? null : "hash", folder ? 0 : 2, 1);
        var (childPc, childDropbox) = (new LocalFacts(false, 62, 2, 3), new RemoteFacts(false, "id:child " + name, "rev", "hash", 2, 1));
        async Task Synced(string path, string? note = null)
        {
            var row = (await Row(db, p, path))!;
            await db.Base.RecordAsync(p, [new(row, RecordKind.Synced, row.Local, row.Remote, null, note, 0)], default);
        }
        async Task<Step> Turn(string path)
        {
            var step = Decider.For(new((await Row(db, p, path))!, null, DateTimeOffset.UtcNow, null, false, null, null, SettingsParser.Load().CaseRenameSuffix));
            if (step.Op == Op.Record) await Synced(path, step.Note);
            return step;
        }
        await Local(db, p, name, pc);
        await Remote(db, p, name, dropbox);
        await Synced(name);
        if (folder)
        {
            await Local(db, p, name + "/file", childPc);
            await Remote(db, p, name + "/file", childDropbox);
            await Synced(name + "/file");
        }
        if (noticed)
        {
            await Local(db, p, same, pc);
            await Remote(db, p, own, dropbox);
            await Turn(name);
            Check.Require(await Row(db, p, name) is { LastError: nameof(TextKey.InfoCapitalsDiffer) } apart && apart.Path == name, "Different capitals on the two sides changed the agreed ones or have no notice");
        }
        await Local(db, p, same, pc);
        await Remote(db, p, same, dropbox);
        Check.Require((await Turn(name)).Op == Op.Record, "The same new capitals on both sides are work");
        Check.Require(await Row(db, p, name) is { LastError: null, Base: not null } agreed && agreed.Path == same, $"The same new capitals on both sides are not the agreed ones: {(await Row(db, p, name))!.Path}, folder {folder}, notice {noticed}");
        await Local(db, p, next, pc);
        var step = await Turn(name);
        Check.Require(step.Op == Op.RenameCaseRemote && step.Target == next, $"New capitals on the PC give {step.Op} {step.Target}, folder {folder}, notice {noticed}");
        if (!folder) return;
        var child = await Row(db, p, name + "/file");
        Check.Require(child is { Base: not null } && child.Local == childPc && child.Remote == childDropbox, "The file in the folder lost its record or a side");
        Check.Require((await Turn(name + "/file")).Op == Op.Record, "The file in the folder is work");
    }

    // An online-only file has a new name on the PC that Dropbox does not have. Notices a restoring that does not learn the new name, or not by which old name
    // Dropbox knows the file.
    private static async Task Moved(Db db, string p, LocalFacts pointer, RemoteFacts remote)
    {
        await Local(db, p, "old", pointer);
        await Remote(db, p, "old", remote);
        await db.Base.RecordAsync(p, [new((await Row(db, p, "old"))!, RecordKind.Synced, pointer, remote, null, null, 0)], default);
        async Task<ItemRow[]> Restored() => [.. (await db.Base.RestoreRowsAsync(p, default).ToListAsync()).Where(r => r.Local!.FileId == pointer.FileId)];
        Check.Require(await Restored() is [{ Path: "old" }], "A file at its old name is not restored once");
        await Local(db, p, "old", null);
        await Local(db, p, "Renamed", pointer);
        Check.Require(await Restored() is [{ Path: "Renamed", LocalName: "Renamed" } moved] && moved.Key == PathNames.Key("old") && moved.Local == pointer && moved.Remote == remote && moved.Base?.RemoteRev == remote.Rev,
            "A file renamed on the PC is not restored at its new name by the record of its old one");
        const string below = "old/below"; // Left from a folder that had this name before the file.
        var left = pointer with { FileId = pointer.FileId + 1 };
        await Local(db, p, below, left);
        await db.Base.RecordAsync(p, [new((await Row(db, p, below))!, RecordKind.Synced, left, remote with { Id = "below" }, null, null, 0)], default);
        await db.Base.ForgetAsync(p, [PathNames.Key("old")], default);
        Check.Require((await Restored()).Length == 0 && await Row(db, p, "old") is { Base: null, Remote: not null }, "A forgotten file is restored or lost what Dropbox has");
        Check.Require(await Row(db, p, below) is { Base: not null }, "Forgetting a file took the record of an item below its name");
        await Local(db, p, below, null);
        await Remote(db, p, below, null);
        await Local(db, p, "Renamed", null);
        await Remote(db, p, "old", null);
    }

    private static async Task CloudMove(Db db, string p, LocalFacts file, RemoteFacts remote, bool pcMoved)
    {
        string from = pcMoved ? "local-old" : "remote-old", to = pcMoved ? "local-new" : "remote-new";
        var folder = new LocalFacts(true, 40, 0, 1);
        var remoteFolder = new RemoteFacts(true, from, null, null, 0, 1);
        foreach (var (path, l, r) in new[] { (from, folder, remoteFolder), (from + "/child", file, remote) })
        {
            await Local(db, p, path, l);
            await Remote(db, p, path, r);
            await db.Base.RecordAsync(p, [new((await Row(db, p, path))!, RecordKind.Synced, l, r, null, null, 0)], default);
        }
        if (pcMoved)
        {
            await Local(db, p, from, null);
            await Local(db, p, to, folder);
            await Local(db, p, to + "/child", file);
        }
        else
        {
            await Remote(db, p, from, null);
            await Remote(db, p, to, remoteFolder);
        }
        var source = (await Row(db, p, from))!;
        var target = (await Row(db, p, to))!;
        Check.Require(await db.Pairs.IgnoreAsync(p, pcMoved ? to : from, default, mute:true) &&
            await db.Pairs.IgnoreAsync(p, from + "/child", default, mute:true), "Move mute setup");
        await db.Base.RecordAsync(p, [new(source, RecordKind.Synced, folder, remoteFolder, to, null, 0, target)], default);
        var child = await Row(db, p, to + "/child");
        var marked = new List<string?>();
        await foreach (var entry in db.Notices.NoticesAsync(p, default, true, search:to)) marked.Add(entry.Path);
        Check.Require(marked.SequenceEqual([to, to + "/child"]) && !await db.Pairs.IgnoreAsync(p, from, default, false, nameof(TextKey.MutedItem)),
            "A move lost a mute or left it at the source");
        Check.Require(await Row(db, p, from + "/child") == null && child?.Local == file && child.Base?.RemoteRev == remote.Rev,
            "Folder rekey lost the child's observed representation or base");
    }
}
