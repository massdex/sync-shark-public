using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Store;
using SyncShark.Host;

namespace SyncShark.Core.Tests.Host;

internal static class RenderChecks
{
    public static async Task Run()
    {
        await using var f = new HostContractChecks.Fixture(); await f.Start(); var pair = await f.AddPaused("A");
        var store = f.Host.Store!.Observed; var file = new LocalFacts(false, 1, 1, 1);
        await store.ApplyLocalAsync(pair.Id, [new("parent", new LocalFacts(true,1,1,1)), new("parent/visible", file), new("elsewhere", file)], null, default);
        await new FolderStatesSave(f.Host).SaveFolders(pair,[new("parent/excluded",FolderStateChange.NotSynced)],false,default);
        await new FolderStatesSave(f.Host).SaveFolders(f.Host.Store!.Pairs.Find(pair.Id)!,[new("outside",FolderStateChange.NotSynced)],false,default);
        await store.ApplyLocalAsync(pair.Id,[new("link",LocalFacts.Unread(false,TextKey.SkipLink))],null,default);
        var skipped = await f.Call(0,"notices","--pair",pair.Id);
        Check.Require(skipped.Contains(Text.Get(TextKey.SkipLink,(TextArg.Path,"link"))),"Notices omitted the concrete skip reason");
        var row = f.Host.Store.Pairs.Find(pair.Id,PathNames.Key("parent"))!;
        await f.Host.Store.Base.RecordAsync(pair.Id,[new(row,RecordKind.Failed,row.Local,null,null,nameof(TextKey.InfoFolderKept),long.MaxValue)],default);
        var text = await f.Call(0,"notices","--pair",pair.Id); Check.Require(text.Contains("parent/visible") && text.Contains("parent/excluded") && !text.Contains("outside") && !text.Contains("elsewhere"), "Kept-folder output crossed its subtree or omitted an unseen exclusion");
    }
}
