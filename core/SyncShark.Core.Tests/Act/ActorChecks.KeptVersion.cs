using System.Collections.Concurrent;
using SyncShark.Cases.Tests.Convergence;
using SyncShark.Core.Act;
using SyncShark.Core.Decide;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.Convergence;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Core.Tests.TestDoubles;

namespace SyncShark.Core.Tests.Act;

// This device's version comes back from a conflict that Dropbox won; when it cannot, no version is lost.
internal static partial class ActorChecks
{
    // Fails to install the kept version, after the present file went to the bin or while it is still in its place.
    private sealed class FailedInstall(ILocalFiles files, bool recycled) : PortableNames(files)
    {
        public override async Task<(LocalFacts Facts, string? Kept)?> TryRestore(PairDef pair, string path, RemoteFacts? source, LocalFacts? expected,
            (string Entry, string Path) copy, Func<IContentHash>? newHash, Func<Task<bool>> replacing, CancellationToken ct)
        {
            await replacing();
            if (recycled) await Recycle(pair, path, expected!, ct);
            throw new IOException();
        }
    }

    internal static async Task KeptVersion()
    {
        using var pc = new PcUser();
        var pair = LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        var bin = pc.At("bin"); ILocalFiles files = PcUser.Device(bin);
        byte[] mine = [1, 2, 3], theirs = [4, 5, 6], later = [7, 8, 9, 10];
        var written = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var provider = new Provider(); var lines = new ConcurrentQueue<string>();
        await using var db = await Db.OpenAsync(pc.At("kept.db"), default);
        await db.Pairs.AddAsync(pair, default);
        var actor = new Actor(pair, () => new(pair), db.Observed, db.Base, files, provider, provider, SettingsParser.Load(), new Loop.RepairChecks.Log(lines.Enqueue), TimeProvider.System, () => { });

        string At(string name) => Path.Combine(pair.LocalRoot, name);
        string Kept(string entry, string name) => Path.Combine(bin, entry, name);
        bool Holds(string path, byte[] bytes) => File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes);
        bool InBin(byte[] bytes) => new RecycleBinReader().RecoveredVersions(bin).Contains(VersionLedger.Id(bytes));
        ItemRow Row(string name) => db.Pairs.Find(pair.Id, PathNames.Key(name))!;
        Task Observe(string name) => db.Observed.ApplyLocalAsync(pair.Id, [new(name, files.Read(pair, name))], null, default);
        Step Next(string name, byte[]? local) => Decider.For(new(Row(name), null, DateTimeOffset.UtcNow, local == null ? null : Version(local).Hash, false, null, null, SettingsParser.Load().CaseRenameSuffix));
        async Task Changed(string name, byte[] bytes, string rev, long modified)
        {
            provider.DownloadBytes = bytes;
            await db.Observed.ApplyRemoteAsync(pair.Id, [new(name, Version(bytes) with { Id = name, Rev = rev, Modified = modified })], null, default);
        }
        async Task<string> Lost(string name)
        {
            await actor.RunAsync([new(Op.Download, Row(name), Note: nameof(TextKey.InfoNewestRemoteWon))], true, default);
            return SavedNotice.KeptEntry(Row(name).LastError) ?? throw new InvalidDataException("A conflict that Dropbox won did not name the kept version of " + name);
        }
        async Task<string> Conflict(string name)
        {
            File.WriteAllBytes(At(name), mine); File.SetLastWriteTimeUtc(At(name), written);
            await Observe(name);
            await Changed(name, theirs, "first", 1);
            var entry = await Lost(name);
            Check.Require(Holds(At(name), theirs) && Holds(Kept(entry, name), mine), "The notice names another bin entry than the one of the replaced file");
            return entry;
        }
        Task<bool> Use(string name, ILocalFiles? on = null) => SyncShark.Core.Loop.PairLoop.UseKeptAsync(pair, Row(name), SavedNotice.KeptEntry(Row(name).LastError)!, on ?? files, db, default);
        async Task<bool> Refused<T>(string name, ILocalFiles? on = null) where T : Exception
        {
            try { return !await Use(name, on); }
            catch (T) { return true; }
        }

        // The kept bytes come back with their own time, Dropbox's go to the bin, and the file is one edit against the known version.
        var used = await Conflict("used");
        Check.Require(!lines.Any(line => line.Contains(used, StringComparison.Ordinal)) && lines.Any(line => line.Contains(nameof(TextKey.InfoNewestRemoteWon), StringComparison.Ordinal)),
            "The log shows the bin entry, or no longer the reason");
        Check.Require(await Use("used") && Holds(At("used"), mine) && File.GetLastWriteTimeUtc(At("used")) == written && !File.Exists(Kept(used, "used")) && InBin(theirs),
            "The kept version did not take the place of Dropbox's");
        Check.Require(Row("used") is { LastError: null, Base.RemoteRev: "first" }, "The notice stayed, or the known Dropbox version was forgotten");
        await Observe("used");
        Check.Require(Next("used", null).Op == Op.NeedHash && Next("used", mine) is { Op: Op.Upload, Note: null, Row.Remote.Rev: "first" }, "The version used again is not an ordinary edit");

        // Dropbox changed meanwhile: an ordinary conflict, whose loser is kept again.
        await Changed("used", later, "second", new DateTimeOffset(written.AddYears(1)).ToUnixTimeSeconds());
        Check.Require(Next("used", mine) is { Op: Op.Download, Note: nameof(TextKey.InfoNewestRemoteWon) }, "A Dropbox change after the click did not meet the edit as a conflict");
        var again = await Lost("used");
        Check.Require(again != used && Holds(At("used"), later) && Holds(Kept(again, "used"), mine), "The second conflict lost a version or used an entry's name again");

        // The file changed since the notice.
        var stale = await Conflict("stale"); var before = Row("stale");
        File.WriteAllBytes(At("stale"), later);
        Check.Require(await Refused<ChangedUnderneathException>("stale") && Holds(At("stale"), later) && Holds(Kept(stale, "stale"), mine) && Row("stale") == before, "A changed file was replaced");
        await Observe("stale"); before = Row("stale");
        Check.Require(await Refused<ChangedUnderneathException>("stale") && Holds(At("stale"), later) && Holds(Kept(stale, "stale"), mine) && Row("stale") == before, "A file known to be changed was replaced");

        // The entry is there without its file, then gone.
        var gone = await Conflict("gone"); before = Row("gone");
        File.Delete(Kept(gone, "gone"));
        Check.Require(!await Use("gone") && Holds(At("gone"), theirs) && Row("gone") == before, "An empty entry changed something");
        Directory.Delete(Path.Combine(bin, gone));
        Check.Require(!await Use("gone") && Holds(At("gone"), theirs) && Row("gone") == before, "A missing entry changed something");

        // The present file could not leave: it and its notice stay.
        var held = await Conflict("held"); before = Row("held");
        Check.Require(await Refused<IOException>("held", new FailedInstall(files, recycled: false)) && Holds(At("held"), theirs) && Holds(Kept(held, "held"), mine) && Row("held") == before,
            "A refusal before the replacement did not leave the record as it was");

        // The last step failed: the ordinary turn brings the present file back and deletes nothing in Dropbox.
        var failed = await Conflict("failed");
        Check.Require(await Refused<IOException>("failed", new FailedInstall(files, recycled: true)) && !File.Exists(At("failed")) && Row("failed").Base == null, "Setup: the present file did not leave");
        await Observe("failed");
        provider.DownloadBytes = theirs;
        var step = Next("failed", null);
        Check.Require(step is { Op: Op.Download, Note: null }, "A file that left for the kept version reads as deleted on this device");
        await actor.RunAsync([step], true, default);
        Check.Require(Holds(At("failed"), theirs) && Holds(Kept(failed, "failed"), mine), "The present file did not come back, or the kept version is lost");
    }
}
