using L = SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Tests.LocalFeed;

/// <summary>Checks the DriveIdentity adapter against observed outcomes.</summary>
public static class DriveIdentityChecks
{
    public static Task Run()
    {
        try { L.DriveIdentity.Read(@"\\example.invalid\share\folder"); throw new InvalidDataException("UNC root accepted"); }
        catch(ItemFailedException e) when(LocalErrors.RootReadCause(e)==TextKey.RootLocalNetworkUnsupported) { }
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var first=dir.CreateSubdirectory("first").FullName;
            var second=dir.CreateSubdirectory("second").FullName;
            var child=Directory.CreateDirectory(Path.Combine(first,"child")).FullName;
            foreach(var overlap in new[]{first,child,dir.FullName}) {
                try { SyncShark.Core.Act.DriveImages.ValidatePair(overlap,first); throw new InvalidOperationException("Overlapping pair admitted"); }
                catch(ItemFailedException e) when(e.Cause==TextKey.DriveImagesInsidePair) { }
            }
            SyncShark.Core.Act.DriveImages.ValidatePair(second,first);
            var (id,type)=L.DriveIdentity.Read(first);
            var moved=Path.Combine(dir.FullName,"moved"); Directory.Move(first,moved);
            Check.Require(L.DriveIdentity.Read(moved).Identity==id && L.DriveIdentity.Read(second).Identity!=id,"Identity did not track the selected directory");
            File.WriteAllText(first, "not a directory");
            foreach (var (path, reason) in new (string, TextKey?)[] { (first, null), (second, TextKey.FailRootChanged),
                (Path.Combine(moved, "absent"), TextKey.LocalRootMissing), (Path.Combine(second, "missing", "child"), TextKey.LocalRootMissing) })
            {
                try { L.IdentityPaths.NamesById(path, id, id.FileId, false, default); throw new InvalidDataException("Wrong root admitted"); }
                catch (ChangedUnderneathException error)
                {
                    Check.Require(error.Path == path && LocalErrors.RootStop(error) == reason && (reason != null || error.InnerException is IOException),
                        $"Unexpected configured-root classification for {path}: {error}");
                }
            }
            Check.Require(type==new DriveInfo(Path.GetPathRoot(first)!).DriveType,"Drive type came from another drive");
        }
        finally { dir.Delete(true); }
        return Task.CompletedTask;
    }
}
