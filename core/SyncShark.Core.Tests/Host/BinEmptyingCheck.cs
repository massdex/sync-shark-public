using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SyncShark.Core.Tests.Host;

/// <summary>A confirmed empty removes every entry listed at its start; what arrives while it waits or walks,
/// and an entry it cannot remove, stay known and restorable.</summary>
internal sealed class BinEmptyingCheck : IAsyncDisposable
{
    private readonly Convergence.PcUser pc = new();
    private readonly PairDef pair;
    private readonly string[] bins;
    private readonly ILocalFiles[] files;
    private readonly HostContractChecks.Fixture fixture;
    private readonly TaskCompletionSource listing = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<Task> betweenBins = () => Task.CompletedTask;
    private readonly Dictionary<string,(int Bin,RemoteFacts Source,(string Entry,string Path) Copy)> kept = [];

    private BinEmptyingCheck()
    {
        pair = LocalFeed.LocalWalkChecks.Pair(Directory.CreateDirectory(pc.At("pair")).FullName);
        bins = [pc.At("first"), pc.At("second")];
        files = [.. bins.Select(bin => new SyncShark.Core.Act.LocalWrites { RecoveryRoot = bin })];
        fixture = new(wrapLocal: _ => new PortableNames { EmptyBin = EmptyBoth });
    }

    public async ValueTask DisposeAsync() { await fixture.DisposeAsync(); pc.Dispose(); }

    public static async Task Run()
    {
        await Arrivals();
        await HeldEntry();
        await UnpluggedBin();
    }

    private static async Task<BinEmptyingCheck> Start()
    {
        var check = new BinEmptyingCheck();
        await using (await Db.OpenAsync(check.fixture.PathToStore,default)) { }
        await check.fixture.Start();
        return check;
    }

    private static async Task HeldEntry()
    {
        await using var check = await Start();
        await check.Keep(0,"held");
        var (_,_,copy) = check.kept["held"];
        string status;
        using (File.Open(Path.Combine(check.bins[0],copy.Entry,copy.Path),FileMode.Open,FileAccess.Read,FileShare.Read))
            status = (await new HostApi(check.fixture.Host,check.fixture.Commands).Call("bin.empty",new EmptyBin(false))).Status;
        var wrong = await check.Wrong("held");
        Check.Require(status == ApiResult.Unknown && wrong.Count == 0,"An entry that could not be removed was reported as gone: " + status + ", " + string.Join(", ",wrong));
    }

    private static async Task UnpluggedBin()
    {
        await using var check = await Start();
        await check.Keep(0,"listed first");
        await check.Keep(1,"unplugged");
        var (bin,away) = (check.bins[1],check.bins[1] + "-away");
        check.betweenBins = () => { Directory.Move(bin,away); return Task.CompletedTask; };
        await new HostApi(check.fixture.Host,check.fixture.Commands).Call("bin.empty",new EmptyBin(false));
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
        var confirmed = new HostApi(fixture.Host,fixture.Commands).Call("bin.empty",new EmptyBin(false));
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

    private void SetRefused(string entry, bool refused)
    {
        using var user = WindowsIdentity.GetCurrent();
        var rule = new FileSystemAccessRule(user.User!,FileSystemRights.ListDirectory,AccessControlType.Deny);
        var folder = new DirectoryInfo(Path.Combine(bins[0],entry));
        var access = folder.GetAccessControl();
        if (refused) access.AddAccessRule(rule); else access.RemoveAccessRule(rule);
        folder.SetAccessControl(access);
    }

    private async Task<IReadOnlySet<string>> EmptyBoth(IEnumerable<string> roots, IReadOnlySet<string>? listed, CancellationToken ct)
    {
        var first = await files[0].EmptyBin!(roots,listed,ct);
        if (listed != null) await betweenBins();
        var all = first.Union(await files[1].EmptyBin!(roots,listed,ct)).ToHashSet();
        if (listed == null) listing.SetResult();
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
