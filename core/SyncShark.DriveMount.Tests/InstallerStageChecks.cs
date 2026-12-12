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
            // An ordinary file cannot be a staging directory or be removed as one.
            var stderr=Console.Error; using var errors=new StringWriter();
            try {
                Console.SetError(errors);
                Check.Require(!WinFspInstaller.Install(()=>msi.FullName,default).GetAwaiter().GetResult(),"Invalid stage reported success");
                foreach(var status in new System.Net.HttpStatusCode?[]{System.Net.HttpStatusCode.ServiceUnavailable,null}) {
                    var error=status.HasValue?HttpRequestError.HttpProtocolError:HttpRequestError.NameResolutionError;
                    Check.Require(!WinFspInstaller.Install(()=>throw new HttpRequestException(error,msi.FullName,statusCode:status),default).GetAwaiter().GetResult(),"HTTP failure reported success");
                }
            } finally {Console.SetError(stderr);}
            var lines=errors.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
            var stage=Text.Get(TextKey.DriveRuntimeRequired).TrimEnd('.');
            Check.Require(lines.Length==4 && lines.All(line=>!line.Contains(msi.Name)) &&
                lines[0]==Text.Get(TextKey.FailureCode,(TextArg.Name,stage),(TextArg.Count,$"0x{new InvalidDataException().HResult:X8}")) &&
                lines[1].StartsWith(Text.Get(TextKey.WinFspCleanup),StringComparison.Ordinal),"Expected the staging cause first and a labeled cleanup failure without a private path");
            Check.Require(lines[2]==Text.Get(TextKey.FailureHttp,(TextArg.Name,stage),(TextArg.Reason,nameof(HttpRequestError.HttpProtocolError)),(TextArg.Status,"503")) &&
                lines[3]==Text.Get(TextKey.FailureHttp,(TextArg.Name,stage),(TextArg.Reason,nameof(HttpRequestError.NameResolutionError)),(TextArg.Status,string.Empty)).TrimEnd(),
                "Expected catalog HTTP diagnostics with transport reason and optional status");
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
