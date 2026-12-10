#if WINDOWS
using System.Security.AccessControl;
using System.Security.Principal;

namespace SyncShark.Core.Act;

// Only this per-open image area survives an unsuccessful save. It is not a pair, cache or retry queue.
public sealed class DriveImages(Func<IEnumerable<string>> pairRoots)
{
    private readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ResourceNames.ProductFolder, "Drive images");
    public string NewDirectory()
    {
        if (pairRoots().Any(pair => PathNames.Same(pair,root) || PathNames.RelativeUnderLocalRoot(pair,root) != null))
            throw new IOException("Drive image storage is inside a sync folder.");
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User ?? throw new UnauthorizedAccessException();
        var acl = new DirectorySecurity(); acl.SetAccessRuleProtection(true,false); acl.SetOwner(sid);
        acl.AddAccessRule(new(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        var dir = new DirectoryInfo(Path.Combine(root,Guid.NewGuid().ToString("N")));
        dir.Create(acl); return dir.FullName;
    }
}
#endif
