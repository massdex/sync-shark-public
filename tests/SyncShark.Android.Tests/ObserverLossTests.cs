using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SyncShark.Android.Screens;
using SyncShark.Android.Storage;
using SyncShark.Cli.Shared;
using SyncShark.Core.Loop;
using SyncShark.Core.Store;
using SyncShark.Host.Presentation;
using static SyncShark.Android.Tests.ObserverMoveTests;

namespace SyncShark.Android.Tests;

/// <summary>What one folder that the system refuses costs its pair, and what still ends the watch of a pair.</summary>
internal static class ObserverLossTests
{
    private const string Id = "pair", Leaf = "item";

    // A folder with one file, which holds the folder's name.
    private static void MakeFolder(TestHost world, string folder)
    {
        Directory.CreateDirectory(At(world, folder));
        File.WriteAllText(At(world, folder + "/" + Leaf), folder);
    }

    // The system's limit of watches is reached while the pair runs: only the folder made after that is left out.
    internal static async Task RefusedFolder(TestHost world)
    {
        const string kept = "kept", late = "late";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, kept));
        await world.Start(); await world.Settle();
        var walks = world.RepairCount(LogLine.InProgressOutcome);
        using (new WatchLimit(world, left: 0))
        {
            MakeFolder(world, late);
            await Refused(world, late);
            File.WriteAllText(At(world, kept + "/" + Leaf), kept);
            await Until("a change beside the refused folder arrives", async () => await InDropbox(world, kept + "/" + Leaf) != null);
            await DeletionsRan(world);
            Check.Require(await InDropbox(world, late) == null && world.RepairCount(LogLine.InProgressOutcome) == walks, "One refused folder started a walk or was synced unread");
        }
        Touch(world, late);
        await world.Settle();
        Check.Require(await InDropbox(world, late + "/" + Leaf) != null && world.Store.Pairs.VisibleNotice(Id, late) == null, "The folder was not read, or kept its notice, once it could be watched");
        Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "Reading the one folder walked the pair");

        var lines = new List<string>();
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files, new PollLog(lines.Add));
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
            await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { }
        Check.Require(lines.Order(StringComparer.Ordinal).SequenceEqual(new[] { kept, late }.Select(folder =>
            LogLine.Of("Issue", "Watch", folder, Id, nameof(RecordKind.Failed), new Win32Exception(WatchLimit.NoSpace)))), "The log does not say once for each refused folder why: " + string.Join(" / ", lines));
    }

    // At the limit of watches the app's own capitals-only rename needs no further one: the watched folder keeps the watch it has.
    internal static async Task CapitalsWithoutWatchLeft(TestHost world)
    {
        const string old = "photos", final = "Photos";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, old + "/sub"));
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        string? loss = null;
        observer.ObservationLost += (_, reason, _) => loss = reason;
        await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, ct)) { } });
        using var limit = new WatchLimit(world, left: 0);
        RenameCapitals(world.Disk.Files, pair, old, final);
        RequireSpelling(observer, At(world, final), () => loss);
    }

    // Two folders are not read: only the notice of the one without a watch says that no watch is left. Retry reads it once there is one.
    internal static async Task RefusedSaysWhy(TestHost world)
    {
        const string closed = "closed", late = "late";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, closed));
        var rights = File.GetUnixFileMode(At(world, closed));
        async Task<bool> Says(string folder, TextKey words) => ScreenHost.Value<Page<ItemInfo>>(await world.Call(ScreenHost.Method(nameof(ItemList)), new NoticeFilter().Page(Id, false, null, null)))
            .Items.SingleOrDefault(item => item.Path == folder) is { Code: nameof(TextKey.FailLocalUnreadable), Actions: { } actions } notice && notice.Text == Text.Get(words) && actions.Contains(NoticeOffer.Retry);
        try
        {
            File.SetUnixFileMode(At(world, closed), UnixFileMode.None);
            await world.Start();
            await Refused(world, closed);
            var walks = world.RepairCount(LogLine.InProgressOutcome);
            using (new WatchLimit(world, left: 0))
            {
                MakeFolder(world, late);
                await Until("the folder says that no watch is left", () => Says(late, TextKey.FolderNotWatched));
                Check.Require(await Says(closed, TextKey.FailLocalUnreadable), "A folder that cannot be listed lost its words");
                Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "The refusal walked the pair");
            }
            await world.Call("item.retry", new ItemPath(Id, late, nameof(TextKey.FailLocalUnreadable)));
            await Until("the folder is read", async () => await InDropbox(world, late + "/" + Leaf) != null && world.Store.Pairs.VisibleNotice(Id, late) == null);
        }
        finally { File.SetUnixFileMode(At(world, closed), rights); }
    }

    // A synced folder has no watch at its new name: the old name is not deleted, and it is one move once the folder can be watched.
    internal static async Task RenamedWithoutWatch(TestHost world, bool running)
    {
        const string before = "before", after = "after";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, before));
        var (original, watched) = await SyncedThenStopped(world, before + "/" + Leaf);
        await WatchesGone(watched);
        if (!running) Directory.Move(At(world, before), At(world, after));
        await world.Open();
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start();
            await Refused(world, running ? before : after);
            if (running)
            {
                var walks = world.RepairCount(LogLine.InProgressOutcome);
                Directory.Move(At(world, before), At(world, after));
                await Refused(world, after);
                Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "Renaming the refused folder walked the pair");
            }
            await DeletionsRan(world);
            Check.Require(original != null && await InDropbox(world, before + "/" + Leaf) == original, "The old name of a folder without a watch counted as deleted");
        }
        Touch(world, after);
        await world.Settle();
        Check.Require((await InDropbox(world, after + "/" + Leaf))?.Id == original!.Id && await InDropbox(world, before) == null, "The folder was not moved once it could be watched");
    }

    // What is moved into a folder without a watch is not reported there: its old name is not deleted, while an ordinary deletion still is.
    // Once there are watches again it is one move, also when nothing touches the folder and the user presses Retry on its notice.
    internal static async Task MovedIntoUnwatched(TestHost world, MovedItem change, bool running, bool retry = false)
    {
        if (change == MovedItem.LeftOutFile) { await LeftOutIntoUnwatched(world, running); return; }
        const string into = "into", source = "source", inner = source + "/" + Leaf;
        await world.Open(); await world.Add(Id);
        foreach (var name in new[] { into, source }) Directory.CreateDirectory(At(world, name));
        if (change == MovedItem.File) Directory.Delete(At(world, source));
        var (old, target) = change switch { MovedItem.File => (Leaf, into + "/" + Leaf), MovedItem.Folder => (inner, into + "/" + inner), _ => (inner, into + "/" + Leaf) };
        var (original, watched) = await SyncedThenStopped(world, old);
        await WatchesGone(watched);
        void Move()
        {
            if (change == MovedItem.Folder) { Directory.Move(At(world, source), At(world, into + "/" + source)); return; }
            File.Move(At(world, old), At(world, target));
            if (change == MovedItem.FileOfDeletedFolder) Directory.Delete(At(world, source));
        }
        if (!running) Move();
        await world.Open();
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start();
            await Refused(world, into);
            var walks = world.RepairCount(LogLine.InProgressOutcome);
            if (running) Move();
            await DeletionsRan(world);
            Check.Require(original != null && await InDropbox(world, old) == original, "What moved into a folder without a watch counted as deleted");
            Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "The move walked the pair");
            Check.Require(change != MovedItem.File || world.Store.Pairs.VisibleNotice(Id, old) != null, "The old name of the moved file has no notice while it waits");
        }
        if (retry) await world.Call("item.retry", new ItemPath(Id, into, nameof(TextKey.FailLocalUnreadable)));
        else Touch(world, into);
        await Until("the moved file arrives", async () => (await InDropbox(world, target))?.Hash == original!.Hash);
        if (change == MovedItem.FileOfDeletedFolder) return; // Its folder is kept in Dropbox for the file that waits there, so it comes back.
        // Before the wait below: an old name that is still held has tries of its own, so its pair never settles.
        Check.Require((await InDropbox(world, target))?.Id == original!.Id, "The moved item was sent as a new one, beside its old copy");
        await world.Settle();
        Check.Require((await InDropbox(world, target))?.Id == original!.Id && await InDropbox(world, old) == null, "The item was not moved once its new place could be read");
        Check.Require(new[] { into, old }.All(path => world.Store.Pairs.VisibleNotice(Id, path) == null), "A notice stayed after the move");
    }

    // A left-out file is moved there and only Retry is pressed: its exclusion goes along to the new place, and the file is never sent.
    private static async Task LeftOutIntoUnwatched(TestHost world, bool running)
    {
        const string into = "into", target = into + "/" + Leaf;
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, into));
        File.WriteAllText(At(world, Leaf), Leaf);
        await StageLimit.Run("the store takes the rules", ct => world.Store.Pairs.SetRulesAsync(Id, rules => rules with { Exclusions = [new(Leaf)] }, ct));
        var watched = await StartedWatches(world);
        await world.Stop();
        await WatchesGone(watched);
        if (!running) File.Move(At(world, Leaf), At(world, target));
        await world.Open();
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start();
            await Refused(world, into);
            if (running) File.Move(At(world, Leaf), At(world, target));
            await DeletionsRan(world);
        }
        await world.Call("item.retry", new ItemPath(Id, into, nameof(TextKey.FailLocalUnreadable)));
        await Until("the exclusion goes along", () => Task.FromResult(world.Definition(Id).Rules.Exclusions.Select(e => e.Path).SequenceEqual([target])));
        await world.Settle();
        Check.Require(await InDropbox(world, target) == null && await InDropbox(world, Leaf) == null, "The left-out file was sent from its new place");
    }

    internal enum MovedItem { File, Folder, FileOfDeletedFolder, LeftOutFile }

    // The pair's own folder is not one folder among others: without its watch nothing is observed.
    internal static async Task RefusedRoot(TestHost world)
    {
        await world.Open(); await world.Add(Id);
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var lost = false;
        observer.ObservationLost += (_, _, _) => lost = true;
        using var limit = new WatchLimit(world, left: 0);
        try { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) { } }
        catch (ChangedUnderneathException e) when (lost && LocalErrors.RootStop(e) == TextKey.RootLocalNoWatchLeft) { return; }
        throw new InvalidDataException("The pair went on without a watch of its own folder");
    }

    // The limit of watches leaves none for the pair's own folder: each try says why it waits, and the pair syncs by itself once there are watches again.
    internal static async Task RootWaitsForWatch(TestHost world)
    {
        await world.Open(); await world.Add(Id);
        File.WriteAllText(At(world, Leaf), Leaf);
        var message = Text.Get(TextKey.RootLocalNoWatchLeft);
        var reason = LogLine.FieldSeparator + LogLine.Of("Wait", nameof(PairLoop), world.Parent, message, nameof(Outcome.Transient));
        async Task<PairInfo> Status() => ScreenHost.Value<PairInfo>(await world.Call("pair.get", new PairId(Id)));
        int Waits() => Directory.EnumerateFiles(world.Disk.State, ResourceNames.LogPattern).SelectMany(File.ReadLines).Count(line => line.EndsWith(reason, StringComparison.Ordinal));
        using (new WatchLimit(world, left: 0))
        {
            await world.Start();
            await Until("a second try says why the pair waits", () => Task.FromResult(Waits() >= 2));
            Check.Require(await InDropbox(world, Leaf) == null, "The pair synced without a watch of its own folder");
            var waiting = await Status();
            var page = ScreenHost.Value<Page<ItemInfo>>(await world.Call(ScreenHost.Method(nameof(ItemList)), new NoticeFilter().Page(Id, false, null, null)));
            Check.Require(waiting is { Notices: 1, Definition.LastError: nameof(TextKey.RootLocalNoWatchLeft) } &&
                page.Items.Single() is { Path: null, Code: nameof(TextKey.RootLocalNoWatchLeft) } notice && notice.Text == message &&
                waiting.ProblemText == message && PairStateMapper.Map([waiting]) == TrayState.NeedsAttention,
                "The watch refusal did not give the pair one notice and ask for attention");
        }
        await StageLimit.Until("the watch notice clears automatically", () => world.Definition(Id).LastError == null);
        await world.Settle();
        Check.Require(await InDropbox(world, Leaf) != null, "The pair did not sync once there were watches again");
        Check.Require(Waits() == world.RepairCount(LogLine.InProgressOutcome) - 1, "Expected one wait for each refused walk before the successful one");
        var resumed = await Status();
        Check.Require(resumed is { Notices: 0, ObservationAttached: true } && PairStateMapper.Map([resumed]) == TrayState.Watching,
            "The watched pair still needs attention");
    }

    // Detaching closes the queue under a running walk.
    internal static async Task ClosedQueue(TestHost world)
    {
        await world.Open(); await world.Add(Id);
        foreach (var name in new[] { "first", "second" }) Directory.CreateDirectory(At(world, name));
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load() with { StoreBatchRows = 1 }, world.Disk.Files);
        try { await foreach (var _ in observer.WalkAsync(pair, new(pair, DriveType.Fixed), null, default)) observer.Detach(Id); }
        catch (IOException) { return; }
        throw new InvalidDataException("The walk went on after its queue was closed");
    }

    // A folder is moved while the app is closed to a place that does not let its facts be read: nothing there shows which folder it is, so its old name
    // counts as deleted. It stays on the phone, and is in Dropbox again once its facts can be read.
    internal static async Task MovedWithoutFacts(TestHost world)
    {
        const string before = "before", closed = "closed", after = closed + "/after";
        await world.Open(); await world.Add(Id);
        foreach (var name in new[] { before, closed }) Directory.CreateDirectory(At(world, name));
        var (original, _) = await SyncedThenStopped(world, before + "/" + Leaf);
        Directory.Move(At(world, before), At(world, after));
        await world.Open();
        await WithoutFacts(world, closed, after, async () => {
            await world.Start();
            await Refused(world, after);
            await DeletionsRan(world);
            Check.Require(original != null && await InDropbox(world, before + "/" + Leaf) == null, "The deletion of the old name was held back for a folder without facts");
        });
        Touch(world, after);
        await world.Settle();
        Check.Require((await InDropbox(world, after + "/" + Leaf))?.Hash == original!.Hash && await InDropbox(world, before) == null, "The folder was not in Dropbox at its new name once its facts could be read");
        Check.Require(File.ReadAllText(At(world, after + "/" + Leaf)) == before + "/" + Leaf, "The moved folder was touched on the phone");
    }

    // The same while the pair runs, and a known folder whose facts are refused later.
    internal static async Task RefusedFacts(TestHost world)
    {
        const string before = "before", after = "after";
        await world.Open(); await world.Add(Id);
        var pair = world.Definition(Id);
        var store = world.Store.Observed;
        MakeFolder(world, before);
        LocalSeen Seen(string path) => new(path, world.Disk.Files.Read(pair, path));
        ItemRow? Row(string path) => world.Store.Pairs.Find(Id, PathNames.Key(path));
        var folder = Seen(before);
        // Linux limits.h NAME_MAX is 255 bytes: the lookup of a longer name fails, which is no proof that nothing is there.
        string refused = new('x', 256), known = new('y', 256);
        await store.ApplyLocalAsync(Id, [folder, Seen(before + "/" + Leaf), new(known, folder.Facts! with { FileId = folder.Facts.FileId + 1 })], null, default);
        Task Record(params (string, bool)[] paths) => ObservationRecorder.ApplyAsync(store, SettingsParser.Load().StoreBatchRows, pair,
            new(pair, DriveType.Fixed), Reports(paths), new(1, 1), world.Disk.Files, path => throw new InvalidDataException("Listed " + path), default);

        await Record((known, false));
        Check.Require(Row(known)?.Local is { IsFolder: true, Size: < 0 } local && local.FileId == folder.Facts.FileId + 1, "A failed lookup forgot which folder it was");

        Directory.Move(At(world, before), At(world, after));
        await Record((before, false), (refused, true));
        Check.Require(Row(before)?.Local == null && Row(before + "/" + Leaf)?.Local == null, "The deletion of a folder was held back beside an arrival without facts");

        await Record((after, false));
        Check.Require(Row(before) is not { Local: not null } && Row(after)?.Local == folder.Facts, "The folder kept its old name after it was found at the new one");
        await LogsUnlisted(world, pair, after);
    }

    // A file took the place of a folder, and first only a folder that stood in it is reported. Its name cannot be proved, so it stays the folder
    // it was, unread, until the file above it is reported.
    internal static async Task UnprovedName(TestHost world)
    {
        const string above = "above", child = above + "/caf\u00e9";
        await world.Open(); await world.Add(Id);
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(Id, PathNames.Key(path))?.Local;
        Directory.CreateDirectory(At(world, child));
        var known = world.Seen(child);
        await StageLimit.Run("the store takes the phone's rows", ct => world.Store.Observed.ApplyLocalAsync(Id, [world.Seen(above), known], null, ct));
        Check.Require(Stored(child) is { IsFolder: true, Size: >= 0, FileId: not 0 } stored && stored == known.Facts, "The fixture's folder was not stored");
        // Moved, not deleted: a deleted folder's number could be given to the file.
        Directory.Move(At(world, above), Path.Combine(world.Disk.Root, "replaced"));
        File.WriteAllText(At(world, above), above);
        var pair = world.Definition(Id);
        Task Record(string path) => StageLimit.Run("the round ends", ct => ObservationRecorder.ApplyAsync(world.Store.Observed, 1, pair,
            new(pair, DriveType.Fixed), Reports([(path, false)]), new(1, 1), world.Disk.Files, _ => true, ct));

        await Record(child);
        Check.Require(Stored(child) is { IsFolder: true, Size: < 0 } unread && unread.FileId == known.Facts!.FileId, "A name that cannot be proved was not kept as the unread folder it was: " + Stored(child));
        await Record(above);
        Check.Require(Stored(above) is { IsFolder: false, Size: >= 0 } && Stored(child) == null, "The folder stayed below the file that took the place above it");
    }

    // A folder that the store does not know loses its rights, and then no name beside it can be looked up. Its report still says that it is a folder, so
    // only a rule for folders hides it. A file that took the name of a new folder is a file. A folder that took the name of a deleted file is a folder, also
    // when that file was still open and its late close is reported under the name.
    internal static async Task UnknownWithoutRights(TestHost world, IgnoreRule.KindName? rule)
    {
        const string closed = "closed", item = closed + "/item", replaced = closed + "/replaced", late = closed + "/late";
        await world.Open(); await world.Add(Id);
        if (rule is { } kind)
            await StageLimit.Run("the store takes the rule", ct => world.Store.Pairs.SetRulesAsync(Id, rules => rules with { Ignores = [new(kind, PathNames.Name(item))] }, ct));
        Directory.CreateDirectory(At(world, item));
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(Id, PathNames.Key(path))?.Local;
        var pair = world.Definition(Id);
        var scope = new PathScope(pair, DriveType.Fixed);
        UnixFileMode rights = File.GetUnixFileMode(At(world, closed)), inner = File.GetUnixFileMode(At(world, item));
        try
        {
            using var open = new FileStream(At(world, late), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
            var start = observer.Head();
            // The rows of the walk are not stored.
            await StageLimit.Run("the folder is walked", async ct => { await foreach (var _ in observer.WalkAsync(pair, scope, null, ct)) { } });
            File.SetUnixFileMode(At(world, item), UnixFileMode.None);
            Directory.CreateDirectory(At(world, replaced));
            Directory.Delete(At(world, replaced));
            File.WriteAllText(At(world, replaced), replaced);
            File.Delete(At(world, late));
            Directory.CreateDirectory(At(world, late));
            open.Dispose();
            // path_resolution(7): without search permission no name in the folder can be looked up.
            File.SetUnixFileMode(At(world, closed), UnixFileMode.UserRead);
            string? lost = null;
            await StageLimit.Run("the observation is attached", ct => observer.AttachAsync(pair, () => scope, start, () => { }, (cause, _) => lost = cause, ct));
            Check.Require(lost == null, "Lost the observation: " + lost);
            Check.Require(Stored(replaced) is { IsFolder: false, Size: < 0 }, "The file at the name of a folder was not stored as an unread file: " + Stored(replaced));
            Check.Require(Stored(late) is { IsFolder: true, Size: < 0 }, "The late close of a deleted file named the kind of the folder at its name: " + Stored(late));
            if (rule == IgnoreRule.KindName.FolderName) Check.Require(Stored(item) == null, "A rule for a folder name did not hide the folder: " + Stored(item));
            else Check.Require(Stored(item) is { IsFolder: true, Size: < 0 }, "The folder was not stored as an unread folder: " + Stored(item));
        }
        finally { File.SetUnixFileMode(At(world, closed), rights); File.SetUnixFileMode(At(world, item), inner); }
    }

    // A folder without permission is never watched: each try to list it, by a walk or after a change, logs the system's reason once.
    private static async Task LogsUnlisted(TestHost world, PairDef pair, string closed)
    {
        var scope = new PathScope(pair, DriveType.Fixed);
        var rights = File.GetUnixFileMode(At(world, closed));
        File.SetUnixFileMode(At(world, closed), UnixFileMode.None);
        try
        {
            string? reason = null, lost = null;
            try { Directory.GetFileSystemEntries(Path.Combine(pair.LocalRoot, closed)); }
            catch (UnauthorizedAccessException e) { reason = LogLine.Of("Issue", "Walk", closed, Id, nameof(RecordKind.Failed), e); }
            Check.Require(reason != null, "The fixture's storage ignores permissions");
            var lines = new List<string>();
            await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files, new PollLog(lines.Add));
            var start = observer.Head();
            await foreach (var batch in observer.WalkAsync(pair, scope, null, default))
                await world.Store.Observed.ApplyLocalAsync(Id, batch.Seen, null, default);
            Check.Require(lines.SequenceEqual([reason!]), "The walk does not say once why the folder cannot be listed: " + string.Join(" / ", lines));
            Touch(world, closed);
            await observer.AttachAsync(pair, () => scope, start, () => { }, (cause, _) => lost = cause, default);
            Check.Require(lost == null && lines.SequenceEqual([reason!, reason!]), "The change does not say once why the folder cannot be listed: " + string.Join(" / ", lines.Append(lost)));
        }
        finally { File.SetUnixFileMode(At(world, closed), rights); }
    }

    // Another folder took the place of a synced one while its facts are refused. Its file has the name of an old one, which it replaces.
    internal static async Task ReplacedWithoutFacts(TestHost world)
    {
        const string closed = "closed", folder = closed + "/folder", same = folder + "/" + Leaf, left = folder + "/left", changed = "another content";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, folder));
        foreach (var file in new[] { same, left }) File.WriteAllText(At(world, file), Leaf);
        await world.Start(); await world.Settle();
        RemoteFacts? original = await InDropbox(world, same), kept = await InDropbox(world, left);
        await world.Stop();
        // Moved, not deleted: a deleted folder's number could be given to the new one.
        Directory.Move(At(world, folder), Path.Combine(world.Disk.Root, "replaced"));
        Directory.CreateDirectory(At(world, folder));
        File.WriteAllText(At(world, same), changed);
        await world.Open();
        await WithoutFacts(world, closed, folder, async () => {
            await world.Start();
            await Refused(world, folder);
            await DeletionsRan(world);
            Check.Require(original != null && kept != null && await InDropbox(world, same) == original && await InDropbox(world, left) == kept,
                "What a folder without facts held counted as deleted");
        });
        Touch(world, folder);
        await world.Settle();
        Check.Require(await InDropbox(world, same) is { } sent && sent.Id == original!.Id && sent.Size == changed.Length, "The file of the new folder was not sent, or the old one was deleted for it");
        Check.Require(await InDropbox(world, left) == null, "A file of the folder that was taken away was taken for one of the new folder");
    }

    // A folder that syncs again cannot be scanned, because it cannot be listed or because the folder above it cannot: it is scanned once, and
    // time never scans it again. Meanwhile the rest of the pair syncs under the same watches, and the folder syncs once a change lets it be read.
    internal static async Task RefusedRange(TestHost world, bool above)
    {
        const string closed = "closed", again = closed + "/again", phone = again + "/phone", cloud = again + "/cloud";
        var refused = above ? closed : again;
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, again));
        await world.Start(); await world.Settle(); await world.Stop();
        File.WriteAllText(At(world, phone), phone);
        void Send(string path) => world.Accounts[Id].User.Create(PathNames.RootedDropboxPath(world.Definition(Id).RemoteRoot, path), [1]);
        var lost = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await world.Open(observer => { ((ChangeObserver)observer).ObservationLost += (_, reason, _) => lost.Enqueue(reason); return observer; });
        Send(cloud);
        await world.Store.Pairs.SetRulesAsync(Id, rules => rules with { FirstSyncs = [new(again, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)] }, default);
        void RequireObserved() => Check.Require(lost.IsEmpty, "The refused folder ended the observation of its pair: " + string.Join(" / ", lost));
        var rights = File.GetUnixFileMode(At(world, refused));
        try
        {
            File.SetUnixFileMode(At(world, refused), UnixFileMode.None);
            await world.Start();
            await Refused(world, again);
            await Until("the scan was skipped", () => Task.FromResult(world.Store.Pairs.Find(Id, PathNames.Key(again))?.Tries > 0));
            var scans = world.RepairCount(LogLine.InProgressOutcome);
            foreach (var tries in new[] { 1, 2 })
            {
                // The folder above has tries of its own by time, which scan nothing.
                if (above) await Until("try " + tries, () => Task.FromResult(world.Store.Pairs.Find(Id, PathNames.Key(closed))?.Tries >= tries));
                string sent = "phone" + tries, received = "cloud" + tries;
                File.WriteAllText(At(world, sent), sent);
                Send(received);
                await Until("changes beside the refused folder sync", async () => await InDropbox(world, sent) != null && File.Exists(At(world, received)));
            }
            RequireObserved();
            Check.Require(world.Store.Pairs.Find(Id, PathNames.Key(again))?.Tries == 1 && world.RepairCount(LogLine.InProgressOutcome) == scans, "The refused folder was scanned again without a change, a start or Retry");
            Check.Require(world.Definition(Id).Rules.FirstSyncs is [{ Scanned: false }] && await InDropbox(world, cloud) != null && await InDropbox(world, phone) == null,
                "The refused folder counts as scanned, or something in it was synced or deleted");
        }
        finally { File.SetUnixFileMode(At(world, refused), rights); }
        Touch(world, refused);
        await Until("the folder syncs once it can be read", async () => await InDropbox(world, phone) != null && File.Exists(At(world, cloud)));
        await world.Settle();
        RequireObserved();
        Check.Require(world.Definition(Id).Rules.FirstSyncs.Count == 0 && world.Store.Pairs.VisibleNotice(Id, again) == null, "The folder was not scanned, or kept its notice, once it could be read");
    }

    // A left-out folder is ticked again and can be listed, but gets no watch, while Dropbox lists it whole. Nothing in it syncs until it
    // can be read. What was changed in it on either side while it was left out is then decided by the user's choices. With Respect deletes a file
    // that has two versions then keeps both until the user names one in its notice.
    internal static async Task UnwatchedRange(TestHost world, string differs, string oneSide)
    {
        const string again = "again", gone = again + "/gone", edited = again + "/edited", phone = again + "/phone", cloud = again + "/cloud", deleted = again + "/deleted", edit = "edited on the phone";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, again));
        foreach (var file in new[] { gone, edited, deleted }) File.WriteAllText(At(world, file), file);
        var watched = await StartedWatches(world);
        RemoteFacts? first = await InDropbox(world, gone), second = await InDropbox(world, edited), third = await InDropbox(world, deleted);
        Check.Require(first != null && second != null && third != null, "The fixture's files were not synced");
        await world.Save(Id, again, FolderStateChange.NotSynced);
        await world.Settle();
        await world.Stop(); // The folder has a watch until the pair starts again.
        await WatchesGone(watched);
        File.WriteAllText(At(world, phone), phone); // Before the deletion: a deleted file's number could be given to it.
        File.Delete(At(world, gone));
        File.WriteAllText(At(world, edited), edit);
        // Each fault on its own: one that was found first does not hide the others.
        var faults = new List<string>();
        void Expect(bool met, string fault) { if (!met) faults.Add(fault); }
        await world.Open();
        world.Accounts[Id].User.Create(PathNames.RootedDropboxPath(world.Definition(Id).RemoteRoot, cloud), [1]);
        world.Accounts[Id].User.Delete(PathNames.RootedDropboxPath(world.Definition(Id).RemoteRoot, deleted));
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start(); await world.Settle();
            Expect(File.Exists(At(world, deleted)) && await InDropbox(world, deleted) == null, "The deletion in Dropbox reached the phone while the folder was not synced");
            await world.Call("pair.setExclusion", new SetExclusion(Id, [new(again, FolderStateChange.Synced, differs, oneSide)]));
            await Refused(world, again);
            await DeletionsRan(world); // The scan has ended too: the pair does one after the other.
            Expect(await InDropbox(world, gone) == first && await InDropbox(world, edited) == second && await InDropbox(world, cloud) != null && await InDropbox(world, phone) == null &&
                await InDropbox(world, deleted) == null && File.Exists(At(world, deleted)) && !File.Exists(At(world, gone)) && !File.Exists(At(world, cloud)) && File.Exists(At(world, phone)) && File.ReadAllText(At(world, edited)) == edit,
                "Something in the folder was synced or deleted before it could be read");
        }
        Touch(world, again);
        await world.Settle();
        if (oneSide == FolderStateChange.Respect)
        {
            Expect(File.ReadAllText(At(world, edited)) == edit && await InDropbox(world, edited) == second &&
                world.Store.Pairs.VisibleNotice(Id, edited)?.LastError == nameof(TextKey.FailChooseVersion), "The two versions of the edited file did not wait for a choice");
            var chosen = await world.Reply("item.chooseDropbox", new ItemPath(Id, edited, nameof(TextKey.FailChooseVersion)));
            Expect(chosen.Status == ApiResult.Ok, "The version in Dropbox could not be chosen: " + chosen.Status);
            await world.Settle();
        }
        bool phoneWins = differs == OptionKeys.PcValue, match = oneSide == FolderStateChange.Match, inDropboxStays = !match || !phoneWins, onPhoneStays = !match || phoneWins, deletedStays = onPhoneStays && oneSide != FolderStateChange.Respect;
        // The files of one side: with Match exactly only those of the side that wins stay, and with Respect deletes both deletions count.
        foreach (var (path, stays) in new[] { (gone, inDropboxStays && oneSide != FolderStateChange.Respect), (cloud, inDropboxStays), (phone, onPhoneStays), (deleted, deletedStays) })
        {
            bool onPhone = File.Exists(At(world, path)), inDropbox = await InDropbox(world, path) != null;
            Expect(onPhone == stays && inDropbox == stays, $"{path} should {(stays ? "be on both sides" : "be gone")}: on the phone={onPhone}, in Dropbox={inDropbox}");
        }
        Expect(!File.Exists(At(world, phone)) || File.ReadAllText(At(world, phone)) == phone && (await InDropbox(world, phone))?.Size == phone.Length, "Another file stands at the name of the phone's new one");
        Expect((deletedStays ? new[] { At(world, deleted) } : Directory.GetDirectories(world.Disk.State, ResourceNames.RootBinFolder).SelectMany(bin => Directory.GetFiles(bin, PathNames.Name(deleted), SearchOption.AllDirectories)).ToArray()) is [var kept] && File.Exists(kept) &&
            File.ReadAllBytes(kept).SequenceEqual(System.Text.Encoding.UTF8.GetBytes(deleted)) && (!deletedStays || (await InDropbox(world, deleted))?.Hash == third?.Hash),
            "The file deleted in Dropbox has other bytes, or is not in the phone's bin");
        var winner = phoneWins ? edit : edited;
        Expect(File.ReadAllText(At(world, edited)) == winner && (await InDropbox(world, edited))?.Size == winner.Length, "The other version of the edited file won");
        Expect(world.Definition(Id).Rules.FirstSyncs.Count == 0 && world.Store.Pairs.VisibleNotice(Id, again) == null, "The folder did not finish, or kept its notice, once it could be read");
        Check.Require(faults.Count == 0, string.Join(" / ", faults));
    }

    // A left-out folder is ticked again with the choice that Dropbox wins, and is read. A folder in it gets no watch, which keeps the choice pending.
    // At the next start the folder itself gets none, and a file in it is edited. That edit came after the scan, so the choice does not decide it:
    // it stays, also when Dropbox has an older edit of the same file.
    internal static async Task ClosedAgain(TestHost world, bool bothSides)
    {
        const string again = "again", inner = again + "/inner", edited = again + "/edited", phone = again + "/phone", edit = "edited on the phone";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, inner));
        File.WriteAllText(At(world, edited), edited);
        var watched = await StartedWatches(world);
        await world.Save(Id, again, FolderStateChange.NotSynced);
        await world.Settle();
        await world.Stop(); // The folders have a watch until the pair starts again.
        await WatchesGone(watched);
        File.WriteAllText(At(world, phone), phone);
        void RequirePending() => Check.Require(world.Definition(Id).Rules.FirstSyncs is
            [{ Path: again, Differs: FirstRunPolicy.DropboxWins, OneSide: OneSidePolicy.RespectDeletes, Scanned: true }], "The user's choice is not pending after its scan, so the case does not test it");
        await world.Open();
        using (new WatchLimit(world, left: 2)) // The pair's own folder and the ticked one.
        {
            await world.Start(); await world.Settle();
            await world.Call("pair.setExclusion", new SetExclusion(Id, [new(again, FolderStateChange.Synced, OptionKeys.DropboxValue, FolderStateChange.Respect)]));
            await Refused(world, inner);
            await Until("the ticked folder is read", async () => await InDropbox(world, phone) != null);
            RequirePending();
            await world.Stop();
        }
        await WatchesGone(watched);
        await world.Open();
        using (new WatchLimit(world, left: 1)) // The pair's own folder.
        {
            await world.Start();
            await Refused(world, again);
            RequirePending();
            File.WriteAllText(At(world, edited), edit);
            if (bothSides) world.Accounts[Id].User.Edit(PathNames.RootedDropboxPath(world.Definition(Id).RemoteRoot, edited), [1], DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
            var before = await InDropbox(world, edited);
            await DeletionsRan(world);
            Check.Require(await InDropbox(world, edited) == before && File.ReadAllText(At(world, edited)) == edit, "The file was synced before its folder could be read");
            RequirePending();
        }
        Touch(world, again);
        await world.Settle();
        Check.Require(File.ReadAllText(At(world, edited)) == edit && (await InDropbox(world, edited))?.Size == edit.Length, "An edit made after the scan lost to the choice of the user");
        Check.Require(world.Definition(Id).Rules.FirstSyncs.Count == 0 && new[] { again, inner }.All(path => world.Store.Pairs.VisibleNotice(Id, path) == null), "The folder did not finish, or a notice stayed, once it could be read");
    }

    // The pair's own folder cannot be listed when a folder in it is scanned: that is no failure of the folder, so the scan fails as a whole.
    internal static async Task RefusedRangeRoot(TestHost world)
    {
        const string again = "again";
        await world.Open(); await world.Add(Id);
        Directory.CreateDirectory(At(world, again));
        var pair = world.Definition(Id);
        await using var observer = new ChangeObserver(world.Store.Observed, SettingsParser.Load(), world.Disk.Files);
        var rights = File.GetUnixFileMode(world.Parent);
        try
        {
            File.SetUnixFileMode(world.Parent, UnixFileMode.None);
            await SyncShark.Core.Loop.Repair.RunAsync(pair, observer, world.Store.Observed, world.Accounts[Id], false, again, world, default);
        }
        catch (Exception e) when (LocalErrors.RootReadCause(e) != null)
        {
            Check.Require(world.Store.Pairs.Find(Id, PathNames.Key(again))?.Local == null, "A pair folder that cannot be read was taken for the folder's own failure");
            return;
        }
        finally { File.SetUnixFileMode(world.Parent, rights); }
        throw new InvalidDataException("The scan went on without the pair's own folder");
    }

    // Something is deleted or moved in a synced folder while the folder cannot be listed. Once it has been listed whole again, what is missing in it
    // counts as gone, without a walk of the pair; before that nothing does, and what a subfolder held that stays unread never does.
    internal static async Task GoneWhileUnread(TestHost world)
    {
        const string folder = "folder", closed = folder + "/closed", other = "other";
        const string left = folder + "/left", gone = folder + "/gone", moved = folder + "/moved", unknown = closed + "/gone", target = other + "/moved";
        await world.Open(); await world.Add(Id);
        foreach (var path in new[] { closed, other }) Directory.CreateDirectory(At(world, path));
        foreach (var file in new[] { left, gone, moved, unknown }) File.WriteAllText(At(world, file), file);
        await world.Start(); await world.Settle();
        RemoteFacts? kept = await InDropbox(world, left), hidden = await InDropbox(world, unknown), sent = await InDropbox(world, moved);
        Check.Require(kept != null && hidden != null && sent != null, "The fixture's files were not synced");
        await world.Stop();
        UnixFileMode rights = File.GetUnixFileMode(At(world, folder)), inner = File.GetUnixFileMode(At(world, closed));
        File.Delete(At(world, unknown));
        try
        {
            File.SetUnixFileMode(At(world, closed), UnixFileMode.None);
            // Without the right to read, a folder cannot be listed, but what is in it can be deleted and moved by name.
            File.SetUnixFileMode(At(world, folder), UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Delete(At(world, gone));
            File.Move(At(world, moved), At(world, target));
            await world.Open(); await world.Start();
            await Refused(world, folder);
            Touch(world, folder); // Its next change does not make it readable.
            await DeletionsRan(world);
            Check.Require(await InDropbox(world, gone) != null && await InDropbox(world, moved) != null, "What was missing in a folder that could not be listed counted as deleted");
            var walks = world.RepairCount(LogLine.InProgressOutcome);
            File.SetUnixFileMode(At(world, folder), rights);
            Touch(world, folder);
            await Until("what is missing in the folder is deleted", async () => await InDropbox(world, gone) == null && await InDropbox(world, moved) == null);
            await Until("the moved file arrives", async () => (await InDropbox(world, target))?.Hash == sent!.Hash);
            await DeletionsRan(world);
            Check.Require(await InDropbox(world, left) == kept && await InDropbox(world, unknown) == hidden, "A file that is still there, or one in the folder that stays unread, counted as deleted");
            Check.Require(world.RepairCount(LogLine.InProgressOutcome) == walks, "Reading the one folder walked the pair");
        }
        finally { File.SetUnixFileMode(At(world, folder), rights); File.SetUnixFileMode(At(world, closed), inner); }
    }

    // While a folder that was unread is listed, and after a listing that ends in the middle, the store holds what it held before. After a refused
    // listing it holds the folder as unread with its new number.
    internal static async Task ReadAgain(TestHost world, bool arrival)
    {
        const string folder = "folder", inner = folder + "/inner", old = folder + "/old";
        await world.Open(); await world.Add(Id);
        var pair = world.Definition(Id);
        var store = world.Store.Observed;
        Directory.CreateDirectory(At(world, inner));
        LocalFacts now = world.Disk.Files.Read(pair, folder)!, before = now with { FileId = long.MaxValue };
        LocalFacts? Stored(string path) => world.Store.Pairs.Find(Id, PathNames.Key(path))?.Local;
        void RequireBefore(string when) => Check.Require(Stored(folder) is { IsFolder: true, Size: < 0 } unread && unread.FileId == before.FileId && Stored(old) != null,
            "The old folder and its file had ended " + when);
        void RequireUnread(string when) =>
            Check.Require(Stored(folder) is { IsFolder: true, Size: < 0 } unread && unread.FileId == now.FileId, "The folder was not unread with its new number " + when);
        // One row in each batch, so the listing has rows before its end.
        Task Record(Func<string, bool> watch) => ObservationRecorder.ApplyAsync(store, 1, pair, new(pair, DriveType.Fixed), Reports([(folder, arrival)]), new(1, 1), world.Disk.Files, watch, default);
        await store.ApplyLocalAsync(Id, [new(folder, before), new(old, new(false, long.MaxValue - 1, 1, 1))], null, default);
        await store.ApplyLocalAsync(Id, [new(folder, LocalFacts.Unread(true, listedId: before.FileId))], null, default);

        var ended = false;
        try
        {
            await Record(path => {
                if (path != folder) throw new IOException(path);
                RequireBefore("while the new one was listed");
                return true;
            });
        }
        catch (IOException e) when (e.Message == inner) { ended = true; }
        Check.Require(ended, "The listing did not end in the middle");
        Check.Require(Stored(inner) == null, "Something of a listing that ended in the middle was stored");
        RequireBefore("after a listing that ended in the middle");

        await Record(_ => false);
        RequireUnread("after a refused listing");
        Check.Require(Stored(old) == null, "The old folder's file was still stored when the new folder was");

        await Record(_ => true);
        Check.Require(Stored(folder) == now && Stored(inner) is { Size: >= 0 }, "The folder was not read after its listing succeeded");

        // After Retry its scan leaves the folder unread: the pair can act before the round that follows, so nothing in the folder may be readable until then.
        const string arrived = folder + "/arrived";
        File.WriteAllText(At(world, arrived), arrived);
        await store.ApplyLocalAsync(Id, [new(folder, LocalFacts.Unread(true, listedId: now.FileId))], null, default);
        await world.Store.Pairs.SetRulesAsync(Id, rules => rules with { FirstSyncs = [] }, default);
        await using var observer = new ChangeObserver(store, SettingsParser.Load(), world.Disk.Files);
        var scan = await SyncShark.Core.Loop.Repair.RunAsync(pair, observer, store, world.Accounts[Id], false, folder, world, default);
        Check.Require(scan.LocalComplete && scan.RemoteComplete && Stored(arrived) == null, "The scan did not end, or a file in the folder was readable before the round");
        RequireUnread("after the scan");
        string? lost = null;
        await observer.AttachAsync(pair, () => new(pair, DriveType.Fixed), scan.LocalStart, () => { }, (cause, _) => lost = cause, default);
        Check.Require(lost == null && Stored(folder) == now && Stored(arrived) is { Size: >= 0 }, "The round after the scan did not read the folder: " + lost);

        // Retry of an unread folder whose name holds a backslash: the round looks a recorded spelling up on the phone, where it is not the name, so the
        // folder is not handed to it. The scan reads the folder as it did before, and the folder is not stored as gone.
        const string slash = @"back\slash", leaf = "arrived";
        Directory.CreateDirectory(At(world, slash));
        File.WriteAllText(At(world, slash + "/" + leaf), leaf);
        LocalFacts slashNow = world.Disk.Files.Read(pair, slash)!;
        string storedSlash = RelativePaths.StoredPath(slash), storedLeaf = RelativePaths.StoredPath(slash + "/" + leaf);
        await store.ApplyLocalAsync(Id, [new(storedSlash, LocalFacts.Unread(true, listedId: slashNow.FileId))], null, default);
        await using var slashObserver = new ChangeObserver(store, SettingsParser.Load(), world.Disk.Files);
        var slashScan = await SyncShark.Core.Loop.Repair.RunAsync(pair, slashObserver, store, world.Accounts[Id], false, storedSlash, world, default);
        Check.Require(slashScan.LocalComplete && slashScan.RemoteComplete, "The scan of the folder whose name holds a backslash did not end");
        string? slashLost = null;
        await slashObserver.AttachAsync(pair, () => new(pair, DriveType.Fixed), slashScan.LocalStart, () => { }, (cause, _) => slashLost = cause, default);
        Check.Require(slashLost == null && Stored(storedSlash) == slashNow && Stored(storedLeaf) is { Size: >= 0 },
            "Retry did not read the folder whose name holds a backslash, or stored it as gone: " + slashLost);
    }

    private static string At(TestHost world, string path) => Path.Combine(world.Parent, path);
    // Reported by the folder above it, as any change of the folder itself.
    private static void Touch(TestHost world, string folder) => Directory.SetLastWriteTimeUtc(At(world, folder), DateTime.UtcNow);
    private static async Task<RemoteFacts?> InDropbox(TestHost world, string path) =>
        (await world.Accounts[Id].ReadOneAsync(PathNames.RootedDropboxPath(world.Definition(Id).RemoteRoot, path), default)).Facts;

    // Makes the file and syncs it before the service stops: what Dropbox then holds of it, and what the session watched.
    private static async Task<(RemoteFacts? Sent, string[] Watched)> SyncedThenStopped(TestHost world, string file)
    {
        File.WriteAllText(At(world, file), file);
        var watched = await StartedWatches(world);
        var sent = await InDropbox(world, file);
        await world.Stop();
        return (sent, watched);
    }

    // An unread row keeps a retry deadline, so a pair that has one never settles: wait for the outcome itself.
    private static Task Until(string outcome, Func<Task<bool>> reached) => StageLimit.Run(outcome, async ct => {
        while (!await reached()) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
    });

    // Starts the pair: the folders its session watches, each as the end of its mark. The queue's and the watch's number before that can be used again.
    private static async Task<string[]> StartedWatches(TestHost world)
    {
        var others = MovedFileDeleteTests.WatchMarks().ToHashSet();
        await world.Start(); await world.Settle();
        string[] watched = [.. MovedFileDeleteTests.WatchMarks().Except(others).Select(mark => mark[mark.IndexOf(" ino:", StringComparison.Ordinal)..])];
        Check.Require(watched.Length != 0, "The session's watches are not listed");
        return watched;
    }

    // A stopped session closes its queue a little after its end, and a WatchLimit made before that leaves too many watches free. This waits until the
    // session's marks are gone from the listing, which does not prove that the system has given their places back at that moment.
    private static async Task WatchesGone(string[] watched)
    {
        string[] left = [];
        try
        {
            await Until("the watches of the session before are gone", () => {
                left = [.. MovedFileDeleteTests.WatchMarks().Where(mark => watched.Any(folder => mark.EndsWith(folder, StringComparison.Ordinal)))];
                return Task.FromResult(left.Length == 0);
            });
        }
        catch (TimeoutException e) { throw new TimeoutException(e.Message + ", left: " + string.Join(" / ", left), e); }
    }

    private static Task Refused(TestHost world, string folder) => Until("notice of " + folder, () => Task.FromResult(
        world.Store.Pairs.Find(Id, PathNames.Key(folder))?.Local is { IsFolder: true, Size: < 0 } && world.Store.Pairs.VisibleNotice(Id, folder) != null));

    // Runs while no name in the closed folder can be looked up, item among them.
    private static async Task WithoutFacts(TestHost world, string closed, string item, Func<Task> run)
    {
        var rights = File.GetUnixFileMode(At(world, closed));
        // path_resolution(7): without search permission a folder still lists its names, but no name in it can be looked up.
        File.SetUnixFileMode(At(world, closed), UnixFileMode.UserRead);
        try
        {
            try { LocalInventory.Read(At(world, item)); throw new InvalidDataException("The fixture's storage ignores permissions"); }
            catch (UnauthorizedAccessException) { }
            var pair = world.Definition(Id);
            var listed = false;
            await foreach (var batch in LocalInventory.Walk(pair, new(pair, DriveType.Fixed), null, static (_, name, _, _) => Task.FromResult(name),
                static _ => true, SettingsParser.Load().StoreBatchRows, default))
                listed |= batch.Seen.Any(row => row.Path == item && row.Facts is { IsFolder: true, Size: < 0 });
            Check.Require(listed, "One refused look-up ended the listing of its folder");
            await run();
        }
        finally { File.SetUnixFileMode(At(world, closed), rights); }
    }

    // A later deletion reached Dropbox, so one that was wrongly due before it has too.
    private static async Task DeletionsRan(TestHost world)
    {
        const string mark = "mark";
        File.WriteAllText(At(world, mark), mark);
        await Until("mark sent", async () => await InDropbox(world, mark) != null);
        File.Delete(At(world, mark));
        await Until("mark deleted", async () => await InDropbox(world, mark) == null);
    }

    /// <summary>Uses up this app's inotify watches, except for a number left free, until disposed.</summary>
    private sealed class WatchLimit : IDisposable
    {
        // The lowest limit the kernel sets (fs/notify/inotify/inotify_user.c), so each queue takes at least that many.
        private const int Files = 8192;
        internal const int NoSpace = 28; // asm-generic/errno-base.h ENOSPC: the limit of watches is reached.
        private const uint DeleteSelf = 0x400; // linux/inotify.h
        [DllImport("libc", SetLastError = true)] private static extern int inotify_init1(int flags);
        [DllImport("libc", SetLastError = true)] private static extern int inotify_add_watch(SafeFileHandle fd, string path, uint mask);
        [DllImport("libc", SetLastError = true)] private static extern int inotify_rm_watch(SafeFileHandle fd, int wd);
        private readonly List<SafeFileHandle> queues = [];

        internal WatchLimit(TestHost world, int left)
        {
            var folder = Directory.CreateDirectory(Path.Combine(world.Disk.State, "watched")).FullName;
            var files = Enumerable.Range(0, Files).Select(n => Path.Combine(folder, n.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            foreach (var file in files) File.WriteAllBytes(file, []);
            try
            {
                var taken = new Stack<(SafeFileHandle Queue, int Watch)>();
                while (Fill(files, taken)) { }
                for (; left > 0; left--)
                {
                    var (queue, watch) = taken.Pop();
                    if (inotify_rm_watch(queue, watch) != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
            }
            catch { Dispose(); throw; }
        }

        // False once the limit is reached.
        private bool Fill(string[] files, Stack<(SafeFileHandle, int)> taken)
        {
            var raw = inotify_init1(0);
            if (raw < 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "No queue left before the limit of watches was reached");
            var queue = new SafeFileHandle((IntPtr)raw, true);
            queues.Add(queue);
            foreach (var file in files)
            {
                var watch = inotify_add_watch(queue, file, DeleteSelf);
                if (watch >= 0) { taken.Push((queue, watch)); continue; }
                var error = Marshal.GetLastPInvokeError();
                return error == NoSpace ? false : throw new Win32Exception(error);
            }
            return true;
        }

        public void Dispose() { foreach (var queue in queues) queue.Dispose(); }
    }
}
