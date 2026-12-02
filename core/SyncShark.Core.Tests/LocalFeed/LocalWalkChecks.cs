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
        await PhysicalWalk();
        await OwnedWalk();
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
    private static async Task PhysicalWalk()
    {
        using var pc = new Convergence.PcUser();
        var root = Directory.CreateDirectory(pc.At("pair"));
        var sub = root.CreateSubdirectory("excluded");
        var outside = Directory.CreateDirectory(pc.At("outside"));
        File.WriteAllText(Path.Combine(outside.FullName,"outside-leaf"),"outside");
        pc.Junction("", "pair/excluded/junction", "outside");
        var leaf = Path.Combine(sub.FullName,"denied"); File.WriteAllText(leaf,"inside");
        var acl = TestDoubles.AclFixture.Deny(leaf,TestDoubles.AclFixture.MetadataAccess);
        try
        {
            var pair = Pair(root.FullName);
            var excluded = new PathScope(pair with { Rules = new([new(Side.Local,"excluded")],[]) },DriveType.Fixed);
            await foreach (var batch in LocalWalk.WalkAsync(root.FullName,pair.Roots!,excluded,null,default))
                Check.Require(batch.Seen.Count+batch.Unread.Count+batch.Skipped.Count==0,"Scoped observation entered an exclusion");
            foreach (var start in new string?[]{null,"excluded","excluded/junction"})
            {
                List<string> seen=[], blocked=[];
                await foreach (var batch in LocalWalk.WalkAsync(root.FullName,pair.Roots!,start,default))
                { seen.AddRange(batch.Seen.Select(row=>row.Path)); blocked.AddRange(batch.Blocking.Select(row=>row.Key)); }
                bool link = start=="excluded/junction";
                Check.Require(link ? seen.Count==0 && blocked.Count==0 : seen.SequenceEqual(["excluded"]) && blocked.SequenceEqual(["excluded/denied"]),
                    "Physical walk must report the unread name, never cross or block on a junction");
            }
        }
        finally { TestDoubles.AclFixture.Restore(leaf,acl); }
    }
    private static async Task OwnedWalk()
    {
        var dir = Directory.CreateTempSubdirectory(); var id = Guid.NewGuid().ToString("N");
        try
        {
            var pair = Pair(dir.FullName); CloudFiles.Register(dir.FullName,id);
            try
            {
                int fetches=0;
                var connection=CloudFiles.CfConnectSyncRoot(dir.FullName,(request,_,_,offset,length)=>
                { Interlocked.Increment(ref fetches); CloudFiles.CfExecute(request,offset,length,null); },_=>{},new Loop.RepairChecks.Log(_=>{}));
                try
                {
                    CloudFiles.CfCreatePlaceholders(dir.FullName,"pointer",("rev",new string('a',64),3),DateTimeOffset.UtcNow);
                    var facts=LocalStat.Read(Path.Combine(dir.FullName,"pointer"));
                    Check.Require(facts is {Size:3} && LocalFacts.IsOnlineOnlyAttributes(facts.Cloud),"Stat skipped or hydrated an owned pointer");
                    List<LocalSeen> seen=[];
                    await foreach(var batch in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,null,default))
                    { seen.AddRange(batch.Seen); Check.Require(batch.Blocking.Count==0,"A readable owned pointer blocked materialization"); }
                    Check.Require(seen.SequenceEqual([new LocalSeen("pointer",facts)]) && fetches==0,"Walk disagreed with stat or requested bytes");
                }
                finally { CloudFiles.CfDisconnectSyncRoot(connection); }
            }
            finally { CloudFiles.Unregister(id); }
        }
        finally { dir.Delete(true); }
    }
}
