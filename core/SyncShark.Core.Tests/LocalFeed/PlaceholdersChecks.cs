using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class PlaceholdersChecks
{
    public static async Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var path=Path.Combine(dir.FullName,"offline"); File.WriteAllText(path,"fixture"); File.SetAttributes(path,FileAttributes.Offline);
            Check.Require(LocalStat.Read(path) is {Size:-1},"An offline file must be present, not synced");
            var pair=LocalWalkChecks.Pair(dir.FullName); var skipped=false;
            await foreach(var b in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,new(pair,DriveType.Fixed),null,default)) skipped |= b.Skipped.Contains((PathNames.Key("offline"),false));
            Check.Require(skipped && Placeholders.IsLinkReparseTag(0xa000000c),"Did not distinguish skipped entries from absent ones"); // IO_REPARSE_TAG_SYMLINK
        }
        finally { dir.Delete(true); }
    }
}
