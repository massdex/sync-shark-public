using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class LocalWalkChecks
{
    internal static PairDef Pair(string root)
    {
        var id=DriveIdentity.Read(root).Identity;
        var text=id.FileIdHigh is {} high ? FormattableString.Invariant($"{high}:{id.FileId}") : id.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new("pair","Pair",true,root,"","provider","connection",new([],[]),FirstRunPolicy.NewestWins,true,new(unchecked((long)id.VolumeSerialNumber),text,"",""),null);
    }
    public static async Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var folder=dir.CreateSubdirectory("folder"); var file=Path.Combine(folder.FullName,"leaf"); File.WriteAllText(file,"fixture");
            var pair=Pair(dir.FullName); var scope=new PathScope(pair,DriveType.Fixed); var seen=new List<LocalSeen>();
            await foreach(var batch in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,scope,"folder",default)) seen.AddRange(batch.Seen);
            Check.Require(seen.Count==1 && seen[0]==new LocalSeen("folder/leaf",LocalStat.Read(file)),"Walk disagreed with the held file's stat");
            try { await foreach(var _ in LocalWalk.WalkAsync(folder.FullName,pair.Roots!,scope,null,default)) { } throw new InvalidDataException("Accepted another root"); }
            catch(ChangedUnderneathException e) when(e.Path==folder.FullName) { }
            File.Delete(file); Check.Require(LocalStat.Read(file) is null,"Missing file was reported present");
        }
        finally { dir.Delete(true); }
    }
}
