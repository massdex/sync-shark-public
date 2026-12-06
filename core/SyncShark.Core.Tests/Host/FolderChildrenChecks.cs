using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Fakes;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class FolderChildrenChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture();
        await f.Start();
        var pair = await f.AddPaused("Pair A");
        var folder = Directory.CreateDirectory(Path.Combine(pair.LocalRoot, "Parent"));
        folder.CreateSubdirectory("Nested");
        File.WriteAllText(Path.Combine(folder.FullName, "LocalFile"), "");
        f.Cloud.User.Create("/Pair A/Parent/Nested/Grandchild", []);
        f.Cloud.User.Create("/Pair A/Parent/RemoteFile", []);
        var api = new HostApi(f.Host, f.Commands);
        Task<ApiResult> Call(string method, object input, string? instance = null) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version, method, JsonSerializer.SerializeToElement(input), instance)), default);
        var hello = (HostInfo)(await Call("host.get", new {})).Value!;
        Task<ApiResult> Children(string side, string path) => Call("folder.children", new { pair = pair.Id, side, path }, hello.Instance);
        foreach (var side in new[] { OptionKeys.LocalValue, SetExclusion.Remote }) {
            var root = await Children(side, "");
            Check.Require(root.IsOk() && ((IEnumerable<FolderChild>)root.Value!).Contains(new("Parent", true)), "Pair root not listed");
            var result = await Children(side, "Parent");
            var file = side == OptionKeys.LocalValue ? "LocalFile" : "RemoteFile";
            Check.Require(result.IsOk() && ((IEnumerable<FolderChild>)result.Value!).ToHashSet().SetEquals([new(file, false), new("Nested", true)]), "Expected only direct children across all pages");
        }
        folder.CreateSubdirectory("LocalOnly");
        f.Cloud.User.CreateFolder("/Pair A/Parent/RemoteOnly");
        foreach (var (side, name) in new[] { (OptionKeys.LocalValue,"RemoteOnly"), (SetExclusion.Remote,"LocalOnly") }) {
            var missing = await Children(side,"Parent/" + name);
            Check.Require(missing.IsOk() && missing.Value is List<FolderChild> { Count: 0 }, "Missing side must list no children");
        }
        f.Cloud.Faults.Add(new(nameof(IRemoteReader.ChildrenAsync), 1, 1, FaultKind.ListingFailed));
        Check.Require((await Children(SetExclusion.Remote, "Parent")).Status == ApiResult.Partial, "Interrupted listing reported complete");
        var away = pair.LocalRoot + ".away";
        Directory.Move(pair.LocalRoot, away);
        try { Check.Require((await Children(OptionKeys.LocalValue, "Parent/RemoteOnly")).Status == ApiResult.Partial, "Offline local root listed as an empty folder"); }
        finally { Directory.Move(away, pair.LocalRoot); }
    }
}
