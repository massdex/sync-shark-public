using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
namespace SyncShark.DriveMount.Tests;

internal sealed class InstallerStageChecks(Uri download,Func<HttpResponseMessage> reply) : HttpMessageHandler
{
    private int requests;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct) {
        Check.Require(request.Method==HttpMethod.Get && request.RequestUri==download,"Unexpected installer request");
        requests++;
        return Task.FromResult(reply());
    }

    internal static async Task Run(string? fixture) {
        using var resource=typeof(WinFspInstaller).Assembly.GetManifestResourceStream(typeof(WinFspInstaller),"winfsp-release.json")!;
        using var release=JsonDocument.Parse(resource);
        var uri=new Uri(release.RootElement.GetProperty("download").GetString()!);
        var size=release.RootElement.GetProperty("bytes").GetInt32();
        var root=Directory.CreateTempSubdirectory();
        try {
            using var user=WindowsIdentity.GetCurrent();
            var ownerOnly=new DirectorySecurity(); ownerOnly.SetAccessRuleProtection(true,false);
            ownerOnly.AddAccessRule(new(user.User!,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            root.SetAccessControl(ownerOnly);
            var neighbor=Path.Combine(root.FullName,"neighbor.msi");
            File.WriteAllText(neighbor,"untouched");
            await Refusals(root,uri,size,neighbor);
            if(fixture!=null) await Signed(root,user.User!,uri,fixture);
            else {
                // Keep the original driver-free assertions until the signed checks have passed on both runners.
                var run=root.CreateSubdirectory("run");
                WinFspInstaller.GrantInstallerRead(run);
                var msi=new FileInfo(Path.Combine(run.FullName,"package.msi")); using(msi.Create()) { }
                CheckHandoff(root,user.User!,run,msi,WinFspInstaller.InstallerCommand(msi.FullName));
            }
            Check.Require(File.ReadAllText(neighbor)=="untouched","Installer changed a neighboring file");
        } finally {root.Delete(true);}
    }

    private static async Task Refusals(DirectoryInfo root,Uri uri,int size,string neighbor) {
        var stage=Text.Get(TextKey.DriveRuntimeRequired).TrimEnd('.');
        var cause=Text.Get(TextKey.FailureCode,(TextArg.Name,stage),(TextArg.Count,$"0x{new InvalidDataException().HResult:X8}"));
        var errors=await Attempt(root,uri,()=>throw new InvalidOperationException(),false,null,invalidStage:neighbor);
        Check.Require(errors.Length==2 && errors[0]==cause && errors[1].StartsWith(Text.Get(TextKey.WinFspCleanup),StringComparison.Ordinal) &&
            errors.All(line=>!line.Contains(Path.GetFileName(neighbor))),"Expected the staging cause before the redacted cleanup failure");
        foreach(var status in new HttpStatusCode?[]{HttpStatusCode.ServiceUnavailable,null}) {
            var error=status.HasValue?HttpRequestError.HttpProtocolError:HttpRequestError.NameResolutionError;
            await Reject(()=>throw new HttpRequestException(error,neighbor,statusCode:status),HttpError(error,status));
        }
        await Reject(()=>new(HttpStatusCode.ServiceUnavailable){ReasonPhrase=neighbor},HttpError(HttpRequestError.Unknown,HttpStatusCode.ServiceUnavailable));
        await Reject(()=>new(){Content=new ByteArrayContent([])},Text.Get(TextKey.WinFspSize));
        await Reject(()=>new(){Content=new ByteArrayContent([]){Headers={ContentLength=size}}},Text.Get(TextKey.WinFspSignature));
        await Reject(()=>new(){Content=new ByteArrayContent(new byte[size])},Text.Get(TextKey.WinFspSignature));
        using var stop=new CancellationTokenSource();
        await Reject(()=>{stop.Cancel();return new(){Content=new ByteArrayContent(new byte[size])};},
            Text.Get(TextKey.FailureCode,(TextArg.Name,stage),(TextArg.Count,$"0x{new OperationCanceledException().HResult:X8}")),stop.Token);

        string HttpError(HttpRequestError error,HttpStatusCode? status)=>Text.Get(TextKey.FailureHttp,(TextArg.Name,stage),
            (TextArg.Reason,error.ToString()),(TextArg.Status,((int?)status)?.ToString(System.Globalization.CultureInfo.InvariantCulture)??string.Empty)).TrimEnd();
        async Task Reject(Func<HttpResponseMessage> response,string expected,CancellationToken ct=default) {
            var lines=await Attempt(root,uri,response,false,null,ct);
            Check.Require(lines.SequenceEqual(new[]{expected}),"Incorrect or unredacted installer diagnostic: "+expected);
        }
    }

    private static async Task Signed(DirectoryInfo root,SecurityIdentifier owner,Uri uri,string fixture) {
        var run=new DirectoryInfo(Path.Combine(root.FullName,"run"));
        var msi=new FileInfo(Path.Combine(run.FullName,Path.GetFileName(uri.LocalPath)));
        var startFailure=new Win32Exception(1223,fixture); // ERROR_CANCELLED from the elevation prompt.
        foreach(var exit in new int?[]{0,null,1641,3010,1603}) {
            var expected=exit switch {
                null=>Text.Get(TextKey.WinFspStart),
                1641 or 3010=>Text.Get(TextKey.WinFspRestart),
                1603=>Text.Get(TextKey.WinFspExit,(TextArg.Value,"1603")),
                _=>null
            };
            await Verify(()=>exit,expected);
        }
        await Verify(()=>throw startFailure,Text.Get(TextKey.FailureNativeCode,
            (TextArg.Name,Text.Get(TextKey.DriveRuntimeRequired).TrimEnd('.')),(TextArg.Count,"1223")));

        async Task Verify(Func<int?> finish,string? expected) {
            var lines=await Attempt(root,uri,()=>new(){Content=new StreamContent(File.OpenRead(fixture))},expected==null,async command=>{
                await Task.Yield();
                CheckHandoff(root,owner,run,msi,command);
                var stagedBytes=await File.ReadAllBytesAsync(msi.FullName);
                var fixtureBytes=await File.ReadAllBytesAsync(fixture);
                Check.Require(stagedBytes.SequenceEqual(fixtureBytes),"Staged package differs from signed fixture");
                Held(()=>File.Move(msi.FullName,msi.FullName+".moved"));
                Held(()=>Directory.Move(run.FullName,run.FullName+".moved"));
                return finish();
            });
            Check.Require(expected==null ? lines.Length==0 : lines.SequenceEqual(new[]{expected}),"Unexpected installer exit diagnostic");
        }
    }

    private static void Held(Action move) {
        try { move(); }
        catch(IOException e) when(e.HResult==unchecked((int)0x80070020)) { return; } // ERROR_SHARING_VIOLATION
        throw new InvalidDataException("Installer released its verified path before exit");
    }

    private static async Task<string[]> Attempt(DirectoryInfo root,Uri uri,Func<HttpResponseMessage> reply,bool success,
        Func<ProcessStartInfo,Task<int?>>? handoff,CancellationToken ct=default,string? invalidStage=null) {
        var handler=new InstallerStageChecks(uri,reply);
        using var http=new HttpClient(handler);
        var stderr=Console.Error; using var errors=new StringWriter();
        var starts=0;
        try {
            Console.SetError(errors);
            var result=await WinFspInstaller.Install(()=>invalidStage??root.CreateSubdirectory("run").FullName,http,command=>{
                starts++;
                return handoff?.Invoke(command) ?? throw new InvalidOperationException("Refused package reached handoff");
            },ct);
            Check.Require(result==success,"Unexpected installer result: "+errors);
        } finally {Console.SetError(stderr);}
        Check.Require(handler.requests==(invalidStage==null?1:0) && starts==(handoff==null?0:1),"Unexpected download or installer invocation count");
        Check.Require(!Directory.Exists(Path.Combine(root.FullName,"run")),"Installer did not clean up its staging directory");
        return errors.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
    }

    private static void CheckHandoff(DirectoryInfo root,SecurityIdentifier owner,DirectoryInfo run,FileInfo msi,ProcessStartInfo command) {
        Check.Require(command.WorkingDirectory==Environment.SystemDirectory && command.UseShellExecute && command.Verb=="runas" && command.FileName==Path.Combine(Environment.SystemDirectory,"msiexec.exe") &&
            command.ArgumentList.SequenceEqual(new[]{"/i",msi.FullName,"/qn","/norestart"}),"Installer must elevate without showing a wizard or restarting Windows");
        var rootAcl=root.GetAccessControl();
        var ownerRule=rootAcl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Single();
        Check.Require(rootAcl.AreAccessRulesProtected && ownerRule.IdentityReference.Equals(owner) && ownerRule.AccessControlType==AccessControlType.Allow && ownerRule.FileSystemRights==FileSystemRights.FullControl,"Installer changed the owner-only root");
        foreach(var acl in new FileSystemSecurity[]{run.GetAccessControl(),msi.GetAccessControl()}) {
            var rule=acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Single(r=>((SecurityIdentifier)r.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid));
            Check.Require(rule.AccessControlType==AccessControlType.Allow && (rule.PropagationFlags & PropagationFlags.InheritOnly)==0 && rule.FileSystemRights==(FileSystemRights.Read|FileSystemRights.Synchronize),"Installer needs read-only access to the run and MSI");
        }
    }
}
