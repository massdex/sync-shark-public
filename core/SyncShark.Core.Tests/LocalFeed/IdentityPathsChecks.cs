using System.Runtime.InteropServices;
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;
internal static class IdentityPathsChecks
{
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    private static extern bool CreateHardLinkW(string name,string original,IntPtr security);
    internal static void Link(string alias,string file)
    {
        if(!CreateHardLinkW(alias,file,IntPtr.Zero)) throw new System.ComponentModel.Win32Exception();
    }
    public static Task Run()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var file=Path.Combine(dir.FullName,"source"); var alias=Path.Combine(dir.FullName,"alias"); File.WriteAllText(file,"fixture");
            Link(alias,file);
            var facts=LocalStat.Read(file)!; var root=DriveIdentity.Read(dir.FullName).Identity;
            var name=IdentityPaths.PathById(dir.FullName,root,unchecked((ulong)facts.FileId),default);
            Check.Require(name!=null && (PathNames.Same(name,file) || PathNames.Same(name,alias)),"Hard-link identity did not resolve to a current name");
            File.AppendAllText(alias,"more"); Check.Require(LocalStat.Read(file)==LocalStat.Read(alias),"Link facts were not read by handle");
        }
        finally { dir.Delete(true); }
        return Task.CompletedTask;
    }
}
