using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using SyncShark.Core.Act;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Store;

namespace SyncShark.Core.Tests.Host;

internal static class NoticeActionsChecks
{
    private static async Task ForbiddenName(HostContractChecks.Fixture f, PairDef pair, Db db, string leaf)
    {
        var id = pair.Id;
        await db.Observed.ApplyRemoteAsync(id, [new(leaf, new(false, "remote", "r1", "hash", 1, 1))], null, default);
        var row = DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single();
        await db.Base.RecordAsync(id, [new(row, RecordKind.Failed, null, row.Remote, null, nameof(TextKey.FailNameForbidden), long.MaxValue)], default);
        await f.Call(0, "ignore", "--pair", id, "--rel", leaf);
        Check.Require((await f.Call(0, "notices", "ignored", "--pair", id)).Contains(leaf), "Forbidden provider name could not be ignored");
        await f.Call(0, "notices", "restore", "--pair", id, "--rel", leaf);
        await f.Call(2, "notices", "exclude", "--pair", id, "--rel", "../CON");
        await f.Call(2, "ignore", "--pair", id, "--rel", "//../CON/");
        await f.Call(2, "pairs", "exclude", "--pair", id, "--rel", @"C:\Docs");
        await f.Call(2, "pairs", "exclude", "--pair", id, "--rel", @"\\server\share\Docs");
        await f.Call(0, "notices", "exclude", "--pair", id, "--rel", "/" + leaf + @"\");
        Check.Require(!(await f.Call(0, "notices", "--pair", id)).Contains(leaf), "Exclude kept the rule root's old notice");
        await f.Call(0, "pairs", "include", "--pair", id, "--rel", "/" + leaf + @"\");
        await db.Pairs.MarkScannedAsync(id, db.Pairs.Find(id)!.Rules.FirstSyncs.Single(r => r.Path == leaf), default);
        // The next decision writes the notice again.
        Check.Require(DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Any(r => r.Path == leaf), "Including the provider name did not make it due again");
        await f.Call(0, "pairs", "exclude", "--pair", id, "--rel", leaf);
    }

    public static async Task Run()
    {
        await RunCase(false);
        await RunCase(true);
    }

    private static async Task RunCase(bool longPath)
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var pair = await f.AddPaused("A"); var id = pair.Id; var db = f.Host.Store!;
        var leaf = "file";
        // MAX_PATH counts the full Windows path, not just the pair-relative name.
        while (longPath && Path.Combine(pair.LocalRoot, leaf).Length <= 260) leaf = "nested-folder/" + leaf;
        Check.Require((await f.Call(2, "ignore", "--pair", id)).Contains("ignore requires --rel"), "Pathless notice action did not explain the refusal");
        var path = Path.Combine(pair.LocalRoot, leaf);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "original");
        async Task<ItemRow> Observe()
        {
            await db.Observed.ApplyLocalAsync(id, [new(leaf, LocalStat.Read(path))], null, default);
            await foreach (var row in db.Observed.SubtreeAsync(id, PathNames.Key(leaf), default)) return row;
            throw new InvalidDataException("Missing fixture file row");
        }
        Task Fail(ItemRow row, string cause, long? deadline = null) => db.Base.RecordAsync(id,
            [new(row, RecordKind.Failed, row.Local, row.Remote, null, cause, deadline ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())], default);
        Task<string> Act(int expected, string verb, params string[] options) =>
            f.Call(expected, ["notices", verb, "--pair", id, "--rel", leaf, .. options]);
        bool Due() => DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Any(r => r.Path == leaf);
        var item = await Observe(); await Fail(item, nameof(TextKey.FailLocalInUse));
        var api = new HostApi(f.Host, f.Commands);
        async Task<long?> NoticeCount() => ApiExchange.Required<PairInfo>(await api.Call("pair.get", new PairId(id))).Notices;
        await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootUnbound), default);
        Check.Require(await NoticeCount() == 2, "Pair status must count both the item and the pair-level notice");
        await Act(2, "delete", "--version", "unbound");
        await f.Call(0, "ignore", "--pair", id, "--rel", "/" + leaf.Replace("/", "//") + @"\");
        Check.Require(await NoticeCount() == 1, "Hiding an item must not hide the pair-level notice");
        await db.Pairs.SetPairErrorAsync(id, null, default);
        Check.Require((await f.Call(0, "notices", "--pair", id)).Length == 0 && Due() &&
            (await f.Call(0, "notices", "ignored", "--pair", id)).Contains("notices restore"), "Hide stopped retry or lost the restorable notice");
        await Act(0, "restore");
        Check.Require((await f.Call(0, "notices", "--pair", id)).Contains("notices exclude"), "Restore did not show the notice");
        await Act(0, "exclude");
        // Exclude clears the rule root's old notice; the row is never eligible.
        Check.Require(!Due() && !(await f.Call(0, "notices", "--pair", id)).Contains(leaf), "Excluded root kept its old notice or stayed eligible");
        await f.Call(0, "pairs", "include", "--pair", id, "--rel", leaf);
        // The folder's own first sync holds the row until that range has been scanned, then the row is due again.
        Check.Require(!Due(), "A row ran before its range was scanned");
        await db.Pairs.MarkScannedAsync(id, db.Pairs.Find(id)!.Rules.FirstSyncs.Single(r => r.Path == leaf), default);
        Check.Require(Due(), "Include did not restore eligibility");
        await Fail(item, nameof(TextKey.RecycleUnavailable));
        var legacy = await f.Call(0, "notices", "--pair", id);
        Check.Require(legacy.Contains("Retry the item") && !legacy.Contains("notices delete"), "Unbound refusal offered permanent deletion");
        await Act(2, "delete", "--version", "unbound");
        var oldToken = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("old metadata"u8));
        await Fail(item, nameof(TextKey.RecycleUnavailable) + "\t" + oldToken, long.MaxValue);
        Check.Require(!(await f.Call(0, "notices", "--pair", id)).Contains("notices delete"), "Metadata-only confirmation must require Retry");
        await Act(2, "delete", "--version", oldToken);
        await f.Call(0, "retry", "--pair", id, "--rel", leaf);
        Check.Require(DueBatch.Read(db, id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), 1, default).Batch.Rows.Single().Path == leaf, "Retry did not make the legacy refusal due");
        async Task<string> Refusal(ItemRow row)
        {
            using var hash = new SyncShark.Dropbox.ContentHash();
            hash.Append(await File.ReadAllBytesAsync(path));
            await Fail(row, RecycleRefusal.Note(pair, row, hash.Finish()));
            var notice = await f.Call(0, "notices", "--pair", id);
            Check.Require(notice.Contains("Kept") && notice.Contains("Permanently delete"), "Bound refusal omitted the action or kept-file outcome");
            return notice.TrimEnd().Split("--version ").Last();
        }
        var version = await Refusal(item);
        // Change the pair after verifying the bytes but before the transaction acts.
        using (var hash = new SyncShark.Dropbox.ContentHash()) {
            var refused = false;
            try {
                await RecycleRefusal.Delete(pair, item, version, hash, async discard => {
                    await db.Pairs.SetPairErrorAsync(id, nameof(TextKey.FailRootUnbound), default);
                    await db.Pairs.WithVisibleNoticeAsync(id, leaf, discard, default);
                }, default);
            } catch (InvalidDataException e) when (e.Message == Text.Get(TextKey.NoticeDeleteRefused, (TextArg.Path, leaf))) { refused = true; }
            Check.Require(refused && File.Exists(path), "Confirmation ignored a pair change during verification");
            await db.Pairs.SetPairErrorAsync(id, null, default);
        }
        var mtime = File.GetLastWriteTimeUtc(path);
        await File.WriteAllTextAsync(path, "modified");
        File.SetLastWriteTimeUtc(path, mtime);
        Check.Require(item.Local == LocalStat.Read(path), "Fixture must preserve observed metadata");
        await Act(2, "delete", "--version", version);
        Check.Require(await File.ReadAllTextAsync(path) == "modified", "An old confirmation discarded changed bytes");
        await File.WriteAllTextAsync(path, "replacement bytes");
        await Act(2, "delete", "--version", version); // Disk moved ahead of observation.
        item = await Observe();
        await Act(2, "delete", "--version", version); // Now both the store and disk describe the replacement.
        var stale = await f.Call(0, "notices", "--pair", id);
        Check.Require(stale.Contains("Retry the item") && !stale.Contains("notices delete"), "Stale refusal still offered permanent deletion");
        var next = await Refusal(item);
        await Act(2, "delete", "--version", version); // The previous notice cannot confirm a new refusal.
        Check.Require(await File.ReadAllTextAsync(path) == "replacement bytes", "A stale notice removed the replacement");
        if (longPath) File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        await Act(0, "delete", "--version", next);
        Check.Require(!File.Exists(path), "Verified refusal did not remove the PC copy");
        await f.Call(0, "resume"); await f.Call(0, "repair", "--pair", id);
        while (f.Host.Progress(id)?.Phase != SyncShark.Core.Loop.PairPhase.Idle) await Task.Yield();
        var remaining = await f.Call(0, "notices", "--pair", id);
        Check.Require(remaining.Length == 0 && !Due(), "Normal loop did not settle the deleted file: " + remaining);
        await f.Call(0, "pause");
        if (!longPath) foreach (var name in new[] { "CON", "a:b" }) await ForbiddenName(f, pair, db, name);
    }
}
