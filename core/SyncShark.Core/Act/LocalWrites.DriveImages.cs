#if WINDOWS
using System.Security.AccessControl;
using System.Security.Principal;

namespace SyncShark.Core.Act;

// Only this per-open image area survives an unsuccessful save. It is not a pair, cache or retry queue.
public sealed partial class LocalWrites : IDriveImages
{
    private static readonly string ImageRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ResourceNames.ProductFolder, "Drive images");
    string IDriveImages.NewDirectory(IEnumerable<string> pairRoots)
    {
        if (pairRoots.Any(pair => PathNames.Same(pair,ImageRoot) || PathNames.RelativeUnderLocalRoot(pair,ImageRoot) != null))
            throw new IOException(Text.Get(TextKey.DriveImagesInsidePair));
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User ?? throw new UnauthorizedAccessException();
        var acl = new DirectorySecurity(); acl.SetAccessRuleProtection(true,false); acl.SetOwner(sid);
        acl.AddAccessRule(new(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        var dir = new DirectoryInfo(Path.Combine(ImageRoot,Guid.NewGuid().ToString("N")));
        dir.Create(acl); return dir.FullName;
    }
    string IDriveImages.CreateEmpty(string directory) {
        var file=Path.Combine(directory,"image");
        using var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
        return file;
    }
    FileStream IDriveImages.OpenWrite(string path)=>File.Open(path,FileMode.Open,FileAccess.Write,FileShare.Read);
    void IDriveImages.SetWriteTime(string path,DateTime utc)=>File.SetLastWriteTimeUtc(path,utc);
    void IDriveImages.Release(string? image,string? directory) {
        if(image!=null) File.Delete(image);
        if(directory!=null) Directory.Delete(directory);
    }
}
#endif
