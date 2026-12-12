using System.Security.AccessControl;
using System.Security.Principal;
namespace SyncShark.DriveMount.Tests;

internal static class InstallerStageChecks
{
    internal static void Run() {
        var root=Directory.CreateTempSubdirectory();
        try {
            using var user=WindowsIdentity.GetCurrent();
            var ownerOnly=new DirectorySecurity(); ownerOnly.SetAccessRuleProtection(true,false);
            ownerOnly.AddAccessRule(new(user.User!,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            root.SetAccessControl(ownerOnly);
            var run=root.CreateSubdirectory("run");
            WinFspInstaller.GrantInstallerRead(run);
            var msi=new FileInfo(Path.Combine(run.FullName,"package.msi")); using(msi.Create()) { }
            var command=WinFspInstaller.InstallerCommand(msi.FullName);
            Check.Require(command.UseShellExecute && command.Verb=="runas" && command.FileName==Path.Combine(Environment.SystemDirectory,"msiexec.exe") &&
                command.ArgumentList.SequenceEqual(new[]{"/i",msi.FullName,"/qn","/norestart"}),"Installer must elevate without showing a wizard or restarting Windows");
            var rootAcl=root.GetAccessControl();
            var ownerRule=rootAcl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Single();
            Check.Require(rootAcl.AreAccessRulesProtected && ownerRule.IdentityReference.Equals(user.User) && ownerRule.AccessControlType==AccessControlType.Allow && ownerRule.FileSystemRights==FileSystemRights.FullControl,"Installer changed the owner-only root");
            foreach(var acl in new FileSystemSecurity[]{run.GetAccessControl(),msi.GetAccessControl()}) {
                var rule=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Single(r=>((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid));
                Check.Require(rule.AccessControlType==AccessControlType.Allow && (rule.PropagationFlags & PropagationFlags.InheritOnly)==0 && rule.FileSystemRights==(FileSystemRights.Read|FileSystemRights.Synchronize),"Installer needs read-only access to the run and MSI");
            }
        } finally {root.Delete(true);}
    }
}
