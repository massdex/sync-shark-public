using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>What one page of observations stores, on the shared store of <see cref="StoreChecks"/>.</summary>
internal static class ObservationChecks
{
    internal static async Task Observations(Db db, PairDef pair)
    {
        var p = pair.Id;
        var o = db.Observed;
        var l = new LocalFacts(false, 1, 10, 100);
        var r = new RemoteFacts(false, "a", "one", null, 10, 1);
        var pos = new JournalPosition(ulong.MaxValue, 20);
        await o.ApplyLocalAsync(p, [new("file", l)], pos, default);
        var initial = (await Row(db, p, "file"))!;
        await db.Base.RecordAsync(p, [new(initial, RecordKind.Synced, l, null, null, null, 0)], default);
        await Local(db, p, "file", l);
        Check.Require(await o.NextDueAsync(p, default) == null && await o.LocalCursorAsync(p, default) == pos, "An identical fact dirtied a synced row or lost its cursor");
        await Local(db, p, "File", l);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().LocalName == "File", "Case-only observation lost");
        var stage = Path.GetFileName(StageNames.For(pair));
        await Local(db, p, stage, l);
        await Local(db, p, "excluded/child", l);
        Check.Require(await Row(db, p, stage) == null && await Row(db, p, "excluded/child") == null, "Reserved or excluded name persisted");
        await Remote(db, p, "file", r);
        var hop = "file" + SettingsParser.Load().CaseRenameSuffix;
        await Remote(db, p, hop, r);
        Check.Require((await Row(db, p, "file"))?.RemoteName == hop && await Row(db, p, hop) == null, "Case hop created another row");
        await Remote(db, p, hop, null);
        Check.Require((await Row(db, p, "file"))?.Remote == r, "Hop tombstone cleared the original");
        await Remote(db, p, "folder/k", r);
        await Remote(db, p, "folder", null);
        Check.Require((await Row(db, p, "folder/k"))?.Remote == null, "Folder tombstone retained child facts");
    }

    internal static async Task RemotePageWithReservedName(Db db, string p)
    {
        RemoteSeen[] page = [
            new("before.txt", new(false, "first", "1", null, 1, 1)),
            new("CON", new(false, "reserved", "2", null, 2, 2)),
            new("after.txt", new(false, "last", "3", null, 3, 3))
        ];
        await db.Observed.ApplyRemoteAsync(p, page, "next-page", default);
        foreach (var entry in page)
        {
            var row = await Row(db, p, entry.Path.ToLowerInvariant());
            Check.Require(row?.Path == entry.Path && row.RemoteName == entry.Path && row.Remote == entry.Facts,
                "Remote page lost a provider spelling or its facts");
        }
        Check.Require(await db.Observed.RemoteCursorAsync(p, default) == "next-page", "Remote page did not advance its cursor");
    }

    internal static async Task PreparedIgnores(Db db, PairDef pair)
    {
        // Already prepared values are compared as-is. One rule need not match both case variants.
        IgnoreRule[] rules = [new(IgnoreRule.KindName.FileName, "j\u030c"), new(IgnoreRule.KindName.FolderName, "t\u0308"),
            new(IgnoreRule.KindName.FileNamePrefix, "w\u030a"), new(IgnoreRule.KindName.FileExtension, ".y\u030a")];
        var p = pair.Id;
        await db.Pairs.SetRulesAsync(p, r => r with { Ignores = rules }, default);
        string[] ignored = ["prepared/J\u030c", "prepared/T\u0308/file", "prepared/W\u030a-copy", "prepared/file.Y\u030a"];
        foreach (var staged in new[] { false, true })
        {
            var paths = ignored.Append("prepared/visible");
            var left = paths.Select((path, i) => new LocalSeen(path, new(false, i + 1, 1, 1))).ToArray();
            var right = paths.Select(path => new RemoteSeen(path, new(false, path, "rev", "hash", 1, 1))).ToArray();
            if (staged)
            {
                await using var pass = await db.Observed.OpenRepairAsync(p, false, PathNames.Key("prepared"), default);
                await pass.AddLocalAsync(left, default); await pass.AddRemoteAsync(right, default);
                await pass.MergeAsync(true, true, default);
            }
            else
            {
                await db.Observed.ApplyLocalAsync(p, left, null, default);
                await db.Observed.ApplyRemoteAsync(p, right, null, default);
            }
            Check.Require(ignored.All(path => db.Pairs.Find(p, PathNames.Key(path)) == null) &&
                await Row(db, p, "prepared/visible") is { Local: not null, Remote: not null }, "Prepared ignores leaked upload candidates or blocked normal progress");
            if (!staged) { await Local(db, p, "prepared/visible", null); await Remote(db, p, "prepared/visible", null); }
        }
        await db.Pairs.SetRulesAsync(p, _ => pair.Rules, default);
    }

    internal static async Task FolderReplacement(Db db, string p)
    {
        const string root = "tree", changed = "tree/edited", removed = "tree/removed", added = "tree/new";
        var folder = new LocalFacts(true, 91, 0, 1);
        var file = new LocalFacts(false, 92, 2, 3);
        var remote = new RemoteFacts(false, "leaf", "rev", "hash", file.Size, 1);
        var stale = new List<string>();
        foreach (var parent in new[] { "child-first", "file-first" })
        {
            var leaf = parent + "/nested/leaf";
            await Local(db, p, parent, folder);
            await Local(db, p, leaf, file);
            await Remote(db, p, leaf, remote);
            await db.Base.RecordAsync(p, [new((await Row(db, p, leaf))!, RecordKind.Synced, file, remote, null, null, 0)], default);
            var baseline = (await Row(db, p, leaf))!.Base;
            if (parent == "file-first") await Local(db, p, parent, file);
            await Local(db, p, leaf, LocalFacts.Unread(false));
            if (parent == "child-first")
            {
                Check.Require((await Row(db, p, leaf))?.Local?.Size == -1, "Directory must retain an unread descendant");
                await Local(db, p, parent, file);
            }
            var after = (await Row(db, p, leaf))!;
            Check.Require(after.Remote == remote && after.Base == baseline && (await Row(db, p, parent))?.Local == file, "Replacement lost file, remote or base facts");
            if (after.Local != null) stale.Add(parent);
            if (after.LastError != null) stale.Add(parent + " notice " + after.LastError); // Its absence is the next change: no unread notice stays.
        }
        Check.Require(stale.Count == 0, "Unread descendant survived: " + string.Join(", ", stale));
        await Local(db, p, "remote-gone", file);
        await Remote(db, p, "remote-gone", remote with { Size = -1 });
        Check.Require((await Row(db, p, "remote-gone"))?.LastError == nameof(TextKey.FailRemoteUnreadable), "Dropbox unread was not recorded");
        await Remote(db, p, "remote-gone", null);
        Check.Require((await Row(db, p, "remote-gone")) is { Remote: null, LastError: null }, "A Dropbox absence kept its unread notice");
        var edit = file with { Size = 4 };
        await Local(db, p, root, folder);
        var rootRead = (await Row(db, p, root))!;
        await Local(db, p, root, null);

        await Local(db, p, changed, file);
        await Local(db, p, removed, file);
        var before = new[] { (await Row(db, p, changed))!, (await Row(db, p, removed))! };
        await Local(db, p, changed, edit);
        await Local(db, p, added, file);
        await db.Base.RecordAsync(p, before.Select(r => new Recorded(r, RecordKind.Synced, null, null, null, null, 0)).ToArray(), default);
        Check.Require((await Row(db, p, changed))?.Local == edit && (await Row(db, p, added))?.Local == file && await Row(db, p, removed) == null, "Subtree cleanup lost a newer observation or kept an unchanged deleted child");

        var emptyRoot = (await Row(db, p, root))!;
        await db.Base.RecordAsync(p, [new(emptyRoot, RecordKind.Synced, null, null, null, null, 0)], default);
        Check.Require(await Row(db, p, root) == null, "Missing-root precondition not met");
        await db.Base.RecordAsync(p, [new(rootRead, RecordKind.Synced, file, null, null, null, 0)], default);
        var replacement = await Row(db, p, root);
        Check.Require(replacement?.Local == file && replacement.Base is { IsFolder: false } && replacement.Base.LocalFileId == file.FileId, "Missing root was not recorded as its replacement");
    }

    // The notice about a file and a folder of one name stays, with its Ignore, while both are only read again. It ends when either is gone.
    internal static async Task ClashOfKinds(Db db, string p)
    {
        const string name = "clash", reason = nameof(TextKey.FailKindDiffers);
        var key = PathNames.Key(name);
        var folder = new LocalFacts(true, 301, 0, 1);
        var file = new RemoteFacts(false, "clash", "r1", "h1", 2, 3);
        async Task See(bool scan, LocalFacts? l, RemoteFacts? r)
        {
            if (!scan) { await Local(db, p, name, l); await Remote(db, p, name, r); return; }
            await using var pass = await db.Observed.OpenRepairAsync(p, false, key, default);
            if (l != null) await pass.AddLocalAsync([new(name, l)], default);
            if (r != null) await pass.AddRemoteAsync([new(name, r)], default);
            await pass.MergeAsync(true, true, default);
        }
        foreach (var scan in new[] { false, true })
            foreach (var gone in new[] { Side.Local, Side.Remote })
            {
                var when = $"{(scan ? "scan" : "page")}, {gone}";
                await See(false, folder, file);
                var read = (await Row(db, p, name))!;
                await db.Base.RecordAsync(p, [new(read, RecordKind.Failed, read.Local, read.Remote, null, reason, 0)], default);
                Check.Require(await db.Pairs.IgnoreAsync(p, name, default), "The notice could not be ignored: " + when);
                var (touched, edited) = (folder with { MtimeTicks = 2 }, file with { Rev = "r2", Hash = "h2" });
                await See(scan, touched, edited);
                Check.Require(await Row(db, p, name) is { LastError: reason } again && again.Local == touched && again.Remote == edited &&
                    await db.Observed.DirtyKeysAsync(p, default).AnyAsync(d => d.Key == key && d.Ignored), "Read again, the notice or its Ignore was lost: " + when);
                await See(scan, gone == Side.Local ? null : touched, gone == Side.Remote ? null : edited);
                var left = (await Row(db, p, name))!;
                Check.Require((left.Local == null) == (gone == Side.Local) && (left.Remote == null) == (gone == Side.Remote), "The wrong side is gone: " + when);
                Check.Require(left.LastError == null, "One name is gone and the notice stayed: " + when);
            }
    }

    // A Dropbox folder that became a file clears the remote facts of its old descendants only.
    internal static async Task FolderBecameFile(Db db, string p)
    {
        var remoteFolder = new RemoteFacts(true, "folder", null, null, 0, 0);
        var file = new RemoteFacts(false, "leaf", "r1", "h", 2, 3);
        var local = new LocalFacts(false, 83, 2, 3);
        await Remote(db, p, "swap", remoteFolder);
        await Local(db, p, "swap/child", local);
        await Remote(db, p, "swap/child", file);
        await Remote(db, p, "swap-extra", file);
        await db.Base.RecordAsync(p, [new((await Row(db, p, "swap/child"))!, RecordKind.Synced, local, file, null, null, 0)], default);
        var prior = (await Row(db, p, "swap/child"))!;
        await Remote(db, p, "swap", file);
        var after = (await Row(db, p, "swap/child"))!;
        Check.Require(after.Remote == null && after.Local == prior.Local && after.Base == prior.Base &&
            (await Row(db, p, "swap"))?.Remote == file && (await Row(db, p, "swap-extra"))?.Remote == file,
            "Single file entry must clear only old remote descendants");
    }
}
