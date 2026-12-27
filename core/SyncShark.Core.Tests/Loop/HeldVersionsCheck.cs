using System.Security.AccessControl;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Host;
using SyncShark.Core.Tests.Host;
using static SyncShark.Core.Tests.Store.StoreChecks;
using static SyncShark.Core.Tests.Loop.MovedIntoRangeCheck;

namespace SyncShark.Core.Tests.Loop;

/// <summary>A file missed during the first listing of a rejoined folder waits for a choice, not for a retry.</summary>
internal static class HeldVersionsCheck
{
    private const string Folder = "A/sub", Item = Folder + "/file", Other = "A/other", Reason = nameof(TextKey.FailChooseVersion);
    private static readonly byte[] Mine = [2, 3], Theirs = [4, 5, 6];

    public static Task Run() => Check.All([
        .. from side in Enum.GetValues<Side>() select new Check($"Choose {side}", () => Choose(side)),
        .. from folder in new[] { true, false } select new Check($"Move folder: {folder}", () => Move(folder)),
        .. from side in Enum.GetValues<Side>() from restart in new[] { false, true }
           select new Check($"Skipped folder: {side} edit, restart: {restart}", () => SkippedEdit(side, restart)),
        new(nameof(ReadableBeforeSkip), ReadableBeforeSkip), new(nameof(SkipScope), SkipScope),
        new(nameof(ReplacedTick), ReplacedTick), new(nameof(QuietAfterSkip), QuietAfterSkip),
        new(nameof(RemoteEdit), RemoteEdit), new(nameof(EditedAgain), EditedAgain), new(nameof(Equal), Equal), new(nameof(Deleted), Deleted),
        new(nameof(ClosedLater), ClosedLater), new(nameof(Interrupted), Interrupted), new(nameof(Offers), Offers)]);

    // Listed requires both sides to finish. Here only Dropbox finishes; the caller controls what happens before the skip commits.
    private static async Task RefusedScan(SyncedPair f, FirstSyncRange range)
    {
        var pair = f.db.Pairs.Find(f.pair.Id)!;
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, f.db.Observed, log);
        await f.db.Pairs.BeginFirstSyncAsync(pair.Id, PathNames.Key(range.Path), default);
        await f.Denied(range.Path, (uint)FileSystemRights.ListDirectory, async () =>
        {
            var result = await Repair.RunAsync(pair, volume, f.db.Observed, f.cloud, true, range.Path, log, default);
            Check.Require(result is { LocalComplete: false, RemoteComplete: true, Unread: true } && f.Row(range.Path)?.Local is { Size: < 0 },
                "The scan did not encounter an unread range root");
        });
    }

    private static async Task SkippedEdit(Side side, bool restart)
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var range = await SyncAgain(f, Folder, OneSidePolicy.RespectDeletes, side == Side.Local ? FirstRunPolicy.DropboxWins : FirstRunPolicy.LocalWins);
        if (side == Side.Local) File.WriteAllBytes(f.At(Item), Mine);
        else f.cloud.User.Edit("/Parent/" + Item, Theirs);
        var remote = await f.InDropbox(Item);
        var local = File.ReadAllBytes(f.At(Item));
        await RefusedScan(f, range);
        await f.db.Pairs.MarkSkippedAsync(f.pair.Id, range, default);
        if (restart) await f.Reopen();
        Check.Require(f.Row(Folder) is { Tries: 1, LastError: nameof(TextKey.FailLocalUnreadable) } &&
            f.db.Pairs.Find(f.pair.Id)!.Rules.FirstSyncs is [{ Scanned: false }], "The refused scan did not wait on the folder");
        // Starting the pair resets the unread row through the same store operation as Retry.
        Check.Require((await f.db.Pairs.RetryAsync(f.pair.Id, Folder, default)).Unread != null, "No unread folder to retry");
        await Listed(f, range);
        await f.Turns();
        Check.Require(f.Row(Item) is { Base.Missed: true, LastError: Reason } && f.Row(Folder)?.LastError == null &&
            File.ReadAllBytes(f.At(Item)).SequenceEqual(local) && await f.InDropbox(Item) == remote, "Reopening did not hold both versions for a choice");
        await f.RequireSent([], Item);
    }

    private static async Task ReadableBeforeSkip()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        var range = await SyncAgain(f, Folder, OneSidePolicy.RespectDeletes);
        await RefusedScan(f, range);
        await f.Observe(f.Seen(Folder));
        Check.Require(f.Row(Folder)?.Local is { Size: >= 0 }, "The feed did not reopen the folder");
        await f.db.Pairs.MarkSkippedAsync(f.pair.Id, range, default);
        Check.Require(f.Row(Item)?.Base?.Missed == true && f.Row(Other)?.Base?.Missed == false && f.Row(Folder)?.Tries == 0,
            "A newer folder observation hid the missed file or the skip touched an unrelated row");
    }

    private static async Task SkipScope()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        var range = await SyncAgain(f, "A", OneSidePolicy.RespectDeletes);
        await f.db.Pairs.SetRulesAsync(f.pair.Id, rules => rules with { Exclusions = [new(Other)], FirstSyncs = [range, range with { Path = Folder }] }, default);
        await RefusedScan(f, range);
        await f.db.Pairs.MarkSkippedAsync(f.pair.Id, range, default);
        Check.Require(f.Row(Other)?.Base?.Missed == false && f.Row(Item)?.Base?.Missed == false, "A skip marked an exclusion or another tick's file");
    }

    private static async Task ReplacedTick()
    {
        await using var f = await SyncedPair.Synced(Item);
        var range = await SyncAgain(f, Folder, OneSidePolicy.RespectDeletes);
        await RefusedScan(f, range);
        await f.db.Pairs.SetRulesAsync(f.pair.Id, rules => rules with { FirstSyncs = [range with { Differs = FirstRunPolicy.LocalWins }] }, default);
        await f.db.Pairs.MarkSkippedAsync(f.pair.Id, range, default);
        Check.Require(f.Row(Item)?.Base?.Missed == false && f.Row(Folder)?.Tries == 0, "A superseded tick marked the replacement or parked its folder");
    }

    private static async Task QuietAfterSkip()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        var range = await SyncAgain(f, "A", OneSidePolicy.RespectDeletes);
        File.WriteAllBytes(f.At(Item), Mine);
        var edited = f.cloud.User.Edit("/Parent/" + Item, Mine);
        await RefusedScan(f, range);
        await f.db.Pairs.MarkSkippedAsync(f.pair.Id, range, default);
        await f.Observe(f.Seen(range.Path));
        await Listed(f, range);
        await f.Turns();
        Check.Require(f.Row(Item) is { LastError: null, Base.Missed: false } && await f.InDropbox(Item) == edited && File.ReadAllBytes(f.At(Item)).SequenceEqual(Mine),
            "The equal edits did not settle silently");
        Check.Require(f.Row(Other) is { LastError: null, Base.Missed: false }, "An unchanged file kept its mark or a question");
        await f.RequireSent([], Item, Other);
        File.WriteAllBytes(f.At(Other), Theirs);
        await f.Observe(f.Seen(Other)); await f.Turns();
        await f.RequireSent(["Upload " + Other], Other);
    }

    private static async Task Missed(SyncedPair f)
    {
        f.Files = Convergence.PcUser.Device(f.pc.OwnBin);
        var range = await SyncAgain(f, "A", OneSidePolicy.RespectDeletes, FirstRunPolicy.DropboxWins);
        File.WriteAllBytes(f.At(Item), Mine);
        await f.Denied(Folder, (uint)FileSystemRights.ListDirectory, () => Listed(f, range));
        Check.Require(f.Row(Item)?.Base?.Missed == true && f.Row(Other)?.Base?.Missed == false, "The wait was not limited to the missed file");
        await f.Reopen();
        await f.Observe(f.Seen(Folder), f.Seen(Item));
        await f.Turns();
        Check.Require(f.Row(Item)?.LastError == Reason && await f.db.Observed.NextDueAsync(f.pair.Id, default) == long.MaxValue,
            "The missed edit was not parked with a choice");
        await f.RequireSent([], Item);
    }

    private static Task<bool> Answer(SyncedPair f, Side side) => f.db.Pairs.ChooseVersionAsync(f.pair.Id, Item, side, Reason, default);

    private static async Task Choose(Side side)
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        await Missed(f);
        var old = f.cloud.User.Edit("/Parent/" + Item, Theirs);
        await f.ObserveDropbox();
        var turn = DueBatch.Read(f.db, f.pair.Id, f.db.NowMs, int.MaxValue, default).Batch.Rows.Single(r => r.Path == Item);
        // A click while the old notice is visible cannot beat the turn's late result and strand the answer.
        var early = await Answer(f, side);
        await f.db.Base.RecordAsync(f.pair.Id, [new(turn, RecordKind.Failed, turn.Local, turn.Remote, null, Reason, long.MaxValue)], default);
        Check.Require(!early && await Answer(f, side) && !await Answer(f, side), "A stale or duplicate click counted, or a parked answer was refused");
        await f.Reopen();
        Check.Require(File.ReadAllBytes(f.At(Item)).SequenceEqual(Mine) && await f.InDropbox(Item) == old && f.Row(Item)?.LastError == null,
            "Saving the choice replaced a file or left its notice");
        if (side == Side.Remote)
        {
            using (File.Open(f.At(Item), FileMode.Open, FileAccess.Read, FileShare.None)) await f.Turns();
            Check.Require(f.Row(Item) is { Base.RemoteHash: null, Tries: > 0 } && File.ReadAllBytes(f.At(Item)).SequenceEqual(Mine), "Lock lost the file or answer");
            await f.db.Pairs.RetryAsync(f.pair.Id, Item, default);
        }
        await f.Settled();
        var expected = side == Side.Local ? Mine : Theirs;
        using var hash = f.cloud.NewHash(); hash.Append(expected);
        Check.Require(File.ReadAllBytes(f.At(Item)).SequenceEqual(expected) && (await f.InDropbox(Item))?.Hash == hash.Finish() &&
            f.Row(Item) is { Base.Missed: false, LastError: null }, "The chosen version did not settle");
        if (side == Side.Remote) Check.Require(InBin(f), "The PC version is missing from the bin");
        else
        {
            using var kept = new MemoryStream();
            using var revision = f.cloud.OpenRevision(old.Rev!);
            revision.CopyTo(kept);
            Check.Require(kept.ToArray().SequenceEqual(Theirs), "Dropbox history lost the other version");
        }
    }

    private static bool InBin(SyncedPair f) => new Convergence.RecycleBinReader().RecoveredVersions(f.pc.OwnBin).Contains(VersionLedger.Id(Mine));

    private static async Task Interrupted()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        await Missed(f);
        Check.Require(await Answer(f, Side.Remote), "Dropbox choice refused");
        // Restart from the state between recycling the old file and publishing the download.
        await f.Files.Recycle(f.pair, Item, f.Row(Item)!.Local!, default, f.cloud.NewHash);
        await f.Reopen();
        await f.Observe(new LocalSeen(Item, null));
        await f.Settled();
        Check.Require(InBin(f) && File.ReadAllBytes(f.At(Item)) is [1] && await f.InDropbox(Item) != null, "An interrupted replacement became a deletion");
    }

    private static async Task RemoteEdit()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        var range = await SyncAgain(f, "A", OneSidePolicy.RespectDeletes, FirstRunPolicy.LocalWins);
        var previous = (await f.InDropbox(Item))!;
        var edited = f.cloud.User.Edit("/Parent/" + Item, [9], previous.Modified);
        await f.Denied(Folder, (uint)FileSystemRights.ListDirectory, () => Listed(f, range));
        await f.Observe(f.Seen(Folder), f.Seen(Item)); await f.Turns();
        Check.Require(f.Row(Item)?.LastError == Reason && File.ReadAllBytes(f.At(Item)) is [1] && await f.InDropbox(Item) == edited,
            "Equal sizes and times settled a missed Dropbox edit");
        Check.Require(await f.db.Pairs.SettleAsync(f.pair.Id, range, default), "The question held the whole range");
        Directory.Move(f.At(Folder), f.At("A/new"));
        await f.Observe(new(Folder, null), f.Seen("A/new"), f.Seen("A/new/file"));
        // The download creates its parent. This fixture has no local feed to report it.
        f.AfterTurn = () => f.Observe(f.Seen(Folder));
        await f.Settled();
        Check.Require((await f.InDropbox(Item))?.Hash == edited.Hash && File.ReadAllBytes(f.At(Item)) is [9] && File.ReadAllBytes(f.At("A/new/file")) is [1],
            "A move carried a changed opposite version as if it were the old agreement");
    }

    private static async Task EditedAgain()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        await Missed(f);
        File.WriteAllBytes(f.At(Item), Theirs);
        File.WriteAllBytes(f.At(Other), Mine);
        await f.Observe(f.Seen(Item), f.Seen(Other));
        await f.Turns();
        await f.RequireSent(["Upload " + Other], Item);
        Check.Require(f.Row(Item)?.LastError == Reason && (await f.InDropbox(Item))?.Size == 1 && File.ReadAllBytes(f.At(Item)).SequenceEqual(Theirs), "The edit answered the question");
        Check.Require(await Answer(f, Side.Local), "The new version could not be chosen");
        File.SetLastWriteTimeUtc(f.At(Item), DateTime.UtcNow.AddDays(-1));
        await f.Observe(f.Seen(Item));
        f.cloud.User.Edit("/Parent/" + Item, Mine);
        await f.ObserveDropbox();
        await f.Settled();
        Check.Require(File.ReadAllBytes(f.At(Item)).SequenceEqual(Mine) && NoticeKeys.ReplacedLocal(f.Row(Item)?.LastError), "An edit after the answer did not use ordinary conflict rules");
    }

    private static async Task Equal()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        await Missed(f);
        f.cloud.User.Edit("/Parent/" + Item, Mine);
        await f.ObserveDropbox(); await f.Turns();
        await f.RequireSent([], Item);
        Check.Require(f.Row(Item) is { LastError: null, Base.Missed: false } && !await Answer(f, Side.Remote), "Equal files kept a choice");
    }

    private static async Task Deleted()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        await Missed(f);
        File.Delete(f.At(Item)); await f.Observe(new LocalSeen(Item, null));
        Check.Require(!await Answer(f, Side.Remote), "An absent file accepted an answer");
        await f.Turns();
        Check.Require(await f.InDropbox(Item) == null && f.Row(Item) == null, "The unchanged copy did not follow the deletion");
    }

    private static async Task ClosedLater()
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        var range = await SyncAgain(f, "A", OneSidePolicy.RespectDeletes);
        await Listed(f, range);
        await f.Observe(new LocalSeen(Item, LocalFacts.Unread(false)));
        await f.db.Pairs.MarkScannedAsync(f.pair.Id, range, default);
        File.WriteAllBytes(f.At(Item), Mine); await f.Observe(f.Seen(Item)); await f.Turns();
        await f.RequireSent(["Upload " + Item]);
    }

    private static async Task Move(bool folder)
    {
        await using var f = await SyncedPair.Synced(Item, Other);
        await Missed(f);
        var target = folder ? "A/new/file" : "A/new";
        if (folder)
        {
            Directory.Move(f.At(Folder), f.At("A/new"));
            await f.Observe(new(Folder, null), f.Seen("A/new"), f.Seen(target));
        }
        else
        {
            File.Move(f.At(Item), f.At(target));
            await f.Observe(new(Item, null), f.Seen(target));
        }
        await f.Settled();
        Check.Require(f.Row(Item) == null && f.Row(target) is { Base.Missed: true, LastError: Reason } &&
            File.ReadAllBytes(f.At(target)).SequenceEqual(Mine) && (await f.InDropbox(target))?.Size == 1, "The move failed to carry both versions and the question");
    }

    private static async Task Offers()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start();
        var pair = await f.AddPaused("Pair A"); var id = pair.Id; var db = f.Host.Store!;
        var api = new HostApi(f.Host, f.Commands);
        async Task<ItemInfo> Single(ItemList query) => ApiExchange.Required<Page<ItemInfo>>(await api.Call("item.list", query)).Items.Single();
        var range = new FirstSyncRange("A", FirstRunPolicy.LocalWins, OneSidePolicy.RespectDeletes);
        await db.Pairs.SetRulesAsync(id, rules => rules with { FirstSyncs = [range] }, default);
        var local = new LocalFacts(false, 1, 1, 1);
        await Local(db, id, Item, local);
        await Remote(db, id, Item, new(false, "id", "rev", "hash", 1, 1));
        var row = (await Row(db, id, Item))!;
        await db.Base.RecordAsync(id, [new(row, RecordKind.Synced, row.Local, row.Remote, null, null, 0)], default);
        await Local(db, id, Item, LocalFacts.Unread(false));
        await db.Pairs.MarkScannedAsync(id, range, default);
        await Local(db, id, Item, local with { Size = 2 });
        row = (await Row(db, id, Item))!;
        await db.Base.RecordAsync(id, [new(row, RecordKind.Failed, row.Local, row.Remote, null, Reason, long.MaxValue)], default);
        var group = await Single(new(id, ItemList.Notices, GroupBy: ItemList.ByReason));
        var shown = await Single(new(id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: Reason));
        Check.Require(group.Actions!.SequenceEqual([NoticeOffer.Ignore]) && shown.Version == null &&
            shown.Actions!.SequenceEqual([NoticeOffer.ChooseDevice, NoticeOffer.ChooseDropbox, NoticeOffer.Ignore, NoticeOffer.Mute]), "Wrong version offers");
        await db.Pairs.IgnoreAsync(id, Item, default);
        Check.Require((await Single(new(id, ItemList.Ignored))).Actions!.SequenceEqual([NoticeOffer.Restore]), "Hidden question offered an answer");
        await f.Call(2, "notices", "choose-dropbox", "--pair", id, "--rel", Item);
        await db.Pairs.IgnoreAsync(id, Item, default, hidden: false);
        Check.Require((await api.Call("item.chooseDropbox", new ItemPath(id, Item, nameof(TextKey.FailLocalUnreadable)))).Status == ApiResult.Absent,
            "An answer for another notice was accepted");
        await f.Call(0, "notices", "choose-device", "--pair", id, "--rel", Item);
        Check.Require(db.Pairs.Find(id, row.Key) is { LastError: null, Base.LocalSize: null, Base.RemoteHash: "hash" } && db.Pairs.RepairOwed(id) == null,
            "A paused choice did not queue the device version or requested a Repair");
    }
}
