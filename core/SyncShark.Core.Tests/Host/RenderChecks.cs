using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class RenderChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start(); await f.Call(0,"pause"); var pair = await f.Add("A");
        var store = f.Host.Store!.Observed; var file = new LocalFacts(false, 1, 1, 1);
        await store.ApplyLocalAsync(pair.Id, [new("parent", new LocalFacts(true,1,1,1)), new("parent/visible", file), new("elsewhere", file)], null, default);
        await f.Host.Exclusion(pair,Side.Remote,"parent/excluded",true,default);
        await f.Host.Exclusion(f.Host.Store!.Pairs.Find(pair.Id)!,Side.Local,"outside",true,default);
        var row = f.Host.Store.Pairs.Find(pair.Id,PathNames.Key("parent"))!;
        await f.Host.Store.Base.RecordAsync(pair.Id,[new(row,RecordKind.Failed,row.Local,null,null,nameof(TextKey.InfoFolderKept),long.MaxValue)],default);
        var text = await f.Call(0,"notices","--pair",pair.Id); Check.Require(text.Contains("parent/visible") && text.Contains("parent/excluded") && !text.Contains("outside") && !text.Contains("elsewhere"), "Kept-folder output crossed its subtree or omitted an unseen exclusion");
    }
}
