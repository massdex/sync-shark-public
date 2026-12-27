using System.Text;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Loop;
using SyncShark.Core.Tests.Act;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Loop;

/// <summary>Checks which online-only files an inner pair must leave alone, count or download.</summary>
internal static class CoveredPairCheck
{
    internal static async Task Residency(CopyInDropboxChecks.Fixture f)
    {
        const string folder = "keep", kept = folder + "/file", changed = "revised";
        var pair = f.Inner with { Rules = f.Inner.Rules with { Removals = [new(folder, Side.Remote)] } };
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, folder));
        var cold = await f.SyncedCold("unchanged");
        var staying = await f.SyncedCold(kept);
        // Only a pinned predecessor would expose an inner pair that reapplies the outer pin after replacement.
        var before = await f.SyncedCold(changed, pinned: true);
        Check.Require(LocalFacts.IsPointer(cold.Local) && LocalFacts.IsPointer(staying.Local) && LocalFacts.IsPointer(before.Local) &&
            before.Local!.Cloud.HasFlag(LocalFacts.Pinned), "Expected three online-only files, the changed one pinned");
        var cloud = new FakeDropbox(TimeProvider.System);
        var replacement = Encoding.UTF8.GetBytes("replacement");
        var next = cloud.User.Create(pair.RemoteRoot + "/" + changed, replacement);
        await f.Db.Observed.ApplyRemoteAsync(pair.Id, [new(changed, next)], null, default);
        var batch = new DueBatch([cold, staying, f.Row(changed)], [], pair, new(pair));
        var settings = SettingsParser.Load();
        var log = new RepairChecks.Log(f.Lines.Enqueue);
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, f.Db.Observed, log);
        var loop = new PairLoop(pair, f.Db, volume, PcUser.Device(), _ => new((cloud, cloud)), settings, log, TimeProvider.System);
        var feed = new RemoteFeed.RemoteFeed(pair, cloud, f.Db.Observed, new(1));
        await BatchPlanner.Turn(loop, f.Actor(pair, reader: cloud), batch, cloud, feed, caught: false, owned: false, DateTimeOffset.UtcNow, f.Db, settings, log, new(), default);

        Check.Require(LocalFacts.IsPointer(f.Local(cold.Path)) && !f.Fetched.Contains(cold.Remote!.Rev!) && f.Row(cold.Path) is { Tries: 0, LastError: null },
            "Inner pair did not leave the unchanged file online-only");
        Check.Require(f.Local(kept) is { Size: >= 0 } full && !LocalFacts.IsPointer(full) && File.ReadAllText(Path.Combine(pair.LocalRoot, kept)) == kept,
            "The folder kept on the PC still has an online-only file or the wrong bytes");
        var installed = f.Row(changed);
        var path = Path.Combine(pair.LocalRoot, changed);
        Check.Require(installed.Base?.RemoteRev == next.Rev && installed.Local is { Size: >= 0 } local && !LocalFacts.IsPointer(local) &&
            !LocalFacts.IsPointer(f.Local(changed)) && File.ReadAllBytes(path).SequenceEqual(replacement), "Inner pair did not install and record the changed bytes");
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            using var handle = LocalNative.Open(path, LocalNative.ReadAttributes, FileShare.ReadWrite);
            CloudFiles.CfGetPlaceholderInfo(handle, out var synced);
            Check.Require(!synced, "Inner pair gave the replacement its own sync tick");
        }
        Check.Require(!installed.Local!.Cloud.HasFlag(LocalFacts.Pinned) && !attributes.HasFlag(LocalFacts.Pinned),
            "Inner pair pinned the replacement");
    }

    internal static async Task CountWithoutLogin()
    {
        using var pc = new PcUser();
        var (pair, cloud) = await RepairChecks.Bound(pc);
        pair = pair with { Id = Guid.NewGuid().ToString("N") };
        await using var db = await RepairChecks.Stored(pc, pair);
        var log = new RepairChecks.Log();
        await using var volume = new VolumeFeed(Path.GetPathRoot(pair.LocalRoot)!, db.Observed, log);
        var loop = new PairLoop(pair, db, volume, PcUser.Device(), _ => throw new InvalidOperationException("Count requested a login"), SettingsParser.Load(), log, TimeProvider.System);
        var denied = Path.Combine(pair.LocalRoot, "denied");
        File.WriteAllText(denied, "local");
        var acl = AclFixture.Deny(denied, AclFixture.MetadataAccess);
        try
        {
            await loop.MaterializeAsync(default, download: false);
            throw new InvalidDataException("Unreadable file counted as zero");
        }
        catch (ChangedUnderneathException e) when (e.Path == "denied") { }
        finally { AclFixture.Restore(denied, acl); }
        Check.Require(await loop.MaterializeAsync(default, download: false) == (0L, 0L), "Full file counted as online-only");
        if (!LocalFeed.PlaceholdersChecks.RegistrationAvailable(pair.LocalRoot, nameof(CountWithoutLogin))) return;
        CloudFiles.Register(pair);
        try
        {
            var remote = cloud.User.Create("/Parent/cold", [1, 2]);
            CloudFiles.CfCreatePlaceholders(pair.LocalRoot, "cold", (remote.Rev!, remote.Hash!, remote.Size), DateTimeOffset.UtcNow);
            Check.Require(await loop.MaterializeAsync(default, download: false) == (1L, remote.Size) && LocalFacts.IsPointer(LocalStat.Read(Path.Combine(pair.LocalRoot, "cold"))), "Physical count missed or filled the online-only file");
        }
        finally { CloudFiles.Unregister(pair.Id); }
    }
}
