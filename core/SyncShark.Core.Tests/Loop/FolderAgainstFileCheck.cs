using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Act;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A folder that only this device has loses to a file of its name in Dropbox. While the bin refuses something in it the folder stays with its notice; then all of it is in the bin.
/// The folder with the reserved name is not seen: a file of that name is decided as if alone, and cannot take the folder's place.
/// What a rule ignores in Dropbox stays there when an item of the other kind takes its name on the PC.</summary>
internal static class FolderAgainstFileCheck
{
    private const string Item = "item", Free = Item + "/free", Held = Item + "/sub/held";

    // The choices of a first sync; the last one has a file that was deleted in Dropbox after its last change on the PC.
    private static readonly (FirstRunPolicy Differs, OneSidePolicy OneSide, bool DeletedLater)[] Choices =
    [
        (FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything, false), (FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, false),
        (FirstRunPolicy.LocalWins, OneSidePolicy.MatchExactly, false), (FirstRunPolicy.DropboxWins, OneSidePolicy.MatchExactly, false),
        (FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes, true),
    ];

    public static Task Run() => Check.All([new("an ordinary change", () => BinRefuses(null)), new("the folder syncs again", () => BinRefuses(Item)),
        .. from onPc in new[] { false, true } select new Check($"a file of the reserved name, made on the PC: {onPc}", () => FileOfReservedName(onPc)),
        .. from onPc in new[] { false, true } from c in Choices where onPc || !c.DeletedLater
           select new Check($"a file opposite the reserved folder, on the PC: {onPc}, {c}", () => FileAgainstReservedFolder(onPc, c.Differs, c.OneSide, c.DeletedLater)),
        .. from hidden in Enum.GetValues<Hidden>() from closed in new[] { false, true } select new Check($"ignored in Dropbox: {hidden}, app closed {closed}", () => IgnoredStays(hidden, closed)),
        .. from hidden in new[] { Hidden.Folder, Hidden.EmptyFolder, Hidden.File } select new Check($"not ignored: {hidden}", () => GoesWithoutARule(hidden)),
        new(nameof(RuleSavedWhileDeleteWaits), RuleSavedWhileDeleteWaits), new(nameof(ParentOfIgnoredGoes), ParentOfIgnoredGoes), new(nameof(ConfirmedRemovalGoes), ConfirmedRemovalGoes),
        .. from goneFirst in new[] { true, false } from held in new[] { false, true } select new Check($"left-out item two folders down deleted, before the file came: {goneFirst}, an ignored file beside it: {held}", () => LeftOutGoneBelow(goneFirst, held)),
        .. from nearlyFull in new[] { false, true } select new Check($"not downloaded while the folder stays, disk nearly full: {nearlyFull}", () => NotDownloadedWhileFolderStays(nearlyFull)),
        new(nameof(RuleSavedBetweenTwoItems), RuleSavedBetweenTwoItems), .. from arrives in new[] { false, true } select new Check($"{nameof(EmptiedSubfolderIsLookedAtOnce)}, a file comes in after the look: {arrives}", () => EmptiedSubfolderIsLookedAtOnce(arrives)),
        new(nameof(SubfolderWaitsForWhatIsBelow), SubfolderWaitsForWhatIsBelow), new(nameof(DropboxFolderTriesTheNextFile), DropboxFolderTriesTheNextFile),
        .. from folder in new[] { "z", "m/z" } from again in new[] { false, true } from beside in new[] { false, true }
           select new Check($"{nameof(ChoiceSavedBetweenTwoItems)}, {folder}, stopped and synced again: {again}, a left-out item beside: {beside}", () => ChoiceSavedBetweenTwoItems(folder, again, beside)),
        new(nameof(EachFolderAboveWaitsForWhatIsBelow), EachFolderAboveWaitsForWhatIsBelow), new(nameof(WaitingKeepsALaterTry), WaitingKeepsALaterTry)]);

    // What was synced under the name before a rule ignored it: a folder with a synced file, with one that only Dropbox has, or empty; or a file.
    private enum Hidden { Folder, FolderWithDropboxFile, EmptyFolder, ReservedFolder, File }
    private static string[] Files(Hidden hidden) => [hidden switch { Hidden.File => Item, Hidden.Folder or Hidden.ReservedFolder => Free, _ => Item + "/" }];
    private static Task Ignore(SyncedPair f, IgnoreRule.KindName kind, string name) => f.Publish(f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [new(kind, name)] }, default));
    private static RemoteSeen[] InDropbox(SyncedPair f) => [.. f.cloud.Snapshot(f.pair.RemoteRoot).Entries.OrderBy(e => e.Path, StringComparer.Ordinal)];

    // The user saves an item of the other kind under the name on the PC.
    private static async Task Replaced(SyncedPair f, string name, bool folder)
    {
        if (folder) { Directory.Delete(f.At(name), true); File.WriteAllBytes(f.At(name), [7, 7]); }
        else { File.Delete(f.At(name)); Directory.CreateDirectory(f.At(name)); }
        await f.Observe(f.Seen(name));
    }

    private static async Task IgnoredStays(Hidden hidden, bool closed)
    {
        var folder = hidden != Hidden.File; var name = Item;
        await using var f = await SyncedPair.Synced(Files(hidden));
        if (hidden == Hidden.ReservedFolder)
        {
            // Synced by a version that did not reserve the name yet.
            name = IgnoreRule.Reserved.Value;
            Directory.Move(f.At(Item), f.At(name)); f.cloud.User.Move("/Parent/" + Item, "/Parent/" + name);
            var from = Item.Length + 1;
            Store.SettingsFileChecks.Raw(f.db, $"UPDATE item SET local_name='{name}',remote_name='{name}' WHERE key='{PathNames.Key(Item)}'; UPDATE item SET key='{PathNames.Key(name)}'||substr(key,{from}),path='{name}'||substr(path,{from})");
        }
        else await Ignore(f, folder ? IgnoreRule.KindName.FolderName : IgnoreRule.KindName.FileName, name);
        if (hidden == Hidden.FolderWithDropboxFile) { f.cloud.User.Create("/Parent/" + Item + "/there", [5]); await f.ObserveDropbox(); }
        var before = InDropbox(f); var requests = OuterMoveFirstCheck.Count(f);
        await Replaced(f, name, folder);
        if (closed) await f.Reopen();
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        Check.Require(InDropbox(f).SequenceEqual(before), $"The ignored item in Dropbox changed: {string.Join(", ", f.sent)}");
        Check.Require(requests.Count == 0 && f.sent.Count == 0, $"Dropbox was asked for [{string.Join(", ", requests)}], done [{string.Join(", ", f.sent)}]");
        Check.Require(folder ? File.ReadAllBytes(f.At(name)).SequenceEqual(new byte[] { 7, 7 }) : Directory.Exists(f.At(name)), "The PC's item changed");
        Check.Require(f.Row(name) is { Remote: not null, Base: not null, LastError: nameof(TextKey.FailKindDiffers) } && await f.db.Observed.NextDueAsync(f.pair.Id, default) > f.db.NowMs, $"The waiting item is stored as {f.Row(name)}");
        Check.Require(!new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Any(), "Something went to the bin");
    }

    private static async Task GoesWithoutARule(Hidden hidden)
    {
        await using var f = await SyncedPair.Synced(Files(hidden));
        await Replaced(f, Item, hidden != Hidden.File);
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        await f.RequireSent([nameof(Op.DeleteRemote) + " " + Item, (hidden == Hidden.File ? nameof(Op.CreateRemoteFolder) : nameof(Op.Upload)) + " " + Item], Item);
    }

    // The rule is saved while the delete waits for its turn at Dropbox: the turn was planned with the rules from before. It is saved,
    // not published, so only the look at the saved rules can stop the delete.
    private static async Task RuleSavedWhileDeleteWaits()
    {
        await using var f = await SyncedPair.Synced(Free);
        await Replaced(f, Item, true);
        var before = InDropbox(f); var asked = 0;
        var writer = new Act.ActorChecks.Provider { Delete = async item =>
        {
            asked++; await f.db.Pairs.SetRulesAsync(f.pair.Id, r => r with { Ignores = [new(IgnoreRule.KindName.FolderName, Item)] }, default);
            return (await f.cloud.DeleteAsync([item], default)).Single();
        } };
        var actor = new Actor(f.pair, () => f.Published, f.db.Observed, f.db.Base, f.Files, f.cloud, writer, SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { },
            savedScope: f.Saved);
        await actor.RunAsync([new(Op.DeleteRemote, f.Row(Item)!)], true, default);
        Check.Require(asked == 1 && InDropbox(f).SequenceEqual(before), $"The folder ignored meanwhile went; asked {asked}");
    }

    private static async Task ParentOfIgnoredGoes()
    {
        await using var f = await SyncedPair.Synced(Free, Held);
        await Ignore(f, IgnoreRule.KindName.FolderName, "sub");
        Directory.Delete(f.At(Item), true); await f.Observe(f.Seen(Free), f.Seen(Item));
        await f.Turns();
        await f.RequireSent([nameof(Op.DeleteRemote) + " " + Item]);
        Check.Require(await f.InDropbox(Item) == null, "The deleted folder stayed in Dropbox");
    }

    // The left-out item is deleted here and its rule stays. With nothing else left in its folders Dropbox's file takes the name; an ignored file keeps
    // them, and only the folder that met the file has a notice.
    private static async Task LeftOutGoneBelow(bool goneFirst, bool held)
    {
        const string deep = Item + "/sub/deep", leftOut = deep + "/out", ignored = deep + "/lock";
        string[] synced = [Free, Item + "/sub/a", deep + "/b"];
        static byte[] Content(string path) => System.Text.Encoding.UTF8.GetBytes(path);
        await using var f = await SyncedPair.Synced(Content, [.. synced, leftOut]);
        f.Files = PcUser.Device(f.pc.OwnBin);
        await f.Exclude(leftOut); await Ignore(f, IgnoreRule.KindName.FileName, "lock");
        if (held) File.WriteAllBytes(f.At(ignored), Content(ignored));
        Task Gone() { File.Delete(f.At(leftOut)); return f.Observe(f.Seen(leftOut)); }
        if (goneFirst) await Gone();
        f.cloud.User.Delete("/Parent/" + Item); f.cloud.User.Create("/Parent/" + Item, [3]); await f.ObserveDropbox();
        if (!goneFirst) { await f.Turns(); Check.Require(File.Exists(f.At(leftOut)), "The left-out item went"); await Gone(); }
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f); await MovedAcrossPagesCheck.Retried(f);
        var sent = string.Join(", ", f.sent);
        var notices = await f.db.Notices.NoticesAsync(f.pair.Id, default).Select(n => n.Path + " " + n.Error).ToArrayAsync();
        Check.Require(new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Order().SequenceEqual(synced.Select(p => VersionLedger.Id(Content(p))).Order()), "The bin does not hold exactly the synced files: " + sent);
        Check.Require(f.db.Pairs.Find(f.pair.Id)!.Rules.Exclusions.Select(e => e.Path).SequenceEqual([leftOut]), "The rule did not stay");
        if (held) Check.Require(File.ReadAllBytes(f.At(ignored)).SequenceEqual(Content(ignored)) && notices.SequenceEqual([Item + " " + nameof(TextKey.FailKindDiffers)]), $"The ignored file or the one notice is not there: [{string.Join(", ", notices)}]; {sent}");
        else Check.Require(File.Exists(f.At(Item)) && File.ReadAllBytes(f.At(Item)).SequenceEqual(new byte[] { 3 }) && f.Row(Item)?.Base != null, $"Dropbox's file did not come: {f.Row(Item)}; {sent}");
        Check.Require(await f.InDropbox(Item) is { IsFolder: false, Size: 1 }, "Dropbox's file did not stay: " + sent);
    }

    // A left-out item keeps the folder here. Dropbox's file of its name is not downloaded at any try, and no older version in the bin goes to make room for it.
    private static async Task NotDownloadedWhileFolderStays(bool nearlyFull)
    {
        const string older = "older";
        byte[] saved = Guid.NewGuid().ToByteArray(), dropbox = saved[1..];
        await using var f = await SyncedPair.Synced(Free);
        // A disk of single bytes that holds only the bin. Nearly full, it has room for Dropbox's file only without the older version.
        var disk = nearlyFull ? saved.Length : 2 * saved.Length;
        f.Files = new LocalWrites { RecoveryRoot = f.pc.OwnBin, FreeSpace = () =>
            (disk - Directory.EnumerateFiles(f.pc.OwnBin, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length), 1) };
        File.WriteAllBytes(f.At(older), saved);
        await f.Files.Recycle(f.pair, older, f.Files.Read(f.pair, older)!, default);
        var reader = new PairLoopChecks.Reader(f.cloud); f.Reader = reader;
        await f.Exclude(Free);
        f.cloud.User.Delete("/Parent/" + Item); f.cloud.User.Create("/Parent/" + Item, dropbox); await f.ObserveDropbox();
        var before = InDropbox(f);
        await Tried("the app is open"); await f.Reopen(); await Tried("after a new start");

        async Task Tried(string when)
        {
            for (var tries = 0; tries < 3; tries++)
            {
                await MovedAcrossPagesCheck.Retried(f); // It starts the count of the tries again.
                Check.Require(f.Row(Item) is { Tries: > 0, LastError: nameof(TextKey.FailKindDiffers) }, $"{when}: the item was not tried or has no notice: {f.Row(Item)}");
            }
            Check.Require(new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual([VersionLedger.Id(saved)]), when + ": the older version is no longer in the bin");
            var downloads = reader.Calls[nameof(reader.DownloadAsync)];
            Check.Require(downloads == 0, $"{when}: {downloads} downloads were started");
            Check.Require(File.ReadAllBytes(f.At(Free)) is [1] && InDropbox(f).SequenceEqual(before), when + ": the left-out item or Dropbox's file changed");
        }
    }

    // The rule for the later file is saved while the earlier one goes to the bin. Both were on the list of what goes.
    private static async Task RuleSavedBetweenTwoItems()
    {
        const string sub = Item + "/sub", first = sub + "/a", later = sub + "/z", leftOut = sub + "/out";
        await using var f = await SyncedPair.Synced(Named, [first, later, leftOut]);
        await f.Exclude(leftOut);
        var saved = 0;
        f.Files = new BinInOtherStorage(PcUser.Device(f.pc.OwnBin), path => { if (path == first && saved++ == 0) Task.Run(() => f.Exclude(leftOut, later)).GetAwaiter().GetResult(); });
        f.cloud.User.Delete("/Parent/" + Item); f.cloud.User.Create("/Parent/" + Item, [3]); await f.ObserveDropbox();
        var before = InDropbox(f);
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        var sent = string.Join(", ", f.sent);
        Check.Require(saved == 1, "The rule was not saved while the first file went: " + sent);
        foreach (var kept in new[] { later, leftOut }) Check.Require(File.Exists(f.At(kept)) && File.ReadAllBytes(f.At(kept)).SequenceEqual(Named(kept)), $"{kept} is gone from the PC: {sent}");
        Check.Require(new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual([VersionLedger.Id(Named(first))]), "The bin does not hold exactly the first file: " + sent);
        Check.Require(InDropbox(f).SequenceEqual(before) && !f.sent.Any(e => e.StartsWith(nameof(Op.DeleteRemote), StringComparison.Ordinal)), "Something was deleted in Dropbox: " + sent);
        await RequireOneNotice(f);
    }

    // While the first file goes to the bin, the user keeps a folder after it only on this device, or stops it and syncs it again. Its record still
    // says that Dropbox deleted it, but the new choice decides about it.
    private static async Task ChoiceSavedBetweenTwoItems(string name, bool again, bool beside)
    {
        const string sub = Item + "/sub", first = sub + "/a", leftOut = sub + "/out";
        string folder = sub + "/" + name, inside = folder + "/in";
        string[] stays = beside ? [inside, leftOut] : [inside];
        await using var f = await SyncedPair.Synced(Named, [first, .. stays]);
        if (beside) await f.Exclude(leftOut);
        var saved = 0;
        f.Files = new BinInOtherStorage(PcUser.Device(f.pc.OwnBin), path => { if (path == first && saved++ == 0) Task.Run(() => Choose(f, folder, again)).GetAwaiter().GetResult(); });
        f.cloud.User.Delete("/Parent/" + Item); f.cloud.User.Create("/Parent/" + Item, [3]); await f.ObserveDropbox();
        var before = InDropbox(f);
        await f.Turns(); await MovedAcrossPagesCheck.Retried(f);
        var sent = string.Join(", ", f.sent); var rules = f.db.Pairs.Find(f.pair.Id)!.Rules;
        Check.Require(saved == 1 && (again ? rules.FirstSyncs is [{ Scanned: false } range] && range.Path == folder : rules.Removals is [{ Started: false, Side: Side.Remote } removal] && removal.Path == folder), "The choice was not saved while the first file went: " + sent);
        foreach (var kept in stays) Check.Require(File.Exists(f.At(kept)) && File.ReadAllBytes(f.At(kept)).SequenceEqual(Named(kept)), $"{kept} is gone from the PC: {sent}");
        Check.Require(new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual([VersionLedger.Id(Named(first))]), "The bin does not hold exactly the first file: " + sent);
        Check.Require(InDropbox(f).SequenceEqual(before), "Dropbox changed: " + sent);
    }

    internal static async Task Choose(SyncedPair f, string folder, bool again)
    {
        if (!again) { await Save(Kept.Local); return; }
        await Save(Kept.Both); await Save(null);

        // The Save of the folder page; no target is Synced.
        Task Save(Kept? target) => f.Publish(f.db.Pairs.SaveRulesAsync<int>(f.pair.Id, null, (pair, find, _) =>
        {
            var none = new HashSet<string>();
            var (next, effects, _) = new SyncShark.Host.FolderStatePlan(pair, find, DateTimeOffset.UtcNow).Apply(
                [new(folder, target, target == null, FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything)], new(none, none, _ => []));
            return (next, effects, 0);
        }, default));
    }

    // The left-out item of the subfolder is gone and its rule stays, so the subfolder goes once a look finds it empty. A file that comes in after
    // that look keeps the subfolder, which has no notice of its own.
    private static async Task EmptiedSubfolderIsLookedAtOnce(bool arrives)
    {
        const string sub = Item + "/sub", leftOut = sub + "/out", late = sub + "/late";
        await using var f = await SyncedPair.Synced(Named, [sub + "/a", leftOut]);
        await f.Exclude(leftOut); File.Delete(f.At(leftOut)); await f.Observe(f.Seen(leftOut));
        var looks = new LooksAt(PcUser.Device(f.pc.OwnBin), sub, () => { if (arrives) File.WriteAllBytes(f.At(late), Named(late)); }); f.Files = looks;
        f.cloud.User.Delete("/Parent/" + Item); f.cloud.User.Create("/Parent/" + Item, [3]); await f.ObserveDropbox();
        await f.Turns();
        if (arrives) await RequireOneNotice(f);
        Check.Require(looks.Count == 1, $"The subfolder was looked at {looks.Count} times before its move: {string.Join(", ", f.sent)}");
        Check.Require(Directory.Exists(f.At(sub)) == arrives && File.Exists(f.At(late)) == arrives, "The subfolder or the late file is not as it should be: " + string.Join(", ", f.sent));
    }

    // Counts the looks at one folder up to its move to the bin; the look inside that move is the bin's own.
    internal sealed class LooksAt(ILocalFiles files, string folder, Action looked, Func<long>? now = null) : PortableNames(files), ILocalFiles
    {
        private readonly ILocalFiles files = files;
        internal int Count { get; private set; }
        internal List<long> LookTimes { get; } = [];
        public override bool HasEntries(PairDef pair, string path, LocalFacts? unchanged = null)
        {
            if (path == folder && now is not null) LookTimes.Add(now());
            var found = base.HasEntries(pair, path, unchanged);
            if (path == folder && Count++ == 0) looked();
            return found;
        }
        Task ILocalFiles.RecycleEmptied(PairDef pair, string path, LocalFacts expected, CancellationToken ct) => files.RecycleEmptied(pair, path, expected, ct);
    }

    private static byte[] Named(string path) => System.Text.Encoding.UTF8.GetBytes(path);
    private static async Task RequireOneNotice(SyncedPair f)
    {
        var notices = await f.db.Notices.NoticesAsync(f.pair.Id, default).Select(n => n.Path + " " + n.Error).ToArrayAsync();
        Check.Require(notices.SequenceEqual([Item + " " + nameof(TextKey.FailKindDiffers)]), "The one notice is not there: " + string.Join(", ", notices));
    }

    // Dropbox's file meets the folder, which stays because of the left-out item in its inner folder. The inner folder has been tried a few times.
    private static async Task<LooksAt> HeldBelow(SyncedPair f, string deep, string leftOut)
    {
        await f.Exclude(leftOut);
        var looks = new LooksAt(PcUser.Device(f.pc.OwnBin), deep, () => { }, () => f.db.NowMs); f.Files = looks;
        f.cloud.User.Delete("/Parent/" + Item); f.cloud.User.Create("/Parent/" + Item, [3]); await f.ObserveDropbox(); await f.Turns();
        while (f.Row(deep)!.Tries < 4) await NextTry(f); // By then its wait is longer than the short pause of a folder.
        return looks;
    }

    // The left-out item stays two folders down. The folder above its folder is not walked again before that one is due itself, so nothing below is looked at in between.
    // Once the left-out item is gone, all of it goes when the inner folder is due.
    private static async Task SubfolderWaitsForWhatIsBelow()
    {
        const string sub = Item + "/sub", deep = sub + "/deep", leftOut = deep + "/out";
        await using var f = await SyncedPair.Synced(Free, deep + "/b", leftOut);
        var looks = await HeldBelow(f, deep, leftOut);
        while (f.Row(deep)!.Tries < 8) await UntilNextTry();
        File.Delete(f.At(leftOut)); await f.Observe(f.Seen(leftOut)); await f.Turns();
        Check.Require(Directory.Exists(f.At(deep)), "The change of the left-out item alone made its folder go");
        while (!await UntilNextTry()) { }
        Check.Require(!Directory.Exists(f.At(sub)), "The subfolders did not go when the inner one was due: " + string.Join(", ", f.sent));
        while (f.Row(Item)!.Base is not { IsFolder: false }) await NextTry(f);
        Check.Require(File.ReadAllBytes(f.At(Item)) is [3], "Dropbox's file did not come: " + string.Join(", ", f.sent));

        // Whether the inner folder was due.
        async Task<bool> UntilNextTry()
        {
            var looked = looks.Count; var (due, moved) = await NextTry(f);
            var inner = PathNames.Key(deep);
            Check.Require(DueLook(looks, looked, moved, deep) && (due.Contains(inner) || !due.Contains(PathNames.Key(sub))),
                $"After {f.Row(deep)?.Tries} tries [{string.Join(", ", due)}] came due before the inner folder, which was looked at {looks.Count - looked} times at [{string.Join(", ", looks.LookTimes.Skip(looked))}] while its stored time was {moved[inner]}");
            return due.Contains(inner) || looks.Count != looked;
        }
    }

    // The left-out item stays three folders down. Every folder above its folder has the stored time of that one, also one that is due in the same turn as
    // the folder above it, so the innermost is looked at only when it is due.
    private static async Task EachFolderAboveWaitsForWhatIsBelow()
    {
        const string sub = Item + "/sub", middle = sub + "/middle", deep = middle + "/deep", leftOut = deep + "/out";
        await using var f = await SyncedPair.Synced(Free, deep + "/b", leftOut);
        var looks = await HeldBelow(f, deep, leftOut);
        while (f.Row(deep)!.Tries < 8)
        {
            var looked = looks.Count; var (due, moved) = await NextTry(f);
            Check.Require(DueLook(looks, looked, moved, deep),
                $"After {f.Row(deep)!.Tries} tries the inner folder was looked at {looks.Count - looked} times at [{string.Join(", ", looks.LookTimes.Skip(looked))}] before it was due at {moved[PathNames.Key(deep)]}, for [{string.Join(", ", due)}]");
            var times = await Times(f);
            Check.Require(times[PathNames.Key(middle)] == times[PathNames.Key(deep)] && times[PathNames.Key(sub)] == times[PathNames.Key(deep)],
                $"The folders wait until [{string.Join(", ", times.Select(t => t.Key + " " + t.Value))}], not until the inner one is due");
        }
    }

    // A look at the inner folder is its due try only at or after the time stored for it once NextTry moved the times.
    private static bool DueLook(LooksAt looks, int looked, Dictionary<string, long> moved, string deep) =>
        looks.Count == looked || looks.LookTimes.Skip(looked).All(at => at >= moved[PathNames.Key(deep)]);

    // Stored next-try times of the items that wait.
    private static Task<Dictionary<string, long>> Times(SyncedPair f) =>
        f.db.Observed.DirtyKeysAsync(f.pair.Id, default).Where(d => d.NextTryMs < long.MaxValue).ToDictionaryAsync(d => d.Key, d => d.NextTryMs).AsTask();

    // A result that waits never brings a later next try forward. An item that has none is to be tried again.
    private static async Task WaitingKeepsALaterTry()
    {
        const long next = 1000;
        await using var f = await SyncedPair.Synced(Free);
        foreach (var (stored, expected) in new[] { (next - 1, next), (next + 1, next + 1), (long.MaxValue, next) })
        {
            Store.SettingsFileChecks.Raw(f.db, $"UPDATE item SET dirty=1,next_try={stored} WHERE key='{PathNames.Key(Free)}'");
            var row = f.Row(Free)!;
            await f.db.Base.RecordAsync(f.pair.Id, [new(row, RecordKind.Waiting, row.Local, row.Remote, null, null, next)], default);
            var due = (await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).SingleAsync()).NextTryMs;
            Check.Require(due == expected, $"The next try {stored} became {due}, not {expected}");
        }
    }

    // During a first sync that this PC wins, Dropbox refuses to delete one file of the folder for good and the other one only for the moment. The
    // folder tries again after its short pause, so the other file does not wait for the refused one.
    private static async Task DropboxFolderTriesTheNextFile()
    {
        const string busy = Item + "/busy", refused = Item + "/refused";
        await using var f = await SyncedPair.Synced("beside");
        await f.Range(FirstRunPolicy.LocalWins, OneSidePolicy.KeepEverything);
        File.WriteAllBytes(f.At(Item), [7]); f.cloud.User.CreateFolder("/Parent/" + Item);
        foreach (var file in new[] { busy, refused }) f.cloud.User.Create("/Parent/" + file, Named(file));
        var free = false;
        f.Writer = new Act.ActorChecks.Provider { Delete = async item =>
            item.RemotePath == "/Parent/" + refused ? new(Outcome.Permanent, null, nameof(TextKey.FailRemoteUnreadable), null)
                : free ? (await f.cloud.DeleteAsync([item], default)).Single() : new(Outcome.Transient, null, null, null) };
        await f.Observe(f.Seen(Item)); await f.ObserveDropbox(); await f.Turns();
        while (f.Row(refused)!.Tries < 6) await NextTry(f);
        free = true;
        string[] due;
        do { (due, _) = await NextTry(f); Check.Require(!due.Contains(PathNames.Key(refused)), "The folder waited as long as the refused file"); } while (!due.Contains(PathNames.Key(Item)));
        Check.Require(await f.InDropbox(busy) == null && await f.InDropbox(refused) != null, "At the folder's next try the other file did not go: " + string.Join(", ", f.sent));
    }

    // The time until the next try passes for every item alike, and what is due then has its turn. Gives the keys that came due and the stored times after the move.
    private static async Task<(string[] Due, Dictionary<string, long> Moved)> NextTry(SyncedPair f)
    {
        var waiting = await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).Where(d => d.NextTryMs < long.MaxValue).ToArrayAsync();
        var next = waiting.Min(d => d.NextTryMs); var shift = Math.Max(0, next - f.db.NowMs); var moved = waiting.ToDictionary(d => d.Key, d => d.NextTryMs - shift);
        Store.SettingsFileChecks.Raw(f.db, $"UPDATE item SET next_try=next_try-{shift} WHERE dirty=1 AND next_try<{long.MaxValue}");
        await f.Turns();
        return ([.. waiting.Where(d => d.NextTryMs == next).Select(d => d.Key)], moved);
    }

    // The user confirmed that the Dropbox copy goes, and a rule ignores the folder by now.
    private static async Task ConfirmedRemovalGoes()
    {
        await using var f = await SyncedPair.Synced(Free);
        await Ignore(f, IgnoreRule.KindName.FolderName, Item);
        var actor = new Actor(f.pair, () => new(f.db.Pairs.Find(f.pair.Id)!), f.db.Observed, f.db.Base, f.Files, f.cloud, f.cloud, SettingsParser.Load(), new RepairChecks.Log(), TimeProvider.System, () => { });
        var left = await actor.RemoveAsync(new(Item, Side.Remote, f.Row(Item)!.Remote!.Id), true, () => true, default);
        Check.Require(left == 0 && await f.InDropbox(Item) == null && File.Exists(f.At(Free)), $"The confirmed removal left {left}");
    }

    private static async Task BinRefuses(string? syncsAgain)
    {
        byte[] free = Guid.NewGuid().ToByteArray(), held = Guid.NewGuid().ToByteArray(), dropbox = [3];
        await using var f = await PressedRetryCheck.Pressed.Open(p =>
        {
            Directory.CreateDirectory(p.At(Item + "/sub")); File.WriteAllBytes(p.At(Free), free); File.WriteAllBytes(p.At(Held), held);
            p.cloud.User.Create("/Parent/" + Item, dropbox);
        }, syncsAgain);
        await f.db.Observed.ApplyLocalAsync(f.pair.Id, [.. new[] { Item, Free, Item + "/sub", Held }.Select(f.Seen)], null, default);
        await f.FromDropbox(Item, facts => facts);
        bool Kept(string path, byte[] bytes) => File.Exists(f.At(path)) && File.ReadAllBytes(f.At(path)).SequenceEqual(bytes);
        bool InBin(byte[] bytes) => new RecycleBinReader().RecoveredVersions(PcUser.Bin).Contains(VersionLedger.Id(bytes));
        using (File.Open(f.At(Held), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await f.Comes("the bin refused the folder", () => f.Row(Item)?.LastError == nameof(TextKey.RecycleFailed));
            Check.Require(Kept(Held, held) && (Kept(Free, free) || InBin(free)), "A version was lost while the bin refused the folder");
        }
        await f.Comes("Dropbox's file took the folder's place", () => f.Row(Item)?.Base != null && Kept(Item, dropbox)); // Recorded first: until then the file can still be open.
        Check.Require(InBin(free) && InBin(held), "A file of the folder is not in the bin");
        f.Later("later"); await f.Comes("later changes synced", () => f.LaterSynced("later")); // By then the journal has told the placed file, too.
        // The notice names no bin entry, so it does not offer this device's version.
        Check.Require(f.Row(Item)!.LastError == nameof(TextKey.InfoTieRemoteWon), "The notice of the folder is " + f.Row(Item)!.LastError);
    }

    private static void RequireTrees(SyncedPair f, TreeEntry[] pc, TreeEntry[] dropbox)
    {
        TreeCompare.Equal(pc, PcUser.Local(f.pair.LocalRoot), "PC");
        TreeCompare.Equal(dropbox, TreeCompare.Remote(f.cloud, f.pair.RemoteRoot).Tree, "Dropbox");
    }

    // A file of the reserved name syncs while the other side has nothing there: when it is new, edited and deleted.
    private static async Task FileOfReservedName(bool onPc)
    {
        string name = IgnoreRule.Reserved.Value;
        await using var f = await SyncedPair.Synced("beside");
        f.Files = PcUser.Device(f.pc.OwnBin);
        var remote = f.pair.RemoteRoot + "/" + name;
        foreach (var bytes in new byte[]?[] { [1, 2], [3, 4, 5], null })
        {
            if (onPc) { if (bytes != null) File.WriteAllBytes(f.At(name), bytes); else File.Delete(f.At(name)); await f.Observe(f.Seen(name)); }
            else
            {
                if (bytes == null) f.cloud.User.Delete(remote); else if (await f.InDropbox(name) == null) f.cloud.User.Create(remote, bytes); else f.cloud.User.Edit(remote, bytes);
                await f.ObserveDropbox();
            }
            await f.Turns();
            TreeEntry[] both = bytes == null ? [new("beside", [1])] : [new("beside", [1]), new(name, bytes)];
            RequireTrees(f, both, both);
        }
    }

    // During a first sync, a file on one side opposite the reserved folder on the other. The file goes when the choice says so. Otherwise its transfer
    // is tried and refused, and stays owed. The folder stays as it is.
    private static async Task FileAgainstReservedFolder(bool fileOnPc, FirstRunPolicy differs, OneSidePolicy oneSide, bool deletedLater)
    {
        string name = IgnoreRule.Reserved.Value, inside = name + "/piece";
        byte[] file = Guid.NewGuid().ToByteArray(), piece = Guid.NewGuid().ToByteArray();
        await using var f = await SyncedPair.Synced("beside");
        f.Files = PcUser.Device(f.pc.OwnBin);
        var sentRequests = OuterMoveFirstCheck.Count(f);
        var reader = new PairLoopChecks.Reader(f.cloud); f.Reader = reader;
        var remote = f.pair.RemoteRoot + "/" + name;
        await f.Range(differs, oneSide);
        RemoteFacts? sent = null;
        if (fileOnPc)
        {
            File.WriteAllBytes(f.At(name), file);
            DeletionRecord? deletion = null;
            if (deletedLater)
            {
                File.SetLastWriteTimeUtc(f.At(name), DateTime.UnixEpoch);
                await f.db.Pairs.BeginFirstSyncAsync(f.pair.Id, "", default);
                f.cloud.User.Create(remote, file); await f.ObserveDropbox();
                f.cloud.User.Delete(remote); await f.ObserveDropbox();
                deletion = await f.cloud.LastDeletionAsync(remote, default);
            }
            f.cloud.User.CreateFolder(remote); f.cloud.User.Create(f.pair.RemoteRoot + "/" + inside, piece);
            if (deletion != null) f.cloud.SeedDeletion(remote, deletion); // The fake account forgets it when the folder takes the name.
            await f.Observe(f.Seen(name));
        }
        else
        {
            Directory.CreateDirectory(f.At(name)); File.WriteAllBytes(f.At(inside), piece);
            sent = f.cloud.User.Create(remote, file);
            await f.Observe(f.Seen(name), f.Seen(inside));
        }
        await f.ObserveDropbox();
        await f.Turns();
        var goes = deletedLater || oneSide == OneSidePolicy.MatchExactly && differs == (fileOnPc ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins);
        TreeEntry[] folderSide = [new("beside", [1]), new(name, null), new(inside, piece)], fileSide = goes ? [new("beside", [1])] : [new("beside", [1]), new(name, file)];
        RequireTrees(f, fileOnPc ? fileSide : folderSide, fileOnPc ? folderSide : fileSide);
        string[] binned = goes && fileOnPc ? [VersionLedger.Id(file)] : [], owed = goes ? [] : [PathNames.Key(name)];
        Check.Require(new RecycleBinReader().RecoveredVersions(f.pc.OwnBin).SequenceEqual(binned), "The bin holds something else");
        Check.Require(sent == null || RepairOwedChecks.Bytes(f.cloud, sent)!.SequenceEqual(file), "Dropbox no longer has the version of the file");
        string[] requests = [.. sentRequests.Distinct()], asked = goes == fileOnPc ? [] : [fileOnPc ? nameof(IRemoteWriter.UploadAsync) : nameof(IRemoteWriter.DeleteAsync)];
        // A changed destination can refuse the download before its body is read. Count the request itself.
        var downloads = reader.Calls[nameof(reader.DownloadAsync)];
        Check.Require(requests.SequenceEqual(asked) && downloads > 0 == (!fileOnPc && !goes), $"Dropbox was asked for [{string.Join(", ", requests)}] and {downloads} downloads");
        var due = await f.db.Observed.DirtyKeysAsync(f.pair.Id, default).Where(d => d.NextTryMs < long.MaxValue).Select(d => d.Key).ToArrayAsync();
        Check.Require(due.SequenceEqual(owed) && (goes || f.Row(name) is { Base: null, Tries: > 0, LastError: null }), $"Still owed: [{string.Join(", ", due)}], the file is {f.Row(name)}");
        await f.RequireSent(goes ? [(fileOnPc ? nameof(Op.DeleteLocal) : nameof(Op.DeleteRemote)) + " " + name] : []);
    }
}
