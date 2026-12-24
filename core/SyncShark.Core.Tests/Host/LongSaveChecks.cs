using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>While a Save lists or a removal downloads, the host answers the user's other commands.</summary>
internal static class LongSaveChecks
{
    internal static async Task Run()
    {
        await Listing();
        if (PlaceholdersChecks.RegistrationAvailable(Path.GetTempPath(), nameof(LongSaveChecks))) await Download();
    }

    // Two paused pairs; a held call to Dropbox keeps a command of the first one waiting.
    private sealed class Pairs(HostContractChecks.Fixture f, HostChecks.Probe probe, HostApi api, PairDef pair, PairDef other)
    {
        internal HostApi Api => api;
        internal PairDef Pair => f.Host.Store!.Pairs.Find(pair.Id)!;
        internal PairDef Other => other;

        internal static async Task<Pairs> Open(HostContractChecks.Fixture f, Func<HostChecks.Probe> probe)
        {
            await f.Start();
            var pair = await f.AddPaused("Pair A"); var other = await f.AddPaused("Pair B");
            return new(f, probe(), new(f.Host, f.Commands), pair, other);
        }

        // Runs the command until it waits for the held call, does something else, and returns the command's answer.
        internal async Task<ApiResult> During<T>(string held, string method, T input, Func<Task> meanwhile)
        {
            var call = probe.Hold(held);
            var asked = api.Call(method, input);
            try {
                await HostWaits.Comes("the command waited for Dropbox", call.Entered.Task, asked);
                await HostWaits.Comes("the host answered another command meanwhile", meanwhile());
            } finally { call.Release.TrySetResult(); }
            return await HostWaits.Comes("the held command ended", asked);
        }

        internal async Task PauseOther()
        {
            var paused = await api.Call("pair.setPaused", new SetPaused(true, other.Id, f.Host.Settings.Clock.GetUtcNow().AddDays(1)));
            Check.Require(paused.IsOk(), $"Pause meanwhile answered {paused.Status} {paused.ShownReason()}");
        }

        internal SetExclusion Ticks(string path, string state, string? oneSide = null) => new(pair.Id, [new(path, state, null, oneSide)]);
    }

    private static async Task Listing()
    {
        HostChecks.Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe ??= new(cloud));
        var p = await Pairs.Open(f, () => probe!);
        foreach (var path in new[] { "a/file", "b/file" }) f.Cloud.User.Create("/Pair A/Parent/" + path, []);
        Check.Require((await p.Api.Call("pair.setExclusion", p.Ticks("Parent", FolderStateChange.NotSynced))).IsOk(), "Setup: the folder was not left out");
        var tick = p.Ticks("Parent/a", FolderStateChange.Synced, FolderStateChange.Keep);
        var raced = await p.During(nameof(IRemoteReader.ChildrenAsync), "pair.setExclusion", tick, async () =>
            Check.Require((await p.Api.Call("pair.setExclusion", p.Ticks("Other", FolderStateChange.NotSynced))).IsOk(), "A second Save was refused during a listing"));
        Check.Require(raced is { Status: ApiResult.Refused, Refusal: TextKey.PairChangedDuringRequest } && p.Pair.Rules.Exclusions.Select(e => e.Path).ToHashSet().SetEquals(["Parent", "Other"]),
            $"A Save made for other ticks answered {raced.Status} {raced.ShownReason()}");
        var saved = await p.During(nameof(IRemoteReader.ChildrenAsync), "pair.setExclusion", tick, p.PauseOther);
        Check.Require(saved.IsOk() && p.Pair.Rules.Exclusions.Select(e => e.Path).ToHashSet().SetEquals(["Parent/b", "Other"]), $"A Save that lists answered {saved.Status} {saved.ShownReason()}");
    }

    private static async Task Download()
    {
        HostChecks.Probe? probe = null;
        await using var f = new HostContractChecks.Fixture(cloud => probe ??= new(cloud), registerShellRoots: true);
        var p = await Pairs.Open(f, () => probe!);
        CloudFiles.Register(p.Pair);
        f.Host.Bindings.For(p.Pair).Connect();
        string Stored(string folder) => Path.Combine(p.Pair.LocalRoot, folder, "file");
        foreach (var folder in new[] { "Kept", "Rest" }) {
            Directory.CreateDirectory(Path.Combine(p.Pair.LocalRoot, folder));
            var facts = f.Cloud.User.Create("/Pair A/" + folder + "/file", [1, 2]);
            CloudFiles.CfCreatePlaceholders(Path.Combine(p.Pair.LocalRoot, folder), "file", (facts.Rev!, facts.Hash!, facts.Size), DateTimeOffset.UtcNow);
            await f.Host.Store!.Observed.ApplyLocalAsync(p.Pair.Id, [new(folder + "/file", LocalStat.Read(Stored(folder)))], null, default);
        }
        // The Save itself downloads nothing: it marks the files of its own folder, and the removal waits for the turn that downloads them.
        var kept = await p.Api.Call("pair.setExclusion", p.Ticks("Kept", FolderStateChange.PcOnly));
        bool Marked(string folder) => LocalStat.Read(Stored(folder)) is { } file && LocalFacts.IsPointer(file) && file.Cloud.HasFlag(LocalFacts.Pinned);
        Check.Require(kept.IsOk() && p.Pair.Rules is { Exclusions.Count: 0, Removals: [{ Path: "Kept", Started: false }] } && Marked("Kept") && LocalFacts.IsPointer(LocalStat.Read(Stored("Rest"))) && !Marked("Rest"),
            $"A Save that keeps online-only files on the PC answered {kept.Status} {kept.ShownReason()}");
        var (removing, rest) = (p.Pair, Stored("Rest"));
        var removed = await p.During(nameof(IRemoteReader.DownloadAsync), "pair.remove", new RemovePair(removing.Id, OptionKeys.DownloadValue), p.PauseOther);
        Check.Require(removed.IsOk() && (await f.Host.List(default)).Single().Id == p.Other.Id && SyncRoot.Binding(removing) == null && File.ReadAllBytes(rest) is [1, 2],
            $"A removal that downloads answered {removed.Status} {removed.ShownReason()}");
    }
}
