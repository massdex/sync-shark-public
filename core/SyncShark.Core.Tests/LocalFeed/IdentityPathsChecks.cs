using System.Runtime.InteropServices;
using SyncShark.Core.LocalFeed;
using SyncShark.Core.Tests.Convergence;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class IdentityPathsChecks
{
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string original,IntPtr security);
    internal static void Link(string alias,string file)
    {
        if(!CreateHardLinkW(alias,file,IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
    }
    public static Task Run() => Check.All(
        new(nameof(HardLinks),HardLinks), new(nameof(OrdinaryRoot),OrdinaryRoot), new(nameof(OneNameBehindLink),OneNameBehindLink), new(nameof(AllNamesBehindLink),AllNamesBehindLink));
    private static Task HardLinks()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var file=Path.Combine(dir.FullName,"source"); var alias=Path.Combine(dir.FullName,"alias"); File.WriteAllText(file,"fixture");
            Link(alias,file);
            var facts=LocalStat.Read(file)!; var root=DriveIdentity.Read(dir.FullName).Identity;
            var id=unchecked((ulong)facts.FileId);
            var names=IdentityPaths.NamesById(dir.FullName,root,id,true,default);
            Check.Require(names.Count==2 && names.Any(n=>PathNames.Same(n,file)) && names.Any(n=>PathNames.Same(n,alias)),"Missing hard-link name");
            Check.Require(IdentityPaths.NamesById(dir.FullName,root,id,false,default).Count==1,"Ordinary records enumerated aliases");
            File.AppendAllText(alias,"more"); Check.Require(LocalStat.Read(file)==LocalStat.Read(alias),"Link facts were not read by handle");
        }
        finally { dir.Delete(true); }
        return Task.CompletedTask;
    }
    // One file with a final dot in its name inside the folder, and one more name of it outside.
    private static (string Inside,string Outside,ulong Id) Linked(PcUser pc,string folder)
    {
        var inside=Path.Combine(Directory.CreateDirectory(pc.At(folder+"/Sub")).FullName,"Name."); var outside=pc.At("outside");
        File.WriteAllText(@"\\?\"+inside,"fixture"); Link(outside,@"\\?\"+inside);
        return (inside,outside,unchecked((ulong)LocalStat.Read(outside)!.FileId));
    }
    private static void RequireNames(string root,ulong id,bool all,params string[] expected)
    {
        var names=IdentityPaths.NamesById(root,DriveIdentity.Read(root).Identity,id,all,default).Order(StringComparer.Ordinal).ToArray();
        Check.Require(names.SequenceEqual(expected.Order(StringComparer.Ordinal)),$"Under {root} the names are {string.Join(", ",names)}, not {string.Join(", ",expected)}");
    }
    // Every name comes back letter for letter as Windows has it, however the root is written.
    private static Task OrdinaryRoot()
    {
        using var pc=new PcUser(); var (inside,outside,id)=Linked(pc,"Pair"); var pair=pc.At("Pair");
        foreach(var root in new[]{pair,pair.ToUpperInvariant(),pair+Path.DirectorySeparatorChar,Path.GetPathRoot(pair)!}) RequireNames(root,id,true,inside,outside);
        var folder=unchecked((ulong)LocalStat.Read(pc.At("Pair/Sub"))!.FileId);
        RequireNames(Path.GetPathRoot(pair)!,folder,false,pc.At("Pair/Sub"));
        return Task.CompletedTask;
    }
    private static (string Root,string Outside,ulong Id) BehindLink(PcUser pc)
    {
        var (_,outside,id)=Linked(pc,"real/Pair"); pc.Junction("","alias","real");
        return (Path.Combine(pc.Root,"alias","Pair"),outside,id);
    }
    private static Task OneNameBehindLink()
    {
        using var pc=new PcUser(); var (root,_,_)=BehindLink(pc); var alone=Path.Combine(root,"Sub","alone "); File.WriteAllText(@"\\?\"+alone,"fixture");
        RequireNames(root,unchecked((ulong)LocalStat.Read(@"\\?\"+alone)!.FileId),false,alone);
        RequireNames(root,unchecked((ulong)LocalStat.Read(Path.Combine(root,"Sub"))!.FileId),false,Path.Combine(root,"Sub"));
        return Task.CompletedTask;
    }
    // The name outside the root stays as Windows gives it.
    private static Task AllNamesBehindLink()
    {
        using var pc=new PcUser(); var (root,outside,id)=BehindLink(pc);
        RequireNames(root,id,true,Path.Combine(root,"Sub","Name."),outside);
        return Task.CompletedTask;
    }
}
