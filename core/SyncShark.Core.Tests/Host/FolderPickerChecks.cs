using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.TestDoubles;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

/// <summary>Which folder the local folder picker opens for a typed path.</summary>
internal static class FolderPickerChecks
{
    public static async Task Run()
    {
        await Picker(true);
        await Picker(false);
    }

    // The local folder picker reads a backslash path by the device's rule: elsewhere it names one folder, not a/b; Windows keeps it as a/b.
    private static async Task Picker(bool invalid)
    {
        await using var f = new HostContractChecks.Fixture(wrapLocal: invalid ? files => new PortableNames(files) : null); await f.Start();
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
}
