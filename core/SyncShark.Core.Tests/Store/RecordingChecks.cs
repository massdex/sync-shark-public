using static SyncShark.Core.Tests.Store.StoreChecks;

namespace SyncShark.Core.Tests.Store;

/// <summary>What the result of an action records beside newer observations, and which item is due next.</summary>
internal static class RecordingChecks
{
    internal static async Task Recording(Db db, string p)
    {
        var o = db.Observed;
        var b = db.Base;
        var l = new LocalFacts(false, 27, 20, 100);
        var r = new RemoteFacts(false, "move", "one", "hash", 20, 1);
        await Local(db, p, "old", l);
        await Remote(db, p, "old", r);
        var old = (await Row(db, p, "old"))!;
        var newer = l with
        {
            Size = 30
        };
        await Local(db, p, "old", newer);
        Task Record(ItemRow row, RecordKind kind, string? note = null, long next = 0) => b.RecordAsync(p, [new(row, kind, l, r, null, note, next)], default);
        await Record(old, RecordKind.Synced);
        old = (await Row(db, p, "old"))!;
        Check.Require(old.Local == newer && old.Base?.LocalSize == l.Size, "A receipt overwrote a newer observation");
        // A second look at an unread file leaves what was stored meanwhile alone too: a readable file, another unread one, none, or a new spelling.
        var unread = LocalFacts.Unread(false, listedId: 31);
        foreach (var (name, facts) in new (string, LocalFacts?)[] { ("look", l with { FileId = 32 }), ("look", LocalFacts.Unread(false, listedId: 32)), ("look", null), ("Look", unread), ("look", unread) })
        {
            await Local(db, p, "look", unread);
            var looked = (await Row(db, p, "look"))!;
            await Local(db, p, name, facts);
            var meanwhile = await Row(db, p, "look");
            var taken = await o.ApplyLocalAsync(p, [(looked, new("look", l with { FileId = 31 }))], default);
            var same = name == "look" && facts == unread;
            Check.Require(taken.Contains(looked.Key) == same && (same ? (await Row(db, p, "look"))?.Local == l with { FileId = 31 } : await Row(db, p, "look") == meanwhile),
                $"A second look and a stored {name} {facts}: taken {taken.Count}, stored {(await Row(db, p, "look"))?.Local}");
        }
        await Local(db, p, "look", null);
        foreach (var held in new[] { nameof(TextKey.FailLocalInUse), nameof(TextKey.FailLocalInUseOrAccessDenied) })
        {
            await Record(old, RecordKind.Failed, held, 100);
            Check.Require((await NoticeFor(db, p, old.Path))?.NextTryMs == 100, "In-use or ambiguous error lost its retry deadline");
        }
        await Record(old, RecordKind.Failed, nameof(TextKey.FailLocalInUse), long.MaxValue);
        await Local(db, p, "old", newer);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Any(x => x.Key == old.Key), "Close did not wake an in-use row");
        var failure = nameof(TextKey.FailLocalUnreadable);
        await Record(old, RecordKind.Failed, failure, 200);
        var notice = await NoticeFor(db, p, old.Path);
        Check.Require(notice?.Error == failure && notice.NextTryMs == 200, "Permanent failure lost its notice or retry deadline");
        await Record(old, RecordKind.Waiting, null, 300);
        Check.Require(await NoticeFor(db, p, old.Path) == notice, "A wait decided before the failure took its notice or its retry deadline");
        old = (await Row(db, p, "old"))!;
        await Record(old, RecordKind.Waiting, null, 300);
        Check.Require(await NoticeFor(db, p, old.Path) == null, "Transient retry retained a failure notice");
        Check.Require(!DueBatch.Read(db, p, 299, int.MaxValue, default).Batch.Rows.Any(x => x.Key == old.Key), "Transient retried before its due time");
        var attempted = (await Row(db, p, "old"))!;
        await Local(db, p, "old", newer with { Size = 31 });
        await Record(attempted, RecordKind.Waiting, null, long.MaxValue);
        Check.Require(DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Any(x => x.Key == old.Key),
            "A waiting result delayed a newer change");
        await Local(db, p, "old", LocalFacts.Unread(false, TextKey.SkipLink));
        var skipped = (await Row(db, p, "old"))!;
        await Record(attempted, RecordKind.Waiting, null, long.MaxValue);
        Check.Require(skipped.LastError != null && await Row(db, p, "old") == skipped, "A waiting result erased a newer notice");
        await Local(db, p, "old", null);
        await Local(db, p, "new", l);
        await Local(db, p, "alias", l);
        Check.Require(!DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves.Any(x => x.From.Key == old.Key), "Ambiguous file identity matched a move");
        await Local(db, p, "alias", null);
        var move = DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Moves.Single(x => x.From.Key == old.Key);
        await Local(db, p, "new", newer);
        await b.RecordAsync(p, [new(move.From, RecordKind.Synced, l, r, "new", null, 0, move.To)], default);
        var dest = await Row(db, p, "new");
        Check.Require(await Row(db, p, "old") == null && dest?.Base?.LocalFileId == l.FileId && dest.Local == newer, "Move duplicated a base or overwrote an edit");
    }

    internal static async Task EarlyEcho(Db db, string p)
    {
        const string path = "echo";
        var local = new LocalFacts(false, 29, 1, 100);
        var remote = new RemoteFacts(false, "id", "old", "other", 1, 1);
        await Local(db, p, path, local);
        await Remote(db, p, path, remote);
        var read = (await Row(db, p, path))!;
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, remote, null, null, 0)], default);
        read = (await Row(db, p, path))!;
        var output = remote with { Rev = "winning", Hash = "winner" };
        var won = nameof(TextKey.InfoNewestPcWon);
        await Remote(db, p, path, output);
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, output, null, won, 0)], default);
        bool Due() => DueBatch.Read(db, p, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), int.MaxValue, default).Batch.Rows.Any(x => x.Key == read.Key);
        Check.Require(!Due() && (await NoticeFor(db, p, path))?.Error == won, "Early winning revision queued another turn or lost the conflict notice");
        // The same state once more keeps the notice of the version that won, also one that names a bin entry with a tab in it.
        foreach (var kept in new[] { won, SavedNotice.Of(nameof(TextKey.InfoNewestRemoteWon), "entry\tfile") })
        {
            foreach (var note in new[] { kept, null })
                await db.Base.RecordAsync(p, [new((await Row(db, p, path))!, RecordKind.Synced, local, output, null, note, 0)], default);
            Check.Require((await Row(db, p, path))?.LastError == kept, $"The same state once more took the notice {kept} away");
        }
        read = (await Row(db, p, path))!;
        var edit = output with { Rev = "later" };
        await Remote(db, p, path, edit);
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, output, null, won, 0)], default);
        Check.Require(Due() && (await Row(db, p, path))?.Remote == edit, "A later revision was settled as an echo");
        read = (await Row(db, p, path))!;
        var changed = local with { FileId = local.FileId + 1 };
        await Local(db, p, path, changed);
        await db.Base.RecordAsync(p, [new(read, RecordKind.Synced, local, null, null, null, 0)], default);
        var after = await Row(db, p, path);
        Check.Require(Due() && after?.Local == changed && after.Remote == null, "A concurrent PC observation hid the completed remote delete");
    }

    // A refusal counts for the version it answers. A newer one starts without a try and is due, so nothing takes it for the waiting name of a move.
    internal static async Task RefusedOlderVersion(Db db, PairDef pair)
    {
        const string path = "refused";
        var id = pair.Id + "-refused";
        await db.Pairs.AddAsync(pair with { Id = id }, default);
        var local = new LocalFacts(false, 1, 1, 1);
        var remote = new RemoteFacts(false, "id", "one", "hash", 1, 1);
        await Local(db, id, path, local);
        await Remote(db, id, path, remote);
        var later = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
        async Task<ItemRow> Refused(ItemRow read)
        {
            await db.Base.RecordAsync(id, [new(read, RecordKind.Refused, read.Local, read.Remote, null, null, later)], default);
            return (await Row(db, id, path))!;
        }
        bool Due() => DueBatch.Read(db, id, db.NowMs, int.MaxValue, default).Batch.Rows.Any(r => r.Path == path);
        foreach (var observe in new[] { () => Remote(db, id, path, remote with { Rev = "two" }), () => Local(db, id, path, local with { Size = 2 }) })
        {
            var read = (await Row(db, id, path))!;
            for (var tries = 1; tries <= 2; tries++)
            {
                read = await Refused(read);
                Check.Require(read.Tries == tries && !Due(), $"Refusal {tries} of one version counted {read.Tries} tries, due {Due()}");
            }
            await observe();
            var newer = await Refused(read);
            var held = await db.Write(c => DueBatch.Wait(c, id, newer.Key, newer.Key, waits: false), default);
            Check.Require(newer.Tries == 0 && Due() && held == 0, $"The refusal of an older version left the newer one {newer.Tries} tries, due {Due()}, waiting {held}");
        }
        await db.Pairs.RemoveAsync(id, default);
    }

    // A scan takes one size and one second for the same only with a time that a first sync trusts: not one that is unset or later than now.
    internal static async Task ScannedTimes(Db db, PairDef pair)
    {
        var id = pair.Id + "-scanned";
        var range = new FirstSyncRange("", FirstRunPolicy.NewestWins, OneSidePolicy.KeepEverything);
        await db.Pairs.AddAsync(pair with { Id = id, Rules = new([], [], FirstSyncs: [range]) }, default);
        var unset = new DateTimeOffset(DateTime.FromFileTimeUtc(0));
        var cases = new[] { ("unset", unset, false), ("set", unset.AddSeconds(1), true), ("ahead", DateTimeOffset.FromUnixTimeMilliseconds(db.NowMs).AddDays(1), false) };
        foreach (var (path, time, _) in cases)
        {
            await Local(db, id, path, new(false, time.UtcTicks, 1, time.UtcTicks));
            await Remote(db, id, path, new(false, path, "one", "hash", 1, time.ToUnixTimeSeconds()));
        }
        await db.Pairs.MarkScannedAsync(id, range, default);
        foreach (var (path, time, same) in cases)
            Check.Require((await Row(db, id, path))!.Base != null == same, $"A scan of one size and the time {time:O} on both sides {(same ? "did not take" : "took")} the files for the same");
        await db.Pairs.RemoveAsync(id, default);
    }

    internal static async Task RetryAmongFresh(Db db, PairDef pair)
    {
        var id = pair.Id + "-queue";
        await db.Pairs.AddAsync(pair with { Id = id }, default);
        var file = new LocalFacts(false, 1, 1, 1);
        await Local(db, id, "retry", file);
        var retry = (await Row(db, id, "retry"))!;
        var overdue = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1;
        await db.Base.RecordAsync(id, [new(retry, RecordKind.Failed, file, null, null, nameof(TextKey.FailLocalUnreadable), overdue)], default);
        foreach (var name in new[] { "a", "b", "c" })
        {
            await Local(db, id, name, file);
            var batch = DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch;
            Check.Require(batch.Rows.Single().Key == retry.Key, "Fresh work overtook the overdue retry");
        }
        await db.Pairs.RemoveAsync(id, default);
    }
}
