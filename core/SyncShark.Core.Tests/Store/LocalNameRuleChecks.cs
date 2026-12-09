using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Core.Store;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Store;

// The store records local names by the device's own rules; every rule refuses an unsafe relative path.
internal static class LocalNameRuleChecks
{
    public static async Task Run()
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            await using (var portable = await Db.OpenAsync(Path.Combine(temp.FullName, "portable.db"), new PortableNames(), default))
            {
                var p = await Pair(portable, temp.FullName);
                await Local(portable, p, "CON.txt");
                Check.Require(portable.Pairs.Find(p, PathNames.Key("CON.txt"))?.Path == "CON.txt", "A device whose rules allow CON.txt could not record it");
                foreach (var path in new[] { "..", "a/../b", ".", "a\\b", "a//b", "a\u0001b" }) await Refused(portable, p, path);
            }
            await using (var windows = await Db.OpenAsync(Path.Combine(temp.FullName, "windows.db"), new LocalWrites(), default))
            {
                var p = await Pair(windows, temp.FullName);
                foreach (var path in new[] { "CON.txt", "trailing.", "..", "a\u0001b" }) await Refused(windows, p, path);
                await Local(windows, p, "a\\b");
                Check.Require(windows.Pairs.Find(p, PathNames.Key("a/b"))?.Path == "a/b", "The Windows rule no longer joins a backslash path");
            }
            // A host that reopens its existing store at startup records names by its own device's rules.
            var data = Path.Combine(temp.FullName, "data");
            Directory.CreateDirectory(Path.GetDirectoryName(ResourceNames.DatabasePath(data))!);
            string reopened;
            await using (var created = await Db.OpenAsync(ResourceNames.DatabasePath(data), new PortableNames(), default)) reopened = await Pair(created, temp.FullName);
            var host = new global::SyncShark.Host.Host(_ => throw new NotSupportedException(), new PortableNames(), (_, _) => throw new NotSupportedException());
            await host.AttachAsync(data, () => { }, default);
            Check.Require(host.Refusal == null && host.Store != null, "The host did not reopen its existing store");
            await using (var store = host.Store!)
            {
                await Local(store, reopened, "CON.txt");
                Check.Require(store.Pairs.Find(reopened, PathNames.Key("CON.txt"))?.Path == "CON.txt", "A reopened store lost the device's rule for CON.txt");
            }
        }
        finally { temp.Delete(true); }
        await Picker(new PortableNames(), invalid: true);
        await Picker(null, invalid: false);
    }

    // The local folder picker reads a backslash path by the device's rule: elsewhere it names one folder, not a/b; Windows keeps it as a/b.
    private static async Task Picker(ILocalFiles? local, bool invalid)
    {
        await using var f = new Host.HostContractChecks.Fixture(local: local); await f.Start();
        var pair = await f.AddPaused("Pair A");
        Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "a", "b", "Inner"));
        var api = new HostApi(f.Host, f.Commands);
        Task<ApiResult> Call(string method, object input, string? instance = null) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, JsonSerializer.SerializeToElement(input), instance)), default);
        var hello = (HostInfo)(await Call("host.get", new { })).Value!;
        async Task<ApiResult> Children(string path) => await Call("folder.children", new { pair = pair.Id, side = OptionKeys.LocalValue, path }, hello.Instance);
        var slash = await Children("a/b");
        Check.Require(slash.IsOk() && ((IEnumerable<FolderChild>)slash.Value!).Contains(new("Inner", true)), "The picker did not list a/b");
        var backslash = await Children("a\\b");
        Check.Require(invalid ? backslash.Status == ApiResult.Invalid : backslash.IsOk() && ((IEnumerable<FolderChild>)backslash.Value!).Contains(new("Inner", true)),
            invalid ? "The picker opened a/b for a name the device refuses" : "The Windows picker no longer reads a backslash as a separator");
    }

    private static async Task<string> Pair(Db db, string root)
    {
        var pair = new PairDef("pair", "Pair", root, "", "dropbox", "account", new([], []), null, null);
        await db.Pairs.AddAsync(pair, default);
        return pair.Id;
    }

    private static Task Local(Db db, string p, string path) => db.Observed.ApplyLocalAsync(p, [new(path, new LocalFacts(false, 1, 1, 1))], null, default);

    private static async Task Refused(Db db, string p, string path)
    {
        try { await Local(db, p, path); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("The store recorded the refused local name " + path);
    }
}
