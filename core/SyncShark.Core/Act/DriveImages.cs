#if WINDOWS
using System.Security.AccessControl;
using System.Security.Principal;
using SyncShark.Core.LocalFeed;
namespace SyncShark.Core.Act;

/// <summary>Owns the private staging root, including when no volume is mounted.</summary>
public static partial class DriveImages
{
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),ResourceNames.ProductFolder,"Drive images");
    private static SecurityIdentifier CurrentUser() {
        using var identity=WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException();
    }
    internal static readonly SecurityIdentifier User = CurrentUser();
    internal static DirectorySecurity PrivateAccess() {
        var sid=User;
        var acl=new DirectorySecurity(); acl.SetAccessRuleProtection(true,false); acl.SetOwner(sid);
        acl.AddAccessRule(new(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        return acl;
    }
    private static DirectoryInfo EnsureRoot() {
        var acl=PrivateAccess();
        var dir=new DirectoryInfo(Root);
        Directory.CreateDirectory(dir.Parent!.FullName);
        using var parent=new SelectedFiles.DirectoryChain(dir.Parent.FullName);
        dir.Create(acl);
        using var pinned=new SelectedFiles.DirectoryChain(dir.FullName);
        if (dir.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access) != acl.GetSecurityDescriptorSddlForm(AccessControlSections.Access))
            dir.SetAccessControl(acl); // The old parent may have an inherited DACL.
        return dir;
    }
    /// <summary>Creates an isolated working directory for one drive session.</summary>
    public static string NewRun()=>EnsureRoot().CreateSubdirectory(ResourceNames.NewId()).FullName;
    public const string Body = "body";
    /// <summary>Allocates a new file image within the session directory.</summary>
    public static string NewBody(string run) {
        using var held=new SelectedFiles.DirectoryChain(run);
        return Directory.CreateDirectory(Path.Combine(run,ResourceNames.NewId(),Body)).FullName;
    }
}
#endif
