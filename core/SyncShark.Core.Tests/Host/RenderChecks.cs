using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class RenderChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start(); await f.Call(0,"pause"); var pair = await f.Add("A");
        var store = f.Host.Store!.Observed; var file = new LocalFacts(false, 1, 1, 1);
        await store.ApplyLocalAsync(pair.Id, [new("parent/visible", file), new("elsewhere", file)], null, default);
        pair = pair with { Rules = new([new(Side.Remote,"parent/excluded"), new(Side.Local,"outside")], []) };
        using var output = new StringWriter();
        await Render.Notice(new(pair.Id, "parent", nameof(TextKey.InfoFolderKept), null, 0, 0), pair, store, output, default);
        var text = output.ToString(); Check.Require(text.Contains("parent/visible") && text.Contains("parent/excluded") && !text.Contains("outside") && !text.Contains("elsewhere"), "Kept-folder output crossed its subtree or omitted an unseen exclusion");
    }
}
