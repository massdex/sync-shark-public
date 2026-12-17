using Massdex.SyncShark.Desktop.Tests.TestSupport;
using Massdex.SyncShark.Desktop.Host.Contracts;
using Massdex.SyncShark.Desktop.Host;
using Massdex.SyncShark.Desktop.Host.Fake;

namespace Massdex.SyncShark.Desktop.Tests.Host;

public class ReleasedCommandTests
{
    private readonly PairInfo pair = TestHost.Pair("one", "sample", @"C:\sample", "/sample", "account");
    private ReleasedCommandHost Host() => new(new[] { pair });

    [Fact]
    public async Task Lost_result_does_not_repeat_effect() {
        var host=Host(); host.LoseNextReply=true; var reply=await host.Call("pair.update",new PairUpdate(pair.Definition.Id,NewFilesOnlineOnly:true));
        Assert.Equal("unknown",reply.Status); Assert.True(host.Pairs.Single().Definition.Rules.NewFilesOnlineOnly); Assert.Equal(1,host.Sends);
    }
    [Theory]
    [InlineData("../sibling")]
    [InlineData(@"C:\outside")]
    public async Task Invalid_paths_leave_rules_unchanged(string path) {
        var host=Host(); var reply=await host.Call("pair.setExclusion",new SetExclusion(pair.Definition.Id,[new(path,FolderStateChange.PcOnly)])); Assert.Equal("invalid",reply.Status); Assert.Empty(host.Pairs.Single().Definition.Rules.Exclusions);
    }
    /// <summary>The demo host refuses a delete whose requested version is stale.</summary>
    [Fact]
    public async Task Demo_delete_rejects_a_stale_version_in_the_request() {
        var host=Host(); host.Items(pair.Definition.Id).Add(TestHost.Notice("refusal","docs/a","v2"));
        Assert.Equal("stale",(await host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(pair.Definition.Id,"docs/a","v1"))).Status);
        Assert.Single(host.Items(pair.Definition.Id)); Assert.Equal("ok",(await host.Call("item.deleteRefusedVersion",new DeleteRefusedVersion(pair.Definition.Id,"docs/a","v2"))).Status); Assert.Empty(host.Items(pair.Definition.Id));
    }
}
