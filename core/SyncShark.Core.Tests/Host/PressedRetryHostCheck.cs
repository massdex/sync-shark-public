using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>Retry pressed through the host, on one notice and on a page of them: a pair that can run scans the item, any other pair refuses as it refuses a Repair,
/// and the button's rule says the same as the host.</summary>
internal static class PressedRetryHostCheck
{
    private const string Folder = "closed", Unreadable = nameof(TextKey.FailLocalUnreadable), Hold = "Waiting for Wi-Fi";

    private enum State { Running, Stopped, Paused, Held, Restored }

    public static Task Run() => Check.All([..from state in Enum.GetValues<State>() from page in new[] { false, true }
        select new Check($"{state}, {(page ? "a page" : "one item")}", () => Pressed(state, page))]);

    private static async Task Pressed(State state, bool page)
    {
        Counted reader = null!;
        await using var f = new HostContractChecks.Fixture(cloud => reader = new(cloud)); await f.Start();
        var pair = await f.AddPaused("A"); var id = pair.Id; var key = PathNames.Key(Folder);
        var api = new HostApi(f.Host, f.Commands); var pairs = f.Host.Store!.Pairs;
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, Folder)); File.WriteAllBytes(Path.Combine(pair.LocalRoot, Folder, "file"), [1]);
        await f.Call(0, "resume", "--pair", id);
        await HostWaits.Until("the folder synced", () => pairs.Find(id, PathNames.Key(Folder + "/file"))?.Base != null);
        await HostWaits.Idle(f.Host, id);
        if (state is not (State.Running or State.Held)) await f.Call(0, "pause", "--pair", id);
        // Only the store holds the notice: no feed tells of the folder, so nothing but the press reads it again.
        var number = pairs.Find(id, key)!.Local!.FileId;
        await f.Host.Store.Observed.ApplyLocalAsync(id, [new(Folder, LocalFacts.Unread(true, listedId: number))], null, default);
        var row = pairs.Find(id, key)!;
        await f.Host.Store.Base.RecordAsync(id, [new(row, RecordKind.Failed, row.Local, row.Remote, null, Unreadable, long.MaxValue)], default);
        if (state is State.Stopped or State.Restored) await pairs.SetPausedAsync([id], false, default);
        if (state == State.Stopped) await pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootChanged), default); // Its cause is gone: both folders are the saved ones.
        if (state == State.Restored) await pairs.SetPairErrorAsync(id, nameof(TextKey.FailDriveRestored), default);
        if (state == State.Held) await f.Host.SetRunnersHeldAsync(true, default, Hold);
        var before = pairs.Find(id, key)!; reader.Scans = 0; reader.Listed.Clear();
        Check.Require(before is { Tries: > 0, LastError: Unreadable }, "The fixture has no notice: " + before);

        var info = ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(id)));
        object input = page ? new ItemList(id, ItemList.Notices, GroupBy: ItemList.ByReason, Group: Unreadable) : new { pair = id, path = Folder, notice = Unreadable };
        var reply = await api.Call("item.retry", input);
        Check.Require(reply.IsOk() == PairStateMapper.CanRetry(info), $"The button's rule says {PairStateMapper.CanRetry(info)}, the host {reply.Status} {reply.Reason}");
        if (state is State.Running or State.Stopped)
        {
            Check.Require(reply.IsOk() && (!page || ApiExchange.Required<NoticeActionResult>(reply).Counts[NoticeActionResult.Done] == 1), $"Retry was not taken: {reply.Status} {reply.Reason}");
            await HostWaits.Until("the folder was read", () => pairs.VisibleNotice(id, Folder) == null);
            await HostWaits.Idle(f.Host, id);
            Check.Require(reader.Scans == 1 && reader.Listed.SequenceEqual(["/A/" + Folder]), $"One press scanned the folder {reader.Scans} times and listed: {string.Join(", ", reader.Listed)}");
            return;
        }
        var repair = await api.Call("pair.repair", new RepairPair(id));
        Check.Require(reply.Status == ApiResult.Refused && reply.Reason == repair.Reason && (state != State.Held || reply.Reason == Hold), $"Retry was refused as {reply.Status} {reply.Reason}, a Repair as {repair.Status} {repair.Reason}");
        Check.Require(pairs.Find(id, key) == before && f.Host.Progress(id) == null, "A refused Retry changed the row or started the pair");
        if (state == State.Restored) // The user decides about a restored drive first, also while the network is waited for.
        {
            await f.Host.SetRunnersHeldAsync(true, default, Hold);
            var held = await api.Call("item.retry", input);
            await f.Host.SetRunnersHeldAsync(false, default);
            Check.Require(held.Status == ApiResult.Refused && held.Reason == Text.Get(TextKey.FailDriveRestored), $"With a restored drive and no network, Retry was refused as {held.Status} {held.Reason}");
            return;
        }
        if (state == State.Held) await f.Host.SetRunnersHeldAsync(false, default); else await f.Call(0, "resume", "--pair", id);
        await HostWaits.Idle(f.Host, id);
        Check.Require(reader.Scans == 0 && reader.Listed.IsEmpty && pairs.VisibleNotice(id, Folder) != null, "A refused Retry was carried out later");
    }

    /// <summary>The fake account, which counts the scans of the folder and names every listing: only a scan asks Dropbox about the folder itself,
    /// and a scan of the whole pair asks about no folder but lists the pair's own.</summary>
    private sealed class Counted(FakeDropbox account) : Loop.PairLoopChecks.Reader(account)
    {
        internal int Scans;
        internal readonly System.Collections.Concurrent.ConcurrentQueue<string> Listed = new();
        public override IAsyncEnumerable<RemotePage> ListAsync(string path, bool deleted, CancellationToken ct)
        {
            Listed.Enqueue(path);
            return base.ListAsync(path, deleted, ct);
        }
        public override Task<RemoteSeen> ReadOneAsync(string path, CancellationToken ct)
        {
            if (path == "/A/" + Folder) Interlocked.Increment(ref Scans);
            return base.ReadOneAsync(path, ct);
        }
    }
}
