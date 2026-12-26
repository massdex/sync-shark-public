using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.LocalFeed;
using SyncShark.Host;
using SyncShark.Host.Presentation;

namespace SyncShark.Core.Tests.Host;

/// <summary>A change to a pair that needs online-only files on this PC downloads them only once the user has agreed.</summary>
internal static class DownloadQuestionChecks
{
    private static readonly (string Name, byte[] Bytes)[] Files = [("a", [1, 2]), ("b", [3, 4, 5])];

    internal static async Task Run()
    {
        if (!PlaceholdersChecks.RegistrationAvailable(Path.GetTempPath(), nameof(DownloadQuestionChecks))) return;
        await Asks("a pair around it", (f, pair, download) => new HostApi(f.Host, f.Commands).Call("pair.add", Around(pair) with { Download = download }));
        await Asks("another folder", (f, pair, download) => new HostApi(f.Host, f.Commands).Call("pair.acceptRoots",
            new AcceptRoots(pair.Id, OptionKeys.FirstSyncValue, Local: f.Folder.CreateSubdirectory("Other").FullName, Download: download)));
        await Asks("a new first sync", (f, pair, download) => new HostApi(f.Host, f.Commands).Call("pair.acceptRoots",
            new AcceptRoots(pair.Id, OptionKeys.FirstSyncValue, Download: download)));
        await CommandLine();
        await Unrecorded(recorded: false, firstSyncDone: true);
        await Unrecorded(recorded: true, firstSyncDone: false);
        await OpenedWhilePaused();
        await OnePairCannotBeCounted();
        await NothingToAsk();
    }

    private static AddPair Around(PairDef pair) => new("Pair B", Path.GetDirectoryName(pair.LocalRoot)!, "/Outer", "account");

    // A paused, registered pair in a folder of its own inside another folder, with these online-only files.
    private static async Task<PairDef> Open(HostContractChecks.Fixture f, (string Name, byte[] Bytes)[] files, bool recorded = true, bool firstSyncDone = true)
    {
        await f.Start();
        f.Cloud.User.CreateFolder("/Outer");
        return await Register(f, "Pair A", "Inner", files, recorded, firstSyncDone);
    }

    private static async Task<PairDef> Register(HostContractChecks.Fixture f, string title, string folder, (string Name, byte[] Bytes)[] files, bool recorded = true, bool firstSyncDone = true)
    {
        f.Cloud.User.CreateFolder("/" + folder);
        var start = new PairDef(ResourceNames.NewId(), title, f.Folder.CreateSubdirectory("Outer").CreateSubdirectory(folder).FullName, "/" + folder, f.Cloud.Provider, "account",
            new([], [], Paused: true, FirstSyncs: [new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes)]), null, null);
        await f.Host.Add(await f.Bound(start), default);
        var store = f.Host.Store!;
        if (firstSyncDone) await store.Pairs.SetRulesAsync(start.Id, r => r with { FirstSyncs = [], FirstSynced = true }, default);
        var pair = store.Pairs.Find(start.Id)!;
        CloudFiles.Register(pair);
        foreach (var (name, bytes) in files)
        {
            var facts = f.Cloud.User.Create($"/{folder}/{name}", bytes);
            CloudFiles.CfCreatePlaceholders(pair.LocalRoot, name, (facts.Rev!, facts.Hash!, facts.Size), DateTimeOffset.UtcNow);
            if (recorded) await store.Observed.ApplyLocalAsync(pair.Id, [new(name, LocalStat.Read(Path.Combine(pair.LocalRoot, name)))], null, default);
        }
        return pair;
    }

    // Nothing was downloaded and nothing was changed.
    private static Task Untouched(HostContractChecks.Fixture f, PairDef pair, string what) => Untouched(f, [(pair, Files)], what);
    private static async Task Untouched(HostContractChecks.Fixture f, (PairDef Pair, (string Name, byte[] Bytes)[] Files)[] pairs, string what)
    {
        var after = await f.Host.List(default);
        Check.Require(after.Count == pairs.Length, $"{what}: a pair was added before the answer");
        foreach (var (pair, files) in pairs)
        {
            var now = after.Single(p => p.Id == pair.Id);
            Check.Require(now.LocalRoot == pair.LocalRoot && now.Roots == pair.Roots && now.Rules.FirstSyncs.Count == pair.Rules.FirstSyncs.Count &&
                SyncRoot.Binding(pair) == true, $"{what}: {pair.Name} changed before the answer");
            Check.Require(files.All(file => LocalFacts.IsPointer(LocalStat.Read(Path.Combine(pair.LocalRoot, file.Name)))), $"{what}: a file of {pair.Name} was downloaded before the answer");
        }
    }

    private static async Task Asks(string what, Func<HostContractChecks.Fixture, PairDef, bool, Task<ApiResult>> change)
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var pair = await Open(f, Files);
        var asked = await change(f, pair, false);
        Check.Require(asked is { Status: ApiResult.Choice, Reason: { } question } && question == ClientText.DownloadQuestion([(pair.Name, 2, 5)]) && question.Contains("Pair A: 2 files, 5 B"),
            $"{what}: unasked download, or a wrong question: {asked.Status} {asked.ShownReason()}");
        await Untouched(f, pair, what);
        var agreed = await change(f, pair, true);
        Check.Require(agreed.IsOk() && SyncRoot.Binding(pair) == null && Files.All(file => File.ReadAllBytes(Path.Combine(pair.LocalRoot, file.Name)).SequenceEqual(file.Bytes)),
            $"{what}: the agreed change answered {agreed.Status} {agreed.ShownReason()}");
    }

    // The command line shows the question and the option that agrees, and changes nothing without it.
    private static async Task CommandLine()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var pair = await Open(f, Files);
        string[] command = ["pairs", "root", "--pair", pair.Id, "--choice", "first-sync"];
        var refused = await f.Call(2, command);
        Check.Require(refused.Contains("Pair A: 2 files, 5 B" + Environment.NewLine) && refused.TrimEnd().EndsWith(Text.Get(TextKey.OnlineOnlyDownloadOption), StringComparison.Ordinal),
            "The refusal does not say what is downloaded or what to add: " + refused);
        await Untouched(f, pair, "the command line");
        await f.Call(0, [.. command, "--download"]);
        Check.Require(SyncRoot.Binding(pair) == null, "--download did not make the change");
    }

    // Without a complete record the question still says what is on the disk, and the change itself downloads nothing that was not agreed to.
    private static async Task Unrecorded(bool recorded, bool firstSyncDone)
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var pair = await Open(f, Files, recorded, firstSyncDone); var what = $"recorded={recorded}, first sync done={firstSyncDone}";
        var asked = await new HostApi(f.Host, f.Commands).Call("pair.add", Around(pair));
        Check.Require(asked is { Status: ApiResult.Choice, Reason: { } question } && question == ClientText.DownloadQuestion([(pair.Name, 2, 5)]),
            $"{what}: {asked.Status} {asked.ShownReason()}");
        string? refusal = null;
        try { await f.Host.Root(pair, new("", FirstRunPolicy.NewestWins, OneSidePolicy.RespectDeletes), await f.Host.ReadRoots(pair, default), default); }
        catch (InvalidDataException e) { refusal = e.Message; }
        Check.Require(refusal == Text.Get(TextKey.PairChangedDuringRequest), $"{what}: the change went on without the answer: {refusal}");
        await Untouched(f, pair, what);
    }

    // A file opened in full while the pair is paused is on this PC, although the record still calls it online-only: the question leaves it out, and with every file opened there is none.
    private static async Task OpenedWhilePaused()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var pair = await Open(f, Files); var api = new HostApi(f.Host, f.Commands);
        f.Host.Bindings.For(pair).Connect();
        void OpenInFull((string Name, byte[] Bytes) file)
        {
            var path = Path.Combine(pair.LocalRoot, file.Name);
            Check.Require(File.ReadAllBytes(path).SequenceEqual(file.Bytes) && !LocalFacts.IsPointer(LocalStat.Read(path)) && LocalFacts.IsPointer(f.Host.Store!.Pairs.Find(pair.Id, PathNames.Key(file.Name))?.Local),
                $"Setup: {file.Name} is not on this PC, or its record changed");
        }
        OpenInFull(Files[0]);
        var asked = await api.Call("pair.add", Around(pair));
        Check.Require(asked is { Status: ApiResult.Choice, Reason: { } question } && question == ClientText.DownloadQuestion([(pair.Name, 1, 3)]) && question.Contains("Pair A: 1 file, 3 B"),
            $"One of two files opened: {asked.Status} {asked.ShownReason()}");
        OpenInFull(Files[1]);
        var added = await api.Call("pair.add", Around(pair));
        Check.Require(added.IsOk() && SyncRoot.Binding(pair) == null, $"Both files opened: {added.Status} {added.ShownReason()}");
    }

    // While one of two pairs holds an item that cannot be read there is no question, because it would name only the other pair: the change refuses by itself.
    private static async Task OnePairCannotBeCounted()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var first = await Open(f, Files); (string Name, byte[] Bytes)[] beside = [("c", [6, 7, 8, 9])];
        await Register(f, "Pair C", "Beside", beside);
        // In the order in which the change goes through them.
        var pairs = (await f.Host.List(default)).Select(p => (Pair: p, Files: p.Id == first.Id ? Files : beside)).ToArray();
        var api = new HostApi(f.Host, f.Commands);
        Task<ApiResult> Add(bool download) => api.Call("pair.add", Around(first) with { Download = download });
        for (var i = 0; i < pairs.Length; i++)
        {
            var what = $"{pairs[i].Pair.Name} cannot be counted"; var held = Path.Combine(pairs[i].Pair.LocalRoot, "held"); File.WriteAllText(held, "fixture");
            var acl = TestDoubles.AclFixture.Deny(held, TestDoubles.AclFixture.MetadataAccess);
            try
            {
                var refused = await Add(false);
                // The change stops at the first pair that is not complete: at the item, or at the online-only files of the pair before it.
                Check.Require(i == 0 ? refused.Status == ApiResult.Failed && refused.ShownReason()?.Contains("held") == true
                    : refused is { Status: ApiResult.Refused, Refusal: TextKey.PairChangedDuringRequest }, $"{what}: {refused.Status} {refused.ShownReason()}");
                await Untouched(f, pairs, what);
            }
            finally { TestDoubles.AclFixture.Restore(held, acl); }
        }
        var asked = await Add(false);
        Check.Require(asked is { Status: ApiResult.Choice, Reason: { } question } && question.Contains("Pair A: 2 files, 5 B") && question.Contains("Pair C: 1 file, 4 B"),
            $"Both pairs can be counted: {asked.Status} {asked.ShownReason()}");
        await Untouched(f, pairs, "both pairs can be counted");
        var agreed = await Add(true);
        Check.Require(agreed.IsOk() && pairs.All(p => SyncRoot.Binding(p.Pair) == null && p.Files.All(file => File.ReadAllBytes(Path.Combine(p.Pair.LocalRoot, file.Name)).SequenceEqual(file.Bytes))),
            $"The agreed change for both pairs answered {agreed.Status} {agreed.ShownReason()}");
    }

    private static async Task NothingToAsk()
    {
        await using var f = new HostContractChecks.Fixture(registerShellRoots: true);
        var pair = await Open(f, []);
        var added = await new HostApi(f.Host, f.Commands).Call("pair.add", Around(pair));
        Check.Require(added.IsOk() && (await f.Host.List(default)).Count == 2 && SyncRoot.Binding(pair) == null, $"Without online-only files the change answered {added.Status} {added.ShownReason()}");
    }
}
