using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class LocalWalkChecks
{
    internal static PairDef Pair(string root)
    {
        var id=DriveIdentity.Read(root).Identity;
        var text=id.FileIdHigh is {} high ? FormattableString.Invariant($"{high}:{id.FileId}") : id.FileId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new("pair","Pair",root,"","provider","connection",new([],[]),new(unchecked((long)id.VolumeSerialNumber),text,"",""),null);
    }
    public static async Task Run()
    {
        await PhysicalWalk();
        SelectedNames();
        await OwnedWalk();
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var folder=dir.CreateSubdirectory("folder"); var file=Path.Combine(folder.FullName,"leaf"); File.WriteAllText(file,"fixture");
            var pair=Pair(dir.FullName); var scope=new PathScope(pair,DriveType.Fixed); var seen=new List<LocalSeen>();
            await foreach(var batch in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,scope,LocalStat.Read(pair,"folder"),default)) seen.AddRange(batch.Seen);
            Check.Require(seen.Count==1 && seen[0]==new LocalSeen("folder/leaf",LocalStat.Read(file)),"Walk disagreed with the held file's stat");
            LocalSeen? full=null;
            await foreach(var batch in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,scope,LocalStat.Read(pair,"folder"),default,nominate:true)) full=batch.Seen.Single();
            var range=LocalWalk.ReadRangeRoot(dir.FullName,pair.Roots!,"folder/leaf",true,scope,null);
            Check.Require(range is not null && range==full,"Range read disagreed with the full walk");
            try { await foreach(var _ in LocalWalk.WalkAsync(folder.FullName,pair.Roots!,scope,null,default)) { } throw new InvalidDataException("Accepted another root"); }
            catch(ChangedUnderneathException e) when(e.Path==folder.FullName) { }
            File.Delete(file); Check.Require(LocalStat.Read(file) is null,"Missing file was reported present");
        }
        finally { dir.Delete(true); }
    }
    private static void SelectedNames()
    {
        using var pc = new Convergence.PcUser();
        var pair = Pair(pc.Root);
        ILocalFiles files = new SyncShark.Core.Act.LocalWrites();
        const string parent = "re\u0301sume\u0301/Café", name = "résumé/Café/piñata", leaf = "pin\u0303ata";
        var dir = Directory.CreateDirectory(pc.At(parent));
        var original = Path.Combine(dir.FullName, leaf);
        File.WriteAllText(original, "bytes");
        var item = LocalStat.Read(original)!;
        Check.Require(files.Read(pair, name) == item && LocalStat.Read(pair, name).Path == parent + "/" + leaf, "A mixed path lost its selected parent");
        using (var input = files.Source(pair, name, item)) Check.Require(input.ReadByte() == 'b', "Upload opened another spelling");
        files.Move(pair, name, "résumé/Café/PIÑATA", item, true);
        Check.Require(dir.EnumerateFiles().Single().Name == "PIN\u0303ATA", "A case rename changed normalization");
        files.Folder(pair, "résumé/Café/élève", null);
        Check.Require(Directory.Exists(Path.Combine(dir.FullName, "élève")) && !Directory.Exists(pc.At("résumé")), "Missing child was not created under its selected parent");
        Check.Require(LocalStat.Read(pair, "e\u0301\ud800") == new LocalSeen("é\ud800", null), "A missing name lost its unpaired surrogate");
        const string mixed = "é-e\u0301";
        File.WriteAllText(pc.At(mixed), "bytes");
        Check.Require(LocalStat.Read(pc.At(mixed)) != null && LocalStat.Read(pair, mixed) == new LocalSeen(PathNames.Composed(mixed), null),
            "A logical lookup tried the journal-only mixed spelling");
        var longName = new string('é', LocalWalk.MaxNameCharacters / 2 + 1);
        var longPath = pc.At(longName); File.WriteAllText(longPath, "bytes"); File.Delete(longPath);
        Check.Require(files.Read(pair, longName) == null && LocalWalk.ReadRangeRoot(pair.LocalRoot, pair.Roots!, longName, false, new(pair), null) is { Facts: null },
            "An oversized optional spelling prevented a proved absence");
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
            var excluded = new PathScope(pair with { Rules = new([new("excluded")],[]) },DriveType.Fixed);
            List<LocalSeen> scoped = [];
            await foreach (var batch in LocalWalk.WalkAsync(root.FullName,pair.Roots!,excluded,null,default))
            {
                scoped.AddRange(batch.Seen);
                Check.Require(batch.Unread.Count==0,"Scoped observation entered an excluded child");
            }
            Check.Require(scoped.SequenceEqual([new LocalSeen("excluded",LocalStat.Read(sub.FullName))]),
                "Scoped observation must record the exclusion root itself and no descendant");
            List<LocalSeen> seen=[]; List<string> blocked=[];
            await foreach (var batch in LocalWalk.WalkAsync(root.FullName,pair.Roots!,default))
            { seen.AddRange(batch.Seen); blocked.AddRange(batch.Blocking.Select(row=>row.Key)); }
            // The junction is reported as an item that is never read through (unknown size), the same as scoped observation reports it.
            Check.Require(seen.Select(row=>row.Path).SequenceEqual(["excluded","excluded/junction"]) && seen[1].Facts is { Size: -1 } && blocked.SequenceEqual(["excluded/denied"]),
                "Physical walk must report the unread name, never cross or block on a junction");
        }
        finally { TestDoubles.AclFixture.Restore(leaf,acl); }
    }
    private static async Task OwnedWalk()
    {
        var dir = Directory.CreateTempSubdirectory(); var id = Guid.NewGuid().ToString("N");
        try
        {
            var pair = Pair(dir.FullName) with { Id = id }; CloudFiles.Register(pair);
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
                    await foreach(var batch in LocalWalk.WalkAsync(dir.FullName,pair.Roots!,default))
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
