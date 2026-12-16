using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class IgnoreRuleDeltaChecks
{
    public static async Task Run()
    {
        await using var fixture = new HostContractChecks.Fixture();
        await fixture.Start();
        var pair = await fixture.AddPaused("Pair A");
        var api = new HostApi(fixture.Host,fixture.Commands);
        Task<ApiResult> Call(string method, object input, string? instance = null) => api.Call(ApiWire.Frame(PipeFrame.Call,
            new ApiCall(ApiWire.Version,method,JsonSerializer.SerializeToElement(input,ApiWire.Json),instance)),default);
        var hello = (HostInfo)(await Call("host.get",new {})).Value!;
        var rule = new IgnoreRule(IgnoreRule.KindName.FileExtension,"TMP");
        var add = new PairUpdate(pair.Id, IgnoreRuleDelta: new(rule,true));
        var remove = new PairUpdate(pair.Id, IgnoreRuleDelta: new(rule,false));
        var independent = new IgnoreRule(IgnoreRule.KindName.FolderName,"cache");
        await fixture.Call(0,"ignores","set","--pair",pair.Id,"--rules",IgnoreRule.Format(independent));
        Check.Require((await Call("pair.update",add,hello.Instance)).Value is PairDef added &&
            added.Rules.Ignores.SequenceEqual(IgnoreRule.Normalize([independent,rule])),"Adding a rule lost the independent CLI edit");
        Check.Require((await Call("pair.update",add with { Ignores = [] },hello.Instance)).Status == ApiResult.Invalid,
            "Accepted a whole-list replacement with a single-rule edit");
        Check.Require((await Call("pair.update",remove,hello.Instance)).Value is PairDef removed &&
            removed.Rules.Ignores.SequenceEqual([independent]),"Removing one rule changed an unrelated rule");
    }
}
