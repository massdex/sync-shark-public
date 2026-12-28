using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Core.Store;
using SyncShark.Dropbox;

namespace SyncShark.Android.Tests;

/// <summary>Names on shared storage: spelling, length and a capitals-only rename.</summary>
internal static class LocalNameTests
{
    internal static void CheckComponentBytes(LocalWrites files)
    {
        // 127 two-byte characters and one ASCII character fit; the next byte does not.
        var limit = new string('é', 127) + "x";
        files.CheckName("parent/" + limit);
        try { files.CheckName("parent/" + limit + "x"); }
        catch (ItemFailedException e) when (e.Cause == TextKey.FailNameForbidden) { return; }
        throw new InvalidDataException("Accepted an oversized component");
    }

    // Dropbox holds a file in a folder whose name is too long for the phone. Nothing is renamed by itself, also not with the setting a Windows
    // backup can bring; the rename at the notice is for the folder, and with a short name the file arrives and the notices go.
    internal static async Task RenamedAtNotice(TestHost world)
    {
        const string id = "pair", good = "short", leaf = "item";
        var refused = new string('a', RelativePaths.AndroidNameBytes + 1);
        await world.Open(); await world.Add(id);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(id, rules => rules with { FixWindowsNames = true }, ct));
        var root = world.Definition(id).RemoteRoot;
        var account = world.Accounts[id];
        account.User.CreateFolder(root + "/" + refused);
        var file = account.User.Create(root + "/" + refused + "/" + leaf, [1, 2]);
        async Task<string?> InDropbox(string folder) => (await account.ReadOneAsync(root + "/" + folder + "/" + leaf, default)).Facts?.Id;
        async Task<IReadOnlyList<ItemInfo>> Notices() => ScreenHost.Value<Page<ItemInfo>>((await world.Reply(ScreenHost.Method(nameof(ItemList)), new ItemList(id, ItemList.Notices))).Value).Items;
        await world.Start(); await world.Settle();
        Check.Require(await InDropbox(refused) == file.Id, "A name was changed in Dropbox without the user");
        var notices = await Notices();
        Check.Require(notices.Count != 0 && notices.All(n => n.Code == nameof(TextKey.FailNameForbidden) && NoticeOffer.Allows(n, NoticeOffer.Rename)), "The name has no notice that offers Rename");

        var method = ScreenHost.Method(nameof(ItemRename));
        async Task<RenameLine> Preview(params RenameLine[] asked) => ScreenHost.Value<Page<RenameLine>>((await world.Reply(method, new ItemRename(id, asked, true))).Value).Items.Single();
        var first = await Preview([.. notices.Select(n => new RenameLine(n.Path!, n.Code!))]);
        var unusable = NoticeActionResult.Word(RenameOutcome.Unusable);
        Check.Require(first.Target == refused && first.NewName == refused && first.Outcome == unusable, "The rename was not for the folder, or did not start from its name: " + first);
        foreach (var bad in new[] { new string('b', RelativePaths.AndroidNameBytes + 1), @"a\b" })
            Check.Require((await Preview(first with { NewName = bad, Outcome = null })).Outcome == unusable, "Accepted the new name " + bad);
        var line = await Preview(first with { NewName = good, Outcome = null });
        Check.Require(line.Outcome == null && await InDropbox(refused) == file.Id, "A short name was refused, or the preview renamed: " + line);
        var done = ScreenHost.Value<NoticeActionResult>((await world.Reply(method, new ItemRename(id, [line]))).Value);
        Check.Require(done.FirstNotDone == null && done.Counts.GetValueOrDefault(NoticeActionResult.Done) == 1, "The rename was not done: " + done.FirstNotDone);
        await world.Settle();
        Check.Require(await InDropbox(good) == file.Id && File.ReadAllBytes(world.At(good + "/" + leaf)).SequenceEqual(new byte[] { 1, 2 }), "The file did not arrive under the new name");
        Check.Require((await Notices()).Count == 0, "A notice stayed after the rename");
    }

    // The process can die between the two renames of a capitals-only change, and another app can take the name meanwhile. Only such a
    // rename is completed; whatever else ends like its temporary name is an ordinary item.
    internal static async Task CheckCapitals(TestStorage disk, PairDef pair)
    {
        const string final = "Photos", child = final + "/child", taken = "Taken", unrelated = "budget", left = "Left";
        string At(string path) => Path.Combine(pair.LocalRoot, path);
        string Hop(string name) => disk.Files.CaseRename.HopName(name);
        foreach (var ignored in new[] { false, true }) await CheckOneSpelling(disk, ignored);
        var ruled = pair with { Rules = new([new(Hop(left))], []) };
        await using var store = await Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, default);
        await store.Pairs.AddAsync(ruled, default);
        await Began(disk, store, ruled, final, folder: true);
        File.WriteAllText(At(Hop(final) + "/child"), child);
        await Began(disk, store, ruled, taken, folder: false);
        File.WriteAllText(At(taken), "arrival");
        File.WriteAllText(At(Hop(unrelated)), unrelated);
        Directory.CreateDirectory(At(Hop(left) + "/inside"));

        var scope = new PathScope(ruled, DriveType.Fixed);
        await using var observer = new ChangeObserver(store.Observed, SettingsParser.Load(), disk.Files);
        var start = observer.Head();
        var seen = new List<string>();
        await foreach (var batch in observer.WalkAsync(ruled, scope, null, default))
        {
            seen.AddRange(batch.Seen.Select(s => s.Path));
            await store.Observed.ApplyLocalAsync(ruled.Id, batch.Seen, null, default);
        }
        Check.Require(seen.Contains(final) && seen.Contains(child) && File.ReadAllText(At(child)) == child && !Directory.Exists(At(Hop(final))),
            "The start walk did not finish the capitals-only rename");
        Check.Require(seen.Contains(taken) && seen.Contains(Hop(taken)) && File.ReadAllText(At(taken)) == "arrival" && File.ReadAllText(At(Hop(taken))) == "taken",
            "An item whose final name is taken was hidden or overwrote the other item");
        Check.Require(seen.Contains(Hop(unrelated)) && !seen.Contains(unrelated) && File.ReadAllText(At(Hop(unrelated))) == unrelated,
            "A file of the user's with the ending was renamed or hidden");
        Check.Require(seen.Contains(Hop(left)) && Directory.Exists(At(Hop(left) + "/inside")) &&
            !seen.Any(p => p.StartsWith(left + "/", StringComparison.Ordinal) || p.StartsWith(Hop(left) + "/", StringComparison.Ordinal)),
            "A left-out folder with the ending was renamed or let in");

        // The watcher reports later edits of both names that keep the ending.
        File.AppendAllText(At(Hop(taken)), "edit");
        File.AppendAllText(At(Hop(unrelated)), "edit");
        string? loss = null;
        await observer.AttachAsync(ruled, () => scope, start, () => { }, (reason, _) => loss = reason, default);
        long? Size(string path) => store.Pairs.Find(ruled.Id, PathNames.Key(path))?.Local?.Size;
        Check.Require(loss == null && Size(Hop(taken)) == "takenedit".Length && Size(Hop(unrelated)) == (unrelated + "edit").Length,
            loss ?? "A later edit of a name with the ending was ignored");

        const string lower = "item", upper = "ITEM";
        if (!File.Exists(At(upper))) return; // Only a folding volume needs the hop.
        File.WriteAllText(At(Hop(upper)), "other");
        try { disk.Files.Move(pair, lower, upper, disk.Files.Read(pair, lower), caseOnly: true); throw new InvalidDataException("Rename used another hop name"); }
        catch (ChangedUnderneathException) { }
        File.Delete(At(Hop(upper)));
        disk.Files.Move(pair, lower, upper, disk.Files.Read(pair, lower), caseOnly: true);
        Check.Require(Directory.GetFiles(pair.LocalRoot).Select(Path.GetFileName).Contains(upper), "Capitals-only rename kept the old spelling");
    }

    // An item with one spelling on both sides that the user gave exactly the temporary name keeps it, whatever its length, with the app closed or
    // running, and also when an ignore rule covers the name. The app's own rename is finished under such a rule too.
    private static async Task CheckOneSpelling(TestStorage disk, bool ignored)
    {
        const string same = "Same", own = "Own", live = "Live";
        var key = nameof(CheckOneSpelling) + ignored;
        var root = Directory.CreateDirectory(Path.Combine(disk.Root, key)).FullName;
        var pair = disk.Pair(key, root, "/" + key, new([], ignored ? [new(IgnoreRule.KindName.FileExtension, SettingsParser.Load().CaseRenameSuffix)] : []), "root", "ns");
        string At(string path) => Path.Combine(root, path);
        string Hop(string name) => disk.Files.CaseRename.HopName(name);
        bool Listed(string name) => Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Contains(name);
        // The two long names differ only in what their one shortened temporary name leaves out.
        string full = new('F', 240), cut = new('D', 240), renamed = cut + "1", other = cut + "2";
        await using var store = await Db.OpenAsync(Path.Combine(disk.State, key + ".db"), disk.Files, default);
        await store.Pairs.AddAsync(pair, default);
        foreach (var name in new[] { same, full, renamed, other, live }) await Known(disk, store, pair, name, name, folder: false);
        await Began(disk, store, pair, own, folder: false);
        string[] given = [same, full, renamed];
        foreach (var name in given) File.Move(At(name), At(Hop(name)));

        var scope = new PathScope(pair, DriveType.Fixed);
        await using var observer = new ChangeObserver(store.Observed, SettingsParser.Load(), disk.Files);
        var start = observer.Head();
        var seen = new List<string>();
        await foreach (var batch in observer.WalkAsync(pair, scope, null, default))
        {
            seen.AddRange(batch.Seen.Select(s => s.Path));
            await store.Observed.ApplyLocalAsync(pair.Id, batch.Seen, null, default);
        }
        foreach (var name in given)
            Check.Require(Listed(Hop(name)) && !Listed(name) && !seen.Contains(name) && seen.Contains(Hop(name)) == !ignored,
                $"The start walk took back a name the user gave, {name.Length} letters, ignored {ignored}");
        Check.Require(Hop(renamed) == Hop(other) && seen.Contains(other) && File.ReadAllText(At(other)) == other && File.ReadAllText(At(Hop(renamed))) == renamed,
            "Two long names with one temporary name were mixed up");
        Check.Require(Listed(own) && !Listed(Hop(own)) && seen.Contains(own), $"The app's own rename was not finished, ignored {ignored}");

        // Both notifications of the rename come in one round.
        File.Move(At(live), At(Hop(live)));
        string? loss = null;
        await observer.AttachAsync(pair, () => scope, start, () => { }, (reason, _) => loss = reason, default);
        LocalFacts? Stored(string name) => store.Pairs.Find(pair.Id, PathNames.Key(name))?.Local;
        Check.Require(loss == null && Stored(live) == null && (Stored(Hop(live)) is { Size: >= 0 }) == !ignored,
            loss ?? $"The user's rename was dropped while the app ran, ignored {ignored}");
    }

    // The first of the two renames of a capitals-only rename to name, after which the process died.
    private static async Task Began(TestStorage disk, Db store, PairDef pair, string name, bool folder)
    {
        var old = name.ToLowerInvariant();
        await Known(disk, store, pair, old, name, folder);
        string from = Path.Combine(pair.LocalRoot, old), hop = Path.Combine(pair.LocalRoot, disk.Files.CaseRename.HopName(name));
        if (folder) Directory.Move(from, hop); else File.Move(from, hop);
    }

    // An item on the device, and what the store has of it: the device's spelling with its number, and the spelling Dropbox has.
    private static async Task Known(TestStorage disk, Db store, PairDef pair, string old, string name, bool folder)
    {
        string At(string path) => Path.Combine(pair.LocalRoot, path);
        if (folder) Directory.CreateDirectory(At(old)); else File.WriteAllText(At(old), old);
        await store.Observed.ApplyLocalAsync(pair.Id, [new(old, disk.Files.Read(pair, old))], null, default);
        await store.Observed.ApplyRemoteAsync(pair.Id, [new(name, new RemoteFacts(folder, "id:" + name, folder ? null : "rev", null, 0, 0))], null, default);
        Check.Require(store.Pairs.Find(pair.Id, PathNames.Key(name)) is { LocalName: var local, RemoteName: var remote } && local == old && remote == name,
            "The store did not hold the two spellings");
    }

    // Every name Android allows, up to NAME_MAX bytes (Linux limits.h), can change only its capitals, also when the process dies half way.
    internal static async Task CheckLongCapitals(TestStorage disk, PairDef pair)
    {
        const int nameMaxBytes = 255;
        string At(string path) => Path.Combine(pair.LocalRoot, path);
        bool Listed(string name) => Directory.EnumerateFileSystemEntries(pair.LocalRoot).Select(Path.GetFileName).Contains(name);
        int[] lengths = [240, 241, nameMaxBytes];
        await using var store = await Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, default);
        await store.Pairs.AddAsync(pair, default);
        // Names that share their first bytes share a shortened temporary name, so each length has its own letter.
        string Cut(int length) => "C" + new string((char)('a' + length % 26), length - 1);
        foreach (var length in lengths) await Began(disk, store, pair, Cut(length), folder: false);
        await using var observer = new ChangeObserver(store.Observed, SettingsParser.Load(), disk.Files);
        await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { }
        foreach (var length in lengths)
            Check.Require(Listed(Cut(length)) && !Listed(disk.Files.CaseRename.HopName(Cut(length))), $"A cut-off capitals-only rename of {length} bytes was not completed");

        foreach (var length in lengths)
        {
            var lower = new string('m', length);
            var upper = lower.ToUpperInvariant();
            File.WriteAllText(At(lower), lower);
            if (!File.Exists(At(upper))) continue; // Only a folding volume needs the hop.
            disk.Files.Move(pair, lower, upper, disk.Files.Read(pair, lower), caseOnly: true);
            Check.Require(Listed(upper) && File.ReadAllText(At(upper)) == lower, $"A capitals-only rename of {length} bytes failed");
        }
    }

    internal static async Task CheckSpelling(TestStorage disk, PairDef pair, string target)
    {
        // The walk of one folder asks the store for the unread folders beside it.
        await using var store = await Db.OpenAsync(Path.Combine(disk.State, "fixture.db"), disk.Files, default);
        await using ILocalObserver observer = new ChangeObserver(store.Observed, SettingsParser.Load(), disk.Files);
        const string exact = "MixedCase";
        File.Move(target, Path.Combine(pair.LocalRoot, exact));
        var scope = new PathScope(pair, DriveType.Fixed);
        var row = observer.ReadRangeRoot(pair, "mixedcase", false, scope, null);
        Check.Require(row?.Path == exact && row.Facts is { IsFolder: false } &&
            observer.ReadRangeRoot(pair, exact + "/child", false, scope, null) is { Facts: null } &&
            observer.ReadRangeRoot(pair, "missing", false, scope, null) == new LocalSeen("missing", null), nameof(CheckSpelling));
        const string folder = "i\u0307", child = folder + "/child";
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, folder));
        File.WriteAllText(Path.Combine(pair.LocalRoot, child), child);
        var selected = observer.ReadRangeRoot(pair, folder, false, scope, null);
        Check.Require(selected is { Path: folder, Facts.IsFolder: true }, "Recomposed a folded key");
        var seen = new List<LocalSeen>();
        await foreach (var batch in observer.WalkAsync(pair, scope, selected, default)) seen.AddRange(batch.Seen);
        Check.Require(seen.Single() == new LocalSeen(child, disk.Files.Read(pair, child)), "Wrong physical child");
        var hidden = new PathScope(pair with { Rules = new([new(folder)], []) }, DriveType.Fixed);
        Check.Require(observer.ReadRangeRoot(pair, child, false, hidden, null) == null, "Hidden child was observed");
    }

    internal static async Task SpellingOnDisk(Context context, bool shared)
    {
        using var disk = new TestStorage(context);
        var pair = disk.Pair("pair", disk.Root, "", new([], []), "", "");
        // The private directory is for unbound reads only; the picker never admits it as a root.
        if (!shared) pair = pair with { LocalRoot = Directory.CreateDirectory(Path.Combine(disk.State, "names")).FullName, Roots = null };
        const string physical = "cafe\u0301", composed = "caf\u00e9";
        var file = Path.Combine(pair.LocalRoot, physical);
        File.WriteAllBytes(file, [1]);
        using var original = global::Android.Systems.Os.Lstat(file)!;
        var alias = Path.Combine(pair.LocalRoot, composed);
        var folded = File.Exists(alias);
        if (folded)
        {
            using var same = global::Android.Systems.Os.Lstat(alias)!;
            Check.Require(same.StIno == original.StIno, "Canonical alias opened a different inode");
        }
        Check.Require(Directory.GetFiles(pair.LocalRoot).Single() == file &&
            LocalInventory.Read(pair, composed)?.FileId == original.StIno, "Missing decomposed file");
        // Each Hangul syllable is three UTF-8 bytes, but its three Jamo take nine.
        var longName = new string('\uac01', 30);
        var longFile = Path.Combine(pair.LocalRoot, longName);
        File.WriteAllBytes(longFile, []);
        Check.Require(LocalInventory.Read(pair, longName) is { Size: 0 }, "Valid composed name rejected");
        File.Delete(longFile);
        Check.Require(LocalInventory.Read(pair, longName) == null, "Oversized alternate was probed");
        if (shared) await ReplaceSpelling(disk, pair, composed, folded ? alias : file);
    }

    private static async Task ReplaceSpelling(TestStorage disk, PairDef pair, string path, string target)
    {
        ILocalFiles files = disk.Files;
        var expected = files.Read(pair, path)!;
        using (var input = files.Source(pair, path, expected))
            Check.Require(input.ReadByte() == 1 && input.ReadByte() < 0, "Upload missed decomposed source");
        byte[] bytes = [2, 3];
        using var digest = new ContentHash();
        digest.Append(bytes);
        var remote = new RemoteFacts(false, "id", "rev", digest.Finish(), bytes.Length, 0);
        using var hash = new ContentHash();
        using var body = new MemoryStream(bytes);
        await files.Place(pair, path, remote, expected, body, hash, () => Task.FromResult(true), default);
        Check.Require(Directory.GetFiles(pair.LocalRoot).Length == 1 && File.ReadAllBytes(target).SequenceEqual(bytes) &&
            Directory.EnumerateFiles(disk.State, "*", SearchOption.AllDirectories).Any(f => File.ReadAllBytes(f).SequenceEqual(new byte[] { 1 })),
            "Replacement changed the selected name, created a twin or lost the original");
        const string incoming = "e\u0301", wanted = "\u00e9";
        using var race = new GatedBody(bytes, () => File.WriteAllBytes(Path.Combine(pair.LocalRoot, incoming), [4]));
        using var raceHash = new ContentHash();
        try
        {
            await files.Place(pair, wanted, remote, null, race, raceHash, () => Task.FromResult(true), default);
            throw new InvalidDataException("Accepted a decomposed arrival during download");
        }
        catch (ChangedUnderneathException)
        {
            Check.Require(File.ReadAllBytes(Path.Combine(pair.LocalRoot, incoming)).SequenceEqual(new byte[] { 4 }) &&
                Directory.GetFiles(pair.LocalRoot).Length == 2, "Arrival was overwritten or duplicated");
        }
    }

    internal static async Task CheckRange(TestStorage disk, PairDef pair, bool lookup)
    {
        // Linux limits.h: a syscall path (including NUL) fits PATH_MAX bytes. Rename a
        // prepared subtree so readdir can list its children but their full paths no longer fit.
        const int pathMax = 4096, nameMax = 255;
        const string leaf = "MixedCase";
        var shortRoot = Directory.CreateDirectory(Path.Combine(disk.Root, "short")).FullName;
        if (lookup) Directory.CreateDirectory(Path.Combine(shortRoot, leaf));
        else File.WriteAllText(Path.Combine(shortRoot, leaf), leaf);
        var parent = disk.Root;
        var remaining = pathMax - leaf.Length - System.Text.Encoding.UTF8.GetByteCount(parent);
        while (remaining > nameMax + 1)
        {
            // Leave room for the final slash and a nonempty name.
            var length = Math.Min(nameMax, remaining - 3);
            parent = Directory.CreateDirectory(Path.Combine(parent, new string('p', length))).FullName;
            remaining -= length + 1;
        }
        var deep = Path.Combine(parent, new string('d', remaining - 1));
        Directory.Move(shortRoot, deep);
        try
        {
            await using ILocalObserver observer = new ChangeObserver(null!, SettingsParser.Load(), disk.Files);
            var path = Path.GetRelativePath(disk.Root, Path.Combine(deep, leaf));
            var requested = lookup ? path + "/child" : path;
            if (lookup) Check.Require(((ILocalFiles)disk.Files).ResolveFolder(pair, requested) == null, "Unproved miss was empty");
            else
            {
                // The engine knows managed file errors only; a native type would end the pair's session.
                try { disk.Files.Read(pair, path); throw new InvalidDataException("Read an unreadable item"); }
                catch (IOException) { }
            }
            try
            {
                var row = observer.ReadRangeRoot(pair, requested, false, new(pair, DriveType.Fixed), null);
                Check.Require(!lookup && row?.Path == path && row.Facts is { IsFolder: false, Size: -1 }, nameof(CheckRange));
            }
            catch (PathTooLongException) when (lookup) { } // Failed enumeration is not an unreadable row.
        }
        finally { Directory.Move(deep, shortRoot); }
    }
}
