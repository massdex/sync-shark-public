using L = SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;

/// <summary>Checks the DriveIdentity adapter against observed outcomes.</summary>
public static class DriveIdentityChecks
{
    /// <summary>Runs the checks.</summary>
    public static Task Run()
    {
        try { L.DriveIdentity.Read(@"\\example.invalid\share\folder"); throw new InvalidDataException("UNC root accepted"); }
        catch(ItemFailedException e) when(LocalErrors.RootReadCause(e)==TextKey.RootLocalNetworkUnsupported) { }
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var first=dir.CreateSubdirectory("first").FullName;
            var second=dir.CreateSubdirectory("second").FullName;
            var (id,type)=L.DriveIdentity.Read(first);
            var moved=Path.Combine(dir.FullName,"moved"); Directory.Move(first,moved);
            Check.Require(L.DriveIdentity.Read(moved).Identity==id && L.DriveIdentity.Read(second).Identity!=id,"Identity did not track the selected directory");
            File.WriteAllText(first, "not a directory");
            using var pc = new Convergence.PcUser();
            Directory.CreateDirectory(pc.At("target")); pc.Junction("", "link", "target"); var link = pc.At("link");
            foreach (var (path, reason) in new[] { (first, TextKey.FailRootChanged), (link, TextKey.FailRootChanged), (second, TextKey.FailRootChanged),
                (Path.Combine(moved, "absent"), TextKey.LocalRootMissing), (Path.Combine(second, "missing", "child"), TextKey.LocalRootMissing) })
            {
                try { L.IdentityPaths.NamesById(path, id, id.FileId, false, default); throw new InvalidDataException("Wrong root admitted"); }
                catch (ChangedUnderneathException error)
                {
                    Check.Require(error.Path == path && LocalErrors.RootStop(error) == reason,
                        $"Unexpected configured-root classification for {path}: {error}");
                }
            }
            Check.Require(type==new DriveInfo(Path.GetPathRoot(first)!).DriveType,"Drive type came from another drive");
        }
        finally { dir.Delete(true); }
        return Task.CompletedTask;
    }
}
