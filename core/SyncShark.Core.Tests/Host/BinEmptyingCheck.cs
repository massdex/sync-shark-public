using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;
using SyncShark.Host.Presentation;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace SyncShark.Core.Tests.Host;

/// <summary>A confirmed empty removes every entry listed at its start; what arrives while it waits or walks,
/// and an entry it cannot remove, stay known and restorable. The size limit at a start takes the oldest entries. The size that the host tells follows all of that without a count.</summary>
internal sealed class BinEmptyingCheck : IAsyncDisposable
{
    private readonly Convergence.PcUser pc = new();
    private readonly PairDef pair;
    private readonly string[] bins;
    private readonly ILocalFiles[] files;
    private readonly HostContractChecks.Fixture fixture;
    private readonly TaskCompletionSource listing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<Task> afterListing = () => Task.CompletedTask;
    private Func<Task> betweenBins = () => Task.CompletedTask;
    private Func<CancellationToken,Task> counted = _ => Task.CompletedTask;
    private volatile int counts;
    private string? uncounted;
    private string? shown;
    private readonly List<long> limits = [];
    private long limit = long.MaxValue;
    private Func<CancellationToken,Task> limiting = _ => Task.CompletedTask;
    private readonly Dictionary<string,(int Bin,RemoteFacts Source,(string Entry,string Path) Copy)> kept = [];

    private BinEmptyingCheck()
    {
        pair = LocalFeed.LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        bins = [pc.At("first"), pc.At("second")];
        files = [.. bins.Select(bin => new SyncShark.Core.Act.LocalWrites { RecoveryRoot = bin })];
        fixture = new(wrapLocal: _ => new BothBins(this) { EmptyBin = EmptyBoth });
    }

    public async ValueTask DisposeAsync() { await fixture.DisposeAsync(); pc.Dispose(); }

    public static async Task Run()
    {
        await Arrivals();
        await HeldEntry();
        await UnpluggedBin();
        await SizeFollows();
        await OneCount();
        await SizeFalls();
        await LostRecords();
        await LimitAtStart();
        await UnderTheSameLetter();
        await ShownElsewhere();
        await OneNameOnTwoBins();
        await OneOfTwo();
        await UncountedBin();
    }

    private static async Task<BinEmptyingCheck> Start(Func<CancellationToken,Task>? counted = null)
    {
        var check = new BinEmptyingCheck();
        // The first bin is there from the start, and empty.
        File.WriteAllText(check.pc.At("pair/first"),"");
        var made = (await check.files[0].Recycle(check.pair,"first",check.files[0].Read(check.pair,"first")!,default))!.Value;
        Directory.Delete(Path.Combine(check.bins[0],made.Entry),true);
        if (counted != null) check.counted = counted;
        await using (await Db.OpenAsync(check.fixture.PathToStore,default)) { }
        await check.fixture.Start();
        return check;
    }

    private static async Task HeldEntry()
    {
        await using var check = await Start();
        await check.Keep(0,"held");
        var (_,_,copy) = check.kept["held"];
        ApiResult reply;
        using (File.Open(Path.Combine(check.bins[0],copy.Entry,copy.Path),FileMode.Open,FileAccess.Read,FileShare.Read))
            reply = await check.Call(new(false));
        var wrong = await check.Wrong("held");
        Check.Require(reply.Status == ApiResult.Failed && reply.ShownReason() == ClientText.Get(ClientKey.SyncSharkDidNotComplete) && wrong.Count == 0,
            "An entry that could not be removed was not told as such: " + reply + ", " + string.Join(", ",wrong));
    }

    private static async Task UnpluggedBin()
    {
        await using var check = await Start();
        await check.Keep(0,"listed first");
        await check.Keep(1,"unplugged");
        var (bin,away) = (check.bins[1],check.bins[1] + "-away");
        check.betweenBins = () => { Directory.Move(bin,away); return Task.CompletedTask; };
        await check.Call(new(false));
        Directory.Move(away,bin);
        var wrong = await check.Wrong("unplugged");
        wrong.AddRange(await check.Wrong("listed first"));
        Check.Require(wrong.Count == 0,"With one bin out of reach, its entry must stay known and the other bin's go: " + string.Join(", ",wrong));
    }

    private static async Task Arrivals()
    {
        await using var check = await Start();
        check.betweenBins = async () => { await check.Keep(0,"behind the walk"); await check.Keep(1,"ahead of the walk"); };
        var wrong = await check.Empty();
        foreach (var name in check.kept.Keys) wrong.AddRange(await check.Wrong(name));
        Check.Require(check.kept.Count == 7 && wrong.Count == 0,"Wrong after emptying: " + string.Join(", ",wrong));
    }

    private async Task<List<string>> Empty()
    {
        await Keep(0,"listed first");
        await Keep(1,"listed second");
        var unfilled = ResourceNames.NewId();
        Directory.CreateDirectory(Path.Combine(bins[0],unfilled));
        var refused = ResourceNames.NewId();
        Directory.CreateDirectory(Path.Combine(bins[0],refused));
        SetRefused(refused,true);
        var gate = fixture.Host.Gate;
        await Check.Within("the host's gate was free",ct => gate.WaitAsync(ct));
        var confirmed = Call(new(false));
        try {
            try { await HostWaits.Comes("the bins were listed before the gate",listing.Task,confirmed); }
            finally { SetRefused(refused,false); }
            await Keep(0,"filled while waiting",unfilled);
            await Keep(0,"refused, then filled",refused);
            await Keep(1,"arrived while waiting");
        } finally { gate.Release(); await HostWaits.Comes("the confirmed emptying ended",confirmed); }
        var status = (await confirmed).Status;
        return status == ApiResult.Ok ? [] : [status];
    }

    // What goes in, is deleted there or is restored moves the number, never below zero, and nothing is counted for it.
    private static async Task SizeFollows()
    {
        await using var check = await Start();
        await check.Holds(0,"an empty bin");
        await check.Keep(0,"deleted");
        await check.Keep(1,"restored");
        await check.Holds("deleted".Length + "restored".Length,"two files that went in");
        await check.files[0].EmptyBin!([],null,new HashSet<string> { Path.Combine(check.bins[0],check.kept["deleted"].Copy.Entry) },default);
        await check.Holds("restored".Length,"a file deleted in the bin");
        var wrong = await check.Wrong("restored");
        await check.Holds(0,"a restored file");
        Directory.CreateDirectory(check.pc.At("pair/folder/inner"));
        File.WriteAllText(check.pc.At("pair/folder/one"),"one");
        File.WriteAllText(check.pc.At("pair/folder/inner/three"),"three");
        var folder = (await check.files[0].Recycle(check.pair,"folder",check.files[0].Read(check.pair,"folder")!,default))!.Value;
        await Check.Within("a whole folder was added",async ct =>
        {
            while (await check.Size() != "one".Length + "three".Length)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        });
        File.AppendAllText(Path.Combine(check.bins[0],folder.Entry,"folder","one"),"grown by hand");
        await check.files[0].EmptyBin!([],null,new HashSet<string> { Path.Combine(check.bins[0],folder.Entry) },default);
        await check.Holds(0,"more bytes gone than were known");
        await check.Keep(0,"later");
        await check.Holds("later".Length,"a file after that");
        Check.Require(wrong.Count == 0 && check.counts == 2,$"The number took {check.counts} counts, or a restore failed: " + string.Join(", ",wrong));
    }

    // The first count is waited for; later ones leave the old number standing. Whoever asks while one runs gets that one, with what went in meanwhile.
    private static async Task OneCount()
    {
        var (walked,release) = (new SemaphoreSlim(0),new SemaphoreSlim(0));
        await using var check = await HostWaits.Comes("the host started while the bins were counted",Task.Run(() => Start(async ct =>
        {
            walked.Release();
            await release.WaitAsync(ct);
        })));
        await Check.Within("the host counted at its start",ct => walked.WaitAsync(ct));
        var first = check.Size();
        await check.Keep(0,"meanwhile");
        Check.Require(!first.IsCompleted,"A size was told before the first count ended");
        release.Release();
        Check.Require(await first == "meanwhile".Length,"The first count lost what went in during it");
        var api = new HostApi(check.fixture.Host,check.fixture.Commands);
        var frame = ApiWire.CallFrame("bin.empty",new EmptyBin(true,true),api.instance);
        var again = new[] { api.Call(frame,default), api.Call(frame,default) }; // A frame is dispatched on this thread: both ask before the count is let go.
        await Check.Within("a new count ran",ct => walked.WaitAsync(ct));
        await check.Keep(0,"during");
        await check.Holds("meanwhile".Length + "during".Length,"a number asked for during a new count");
        release.Release();
        var answers = await Task.WhenAll(again);
        Check.Require(answers.All(answer => Sum(answer) == "meanwhile".Length + "during".Length) && check.counts == 2,
            $"Two askers got {string.Join(" and ",answers.Select(Sum))} from {check.counts - 1} counts");
        Check.Require((await check.Call(new(false,true))).Status == ApiResult.Invalid && check.kept.Count == 2 && await check.Size() != 0,"An emptying took a wish for a count");
        Check.Require(JsonSerializer.Serialize(new EmptyBin(true),ApiWire.Json) == "{\"preview\":true}","A preview without a new count changed its form");
        Check.Require(JsonSerializer.Serialize(new EmptyBin(false,Folder:"bin"),ApiWire.Json) == "{\"preview\":false,\"folder\":\"bin\"}","An emptying without a shown folder changed its form");
        Check.Require(JsonSerializer.Serialize(new PrivateBinSize("bin",1),ApiWire.Json) == "{\"folder\":\"bin\",\"bytes\":1}","A bin that is shown by its name changed its form");
    }

    // Emptying counts nothing before it, the number falls while it works, and one count follows it.
    private static async Task SizeFalls()
    {
        await using var check = await Start();
        await check.Holds(0,"an empty bin");
        await check.Keep(0,"listed first");
        await check.Keep(1,"listed second");
        await check.Holds("listed first".Length + "listed second".Length,"a full bin");
        (long? Size,int Counts) halfway = default;
        check.betweenBins = async () => halfway = (await check.Size(),check.counts);
        var reply = await check.Call(new(false));
        Check.Require(reply.IsOk() && halfway == ("listed second".Length,2),$"Halfway through an emptying: {halfway}, {reply}");
        await HostWaits.Until("a count followed the emptying",() => check.counts == 4);
        await check.Holds(0,"an emptied bin");
    }

    // The files are gone whatever the store says of them, so only the log tells that it could not be written.
    private static async Task LostRecords()
    {
        await using var check = await Start();
        await check.Holds(0,"an empty bin");
        await check.Keep(0,"listed alone");
        using var app = LogFiles.OpenApp(check.fixture.Folder.FullName);
        using var store = check.fixture.Host.Store!.Connect();
        using var rename = store.Connection.CreateCommand();
        rename.CommandText = "ALTER TABLE recovery RENAME TO unavailable_recovery";
        rename.ExecuteNonQuery();
        var reply = await check.Call(new(false));
        var lines = RunLogChecks.ProcessLines(check.fixture.Folder.FullName);
        Check.Require(reply.IsOk() && lines.Count(line => line.Contains(nameof(Db.PruneRecoveryAsync),StringComparison.Ordinal)) == 1,
            $"Only the store write failed: {reply}, " + string.Join(" | ",lines));
        await check.Holds(0,"a bin emptied without its records");
    }

    // The oldest goes with its record and its bytes. Neither the start nor a stop waits for the look, the look waits for no count, and a count follows it.
    private static async Task LimitAtStart()
    {
        await using var check = await Start();
        await check.Keep(1,"listed oldest");
        await check.Keep(1,"middle");
        await check.Keep(1,"newest");
        foreach (var (name,age) in new[] { ("listed oldest",3), ("middle",2), ("newest",1) })
            Directory.SetLastWriteTimeUtc(Path.Combine(check.bins[check.kept[name].Bin],check.kept[name].Copy.Entry),DateTime.UtcNow.AddHours(-age));
        var (looking,release) = (new SemaphoreSlim(0),new SemaphoreSlim(0));
        await check.fixture.Stop();
        check.limits.Clear();
        check.limit = "middle".Length + "newest".Length;
        check.limiting = async ct =>
        {
            looking.Release();
            await release.WaitAsync(ct);
        };
        await check.fixture.Restart();
        await Check.Within("the look began",ct => looking.WaitAsync(ct));
        Check.Require((await check.SetLimit(0)).IsOk(),"The host was not ready while it looked");
        await check.fixture.Restart(); // Its stop ends the look that is held.
        Check.Require(check.limits.SequenceEqual([100_000_000_000]) && check.kept.Keys.All(check.InBin),"Without a limit the bins were read, or a look that was stopped deleted something");
        Check.Require((await check.SetLimit(3)).IsOk(),"Setup: the limit was not saved");
        await check.Size();
        var before = check.counts;
        var counting = new SemaphoreSlim(0);
        check.counted = ct => counting.WaitAsync(ct);
        release.Release();
        await check.fixture.Restart();
        await HostWaits.Until("the oldest entry and its record were gone while the bins were counted",() => !check.InBin("listed oldest") && !check.Known("listed oldest"));
        counting.Release(4);
        await HostWaits.Until("a count followed the look",() => check.counts == before + 4);
        await HostWaits.Until("the size followed the limit",() => check.Size().GetAwaiter().GetResult() == "middle".Length + "newest".Length);
        var wrong = new List<string>();
        foreach (var name in check.kept.Keys) wrong.AddRange(await check.Wrong(name));
        Check.Require(check.limits.SequenceEqual([100_000_000_000, 3_000_000_000]) && wrong.Count == 0,"Wrong after the limit: " + string.Join(", ",wrong));
    }

    // Two drives take turns under one letter, and the second one is a copy of the first. What asks for the first one reaches nothing of the second, also when they change after the listing, and the folder that both are shown under names neither.
    private static async Task UnderTheSameLetter()
    {
        await using var check = await Start();
        var (first,second) = (check.bins[0],check.bins[1]);
        check.shown = check.pc.At("shown");
        await check.Keep(0,"stays");
        await check.Keep(1,"other");
        var copied = Path.Combine(second,check.kept["stays"].Copy.Entry,"copied");
        Directory.CreateDirectory(Path.GetDirectoryName(copied)!);
        File.WriteAllText(copied,"copied");
        bool Whole() => File.Exists(copied) && check.InBin("other") && check.Known("other");
        Directory.Move(second,second + "-away");
        var told = Sizes(await check.Call(new(true)));
        Check.Require(told.SequenceEqual([new(first,"stays".Length,check.shown)]),"The first drive is told as " + string.Join(", ",told));
        check.afterListing = () =>
        {
            Directory.Move(first,first + "-away");
            Directory.Move(second + "-away",second);
            return Task.CompletedTask;
        };
        var reply = await check.Call(new(false,Folder: first));
        Check.Require(reply.Status == ApiResult.Absent && Whole(),$"The first drive was gone when the gate opened and was not answered absent, or the second one was emptied: {reply}");
        check.afterListing = () => Task.CompletedTask;
        foreach (var name in new[] { first, check.shown })
        {
            reply = await check.Call(new(false,Folder: name));
            Check.Require(reply.Status == ApiResult.Absent && Whole(),$"The other drive answered to {name}: {reply}");
        }
        told = Sizes(await check.Call(new(true)));
        Check.Require(told.SequenceEqual([new(second,"other".Length + "copied".Length,check.shown)]),"The second drive is told as " + string.Join(", ",told));
        Directory.Move(first + "-away",first);
        Check.Require(check.InBin("stays") && check.Known("stays"),"The first drive lost its entry");
    }

    // A bin asked for by its name is emptied only while it is still shown under the folder of the request; shown under another folder it is absent and every entry and record stays.
    private static async Task ShownElsewhere()
    {
        await using var check = await Start();
        check.shown = check.pc.At("shown");
        await check.Keep(0,"stays");
        await check.Keep(0,"kept");
        var old = check.shown + "-old";
        var reply = await check.Call(new(false,Folder: check.bins[0],Shown: old));
        var entries = Directory.EnumerateDirectories(check.bins[0]).Count();
        var stays = check.kept.Keys.All(name => check.InBin(name) && check.Known(name));
        Check.Require(reply.Status == ApiResult.Absent && entries == 2 && stays,$"A bin shown under another folder answered to {old}: {reply}");
        await HostWaits.Until("the start count ended", () => check.counts >= 1);
        var counts = check.counts;
        var now = check.shown;
        check.afterListing = () =>
        {
            check.shown = old;
            return Task.CompletedTask;
        };
        reply = await check.Call(new(false,Folder: check.bins[0],Shown: now));
        entries = Directory.EnumerateDirectories(check.bins[0]).Count();
        stays = check.kept.Keys.All(name => check.InBin(name) && check.Known(name));
        Check.Require(reply.Status == ApiResult.Absent && entries == 2 && stays && check.counts == counts,
            $"A bin shown under another folder when the gate opened was not absent, or something went: {reply}");
        check.afterListing = () => Task.CompletedTask;
        check.shown = now;
        reply = await check.Call(new(false,Folder: check.bins[0],Shown: check.shown));
        var gone = check.kept.Keys.All(name => !check.InBin(name) && !check.Known(name));
        Check.Require(reply.IsOk() && gone,$"The bin shown under the folder of the request was not emptied: {reply}");
    }

    // No bin is named: one bin is away when the bins are listed and comes back before they are visited with an entry of a listed name and another file in it. That file stays; the listed entry of the first bin goes.
    private static async Task OneNameOnTwoBins()
    {
        await using var check = await Start();
        await check.Keep(0,"listed first");
        await check.Keep(1,"kept away");
        var (second,away) = (check.bins[1],check.bins[1] + "-away");
        Directory.Move(second,away);
        var copied = Path.Combine(away,check.kept["listed first"].Copy.Entry,"copied");
        Directory.CreateDirectory(Path.GetDirectoryName(copied)!);
        File.WriteAllText(copied,"copied");
        check.afterListing = () =>
        {
            Directory.Move(away,second);
            return Task.CompletedTask;
        };
        var reply = await check.Call(new(false));
        var stays = File.Exists(Path.Combine(second,check.kept["listed first"].Copy.Entry,"copied"));
        Check.Require(reply.IsOk() && stays && !check.InBin("listed first") && !check.Known("listed first"),
            $"A copied entry that arrived after the listing went, or the listed entry stayed: {reply}");
    }

    // Emptying names one bin: only its listed entries, their records and its number go. What arrives in it meanwhile stays, and a folder that is no bin empties nothing.
    private static async Task OneOfTwo()
    {
        await using var check = await Start();
        await check.Holds(0,"an empty bin");
        await check.Keep(0,"listed first");
        await check.Keep(1,"other");
        var copied = Directory.CreateDirectory(Path.Combine(check.bins[1],check.kept["listed first"].Copy.Entry));
        File.WriteAllText(Path.Combine(copied.FullName,"copied"),"copied");
        await check.Holds("listed first".Length + "other".Length + "copied".Length,"two bins filled");
        var counts = check.counts;
        foreach (var folder in new[] { check.pc.Root, check.bins[0] + "-away", check.pc.At("pair"), "" })
        {
            var refused = await check.Call(new(false,Folder: folder));
            Check.Require(refused.Status == ApiResult.Absent && check.kept.Keys.All(check.InBin) && check.kept.Keys.All(check.Known),$"A folder that is no bin was not refused, or something went: {refused}");
        }
        check.afterListing = () =>
        {
            check.afterListing = () => Task.CompletedTask;
            return check.Keep(0,"arrived");
        };
        var reply = await check.Call(new(false,Folder: check.bins[0]));
        var left = Directory.EnumerateDirectories(check.bins[1]).Count();
        Check.Require(reply.IsOk() && left == 2 && File.Exists(Path.Combine(copied.FullName,"copied")),$"Emptying one bin left {left} of the 2 entries of the other: {reply}");
        await HostWaits.Until("a count of the emptied bin followed",() => check.counts == counts + 1);
        await HostWaits.Until("each bin has its own number",() => Sizes(check.Call(new(true)).GetAwaiter().GetResult())
            .SequenceEqual([new(check.bins[0],"arrived".Length), new(check.bins[1],"other".Length + "copied".Length)]));
        await check.Keep(1,"in");
        var moved = Sizes(await check.Call(new(true)));
        Check.Require(moved.SequenceEqual([new(check.bins[0],"arrived".Length), new(check.bins[1],"other".Length + "copied".Length + "in".Length)]),"What went into one bin was told for the other: " + string.Join(", ",moved));
        var wrong = new List<string>();
        foreach (var name in check.kept.Keys) wrong.AddRange(await check.Wrong(name));
        moved = Sizes(await check.Call(new(true)));
        Check.Require(wrong.Count == 0 && moved.SequenceEqual([new(check.bins[0],0), new(check.bins[1],"copied".Length)]) && check.counts == counts + 1,
            $"After the restores: {string.Join(", ",moved)}, {check.counts - counts} counts, wrong: {string.Join(", ",wrong)}");
        await check.Call(new(true,true,check.bins[1]));
        Check.Require(check.counts == counts + 2,$"A new count of one bin counted {check.counts - counts - 1}");
    }

    // One bin that cannot be counted keeps no other from its number, and is named in its own failure. A bin that is unplugged is gone from the next answer.
    private static async Task UncountedBin()
    {
        await using var check = await Start();
        await check.Holds(0,"an empty bin");
        check.uncounted = check.bins[1];
        await check.Keep(0,"counted");
        await check.Keep(1,"unreadable");
        var good = await check.Call(new(true,Folder: check.bins[0]));
        Check.Require(good.IsOk() && Sizes(good).SequenceEqual([new(check.bins[0],"counted".Length), new(check.bins[1],null)]),"A bin beside one that cannot be counted has no number: " + good);
        foreach (var request in new EmptyBin[] { new(true,Folder: check.bins[1]), new(true) })
        {
            var failed = await check.Call(request);
            Check.Require(failed.Status == ApiResult.Failed && Sizes(failed).SequenceEqual(Sizes(good)),"The failed count was not told with the bins there are: " + failed);
        }
        Directory.Move(check.bins[1],check.bins[1] + "-away");
        var rest = await check.Call(new(true,Folder: check.bins[1]));
        Check.Require(rest.IsOk() && Sizes(rest).SequenceEqual([new(check.bins[0],"counted".Length)]),"An unplugged bin is still told: " + rest);
    }

    private Task<ApiResult> SetLimit(int gigabytes) => new HostApi(fixture.Host,fixture.Commands).Call("host.setSettings",new HostSettings(RecycleBinMaxGigabytes: gigabytes));

    private bool InBin(string name) => File.Exists(Path.Combine(bins[kept[name].Bin],kept[name].Copy.Entry,kept[name].Copy.Path));

    private bool Known(string name) => fixture.Host.Store!.Observed.RecoveryAsync(name,kept[name].Source.Hash!,"",default).GetAwaiter().GetResult() != null;

    private Task<ApiResult> Call(EmptyBin request) => new HostApi(fixture.Host,fixture.Commands).Call("bin.empty",request);

    private async Task<long?> Size() => Sum(await Call(new(true)));

    private static long? Sum(ApiResult answer) => Sizes(answer).Sum(bin => bin.Bytes);

    private static IReadOnlyList<PrivateBinSize> Sizes(ApiResult answer) => ApiExchange.Optional<IReadOnlyList<PrivateBinSize>>(answer) ?? throw new InvalidDataException(answer.ToString());

    private async Task Holds(long bytes,string after)
    {
        var size = await Size();
        Check.Require(size == bytes,$"After {after} the size was {size}, not {bytes}");
    }

    private void SetRefused(string entry, bool refused)
    {
        using var user = WindowsIdentity.GetCurrent();
        var rule = new FileSystemAccessRule(user.User!,FileSystemRights.ListDirectory,AccessControlType.Deny);
        var folder = new DirectoryInfo(Path.Combine(bins[0],entry));
        var access = folder.GetAccessControl();
        if (refused) access.AddAccessRule(rule); else access.RemoveAccessRule(rule);
        folder.SetAccessControl(access);
    }

    private async Task<IReadOnlySet<string>> EmptyBoth(IEnumerable<string> roots, string? folder, IReadOnlySet<string>? listed, CancellationToken ct)
    {
        var first = await files[0].EmptyBin!(roots,folder,listed,ct);
        if (listed != null) await betweenBins();
        var all = first.Union(await files[1].EmptyBin!(roots,folder,listed,ct)).ToHashSet();
        if (listed != null) return all;
        await afterListing();
        listing.TrySetResult();
        return all;
    }

    private async Task<List<string>> Wrong(string name)
    {
        var (bin,source,copy) = kept[name];
        var stays = !name.StartsWith("listed",StringComparison.Ordinal);
        var wrong = new List<string>();
        if (File.Exists(Path.Combine(bins[bin],copy.Entry,copy.Path)) != stays) wrong.Add("file: " + name);
        if ((await fixture.Host.Store!.Observed.RecoveryAsync(name,source.Hash!,"",default) != null) != stays) wrong.Add("record: " + name);
        var restored = await files[bin].TryRestore(pair,name,source,null,copy,fixture.Cloud.NewHash,() => Task.FromResult(true),default);
        if ((restored != null) != stays) wrong.Add("restore: " + name);
        return wrong;
    }

    // Both bins as those of one device that counts on the thread it is called on. A count tells itself and can be held once it has walked them.
    private sealed class BothBins(BinEmptyingCheck check) : PortableNames(check.files[0]), ILocalFiles
    {
        Action<string,long>? ILocalFiles.BinMoved
        {
            set
            {
                foreach (var bin in check.files) bin.BinMoved = value;
            }
        }

        async Task<IReadOnlySet<string>> ILocalFiles.TrimBinAsync(IEnumerable<string> roots,TimeProvider clock,int days,CancellationToken ct)
        {
            var first = await check.files[0].TrimBinAsync(roots,clock,days,ct);
            return first.Union(await check.files[1].TrimBinAsync(roots,clock,days,ct)).ToHashSet();
        }

        // The bytes that the host asks for are noted; the pass runs over the second bin with a limit that short files reach.
        async Task<IReadOnlySet<string>> ILocalFiles.LimitBinAsync(IEnumerable<string> roots,long bytes,CancellationToken ct)
        {
            check.limits.Add(bytes);
            await check.limiting(ct);
            return await check.files[1].LimitBinAsync(roots,check.limit,ct);
        }

        Task<IReadOnlyList<string>> ILocalFiles.BinFoldersAsync(IEnumerable<string> roots,CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>([.. check.files.SelectMany(bin => bin.BinFoldersAsync(roots,ct).GetAwaiter().GetResult())]);

        string ILocalFiles.ShownBin(string folder) => check.shown ?? folder;

        Task<long> ILocalFiles.BinSizeAsync(IEnumerable<string> roots,string folder,CancellationToken ct)
        {
            if (folder == check.uncounted) throw new IOException(folder);
            var bytes = check.files.Sum(bin => bin.BinSizeAsync(roots,folder,ct).GetAwaiter().GetResult());
            Interlocked.Increment(ref check.counts);
            check.counted(ct).GetAwaiter().GetResult();
            return Task.FromResult(bytes);
        }
    }

    // Puts a version into a bin with its store record, as sync does; a given entry is a folder that was created earlier and is filled now.
    private async Task Keep(int bin, string name, string? entry = null)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(name);
        File.WriteAllBytes(pc.At("pair/" + name),bytes);
        var copy = (await files[bin].Recycle(pair,name,files[bin].Read(pair,name)!,default))!.Value;
        if (entry != null)
        {
            File.Move(Path.Combine(bins[bin],copy.Entry,copy.Path),Path.Combine(bins[bin],entry,copy.Path));
            Directory.Delete(Path.Combine(bins[bin],copy.Entry));
            copy.Entry = entry;
        }
        using var hash = fixture.Cloud.NewHash();
        hash.Append(bytes);
        var source = new RemoteFacts(false,name,"revision",hash.Finish(),bytes.Length,1);
        kept.Add(name,(bin,source,copy));
        using var store = fixture.Host.Store!.Connect();
        using var save = store.Connection.CreateCommand();
        save.CommandText = $"INSERT INTO recovery(remote_id,hash,entry,relative_path) VALUES('{name}','{source.Hash}','{copy.Entry}','{copy.Path}')";
        save.ExecuteNonQuery();
    }
}
