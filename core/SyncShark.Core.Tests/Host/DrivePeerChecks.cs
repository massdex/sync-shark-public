using System.Diagnostics;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Tests.Dropbox;
using SyncShark.Dropbox;
using SyncShark.Host;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

internal static class DrivePeerChecks
{
    private static async Task CheckRuntimeSetup(Server host) {
        bool installed=false, fail=true;
        var verbs=new List<string>();
        var proceed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<int> Run(string verb) {
            verbs.Add(verb);
            if(verb==InstallerNames.DriveProbe) return installed ? 0 : 1;
            Check.Require(verb==InstallerNames.DriveInstall,"Unexpected setup verb");
            if(fail) return 1;
            await proceed.Task; installed=true; return 0;
        }
        try {await host.Drives.EnsureDriveSupport(Run,default); throw new InvalidDataException("Failed setup enabled a drive");}
        catch(IOException e) when(e.Message==Text.Get(TextKey.DriveRuntimeRequired)) { }
        fail=false; var first=host.Drives.EnsureDriveSupport(Run,default);
        var second=host.Drives.EnsureDriveSupport(Run,default); proceed.SetResult(); await Task.WhenAll(first,second);
        Check.Require(verbs.SequenceEqual(new[]{InstallerNames.DriveProbe,InstallerNames.DriveInstall,InstallerNames.DriveProbe,InstallerNames.DriveInstall,InstallerNames.DriveProbe}),"Concurrent enables did not share installation");
    }
    // The occupied-letter check must run before drive setup, so an in-use letter never probes or installs; reaching setup would fail with the missing image instead of DriveLetterUsed.
    private static async Task CheckOccupiedLetterBeforeSetup() {
        var run=Directory.CreateTempSubdirectory();
        try {
            var root=run.FullName; var account=Connections.CreateConnectionId("fixture-account");
            using var http=new HttpClient(new DropboxProviderChecks.ReplyWire((_,_)=>throw new InvalidOperationException("Occupied drive letter reached the provider")));
            var commands=new Commands(root,DropboxProviderChecks.BoundApi(http,TimeProvider.System),new CredentialStoreChecks.Vault().Store());
            commands.Connections.SetConnected(root,ref root,account,true);
            var host=new Server(_=>throw new InvalidOperationException()); host.Drives.AttachDrives(new HostApi(host,commands));
            var letter=DriveInfo.GetDrives().Select(d=>char.ToUpperInvariant(d.Name[0])).First();
            var result=await host.Drives.ConfigureDrive(account,new DrivePreference(letter,"Test"),true,default);
            Check.Require(result.Status==ApiResult.Failed && result.Reason==Text.Get(TextKey.DriveLetterUsed),"Occupied letter did not fail before drive setup: "+result.Reason);
            Check.Require(host.Drives.DriveSlot(account).Child==null,"Occupied letter claimed a child");
        } finally {run.Delete(true);}
    }
    public static async Task Run()
    {
        var host = new Server(_ => throw new InvalidOperationException());
        await CheckRuntimeSetup(host);
        await CheckOccupiedLetterBeforeSetup();
        var api = new HostApi(host,new Commands());
        using var current = Process.GetCurrentProcess();
        using var lifetime = new MemoryStream();
        using var other = new MemoryStream();
        var child = new HostDrives.Child("account",new('X',"Test"),AppContext.BaseDirectory);
        var slot = host.Drives.DriveSlot(child.Account);
        var expected = new DriveAdmission(api.instance,ApiWire.Version,current.Id,child.Account,child.Letter,child.Directory);
        await HostServer.DispatchPeer(other,api,current,false,default); // No matching child: refuse before reading even one byte.
        slot.Child = child;
        var matching = host.Drives.MatchDrive(current);
        Check.Require(!matching.IsCompleted,"Peer match did not await registration");
        child.Process = current; child.Registered.SetResult();
        Check.Require(await matching == child,"Registered process did not match its slot");
        using var foreign = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d /q") {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, CreateNoWindow=true })!;
        try { Check.Require(await host.Drives.MatchDrive(foreign) == null,"Unrelated live process matched the occupied slot"); }
        finally { foreign.StandardInput.Close(); await foreign.WaitForExitAsync(); }

        byte[] Frame(string method,object input,string? instance=null) => ApiWire.Frame(PipeFrame.Call,new ApiCall(ApiWire.Version,method,JsonSerializer.SerializeToElement(input,ApiWire.Json),instance ?? api.instance));
        var peer = new HostApi.DrivePeer(api,child,lifetime);
        Task<ApiResult> Call(string method,object input) => peer.Call(Frame(method,input),default,_=>Task.CompletedTask);
        static async Task Denied(Func<Task> call,string reason) {
            try { await call(); } catch(UnauthorizedAccessException) { return; }
            throw new InvalidDataException(reason);
        }
        await PipeFrame.WriteAsync(other,Frame("drive.list",new Empty()),default); other.Position=0;
        await Denied(()=>HostServer.DispatchPeer(other,api,current,false,default),"Matched child bypassed scoped dispatch or skipped host.get");
        child.Draining=true;
        await Denied(()=>Call("host.get",new Empty()),"Draining child opened its first lifetime");
        Check.Require(child.Lifetime==null,"Refused admission retained a pipe");
        child.Draining=false;
        Check.Require((await Call("host.get",new Empty())).Value as DriveAdmission == expected && child.Lifetime==lifetime,"Incorrect drive assignment or lifetime");
        Check.Require(host.Drives.ChildList(child,other).IsOk() && !child.Mounted && !child.Ready.Task.IsCompleted,"A work pipe declared the mount ready");
        child.Draining=true;
        Check.Require(host.Drives.Admit(child,other,api.instance)==expected && child.Lifetime==lifetime,"Drain rejected an existing lifetime's work pipe or replaced the lifetime");
        Check.Require(!host.Drives.ChildList(child,lifetime).IsOk() && !child.Ready.Task.IsCompleted,"A draining lifetime announced readiness");
        child.Draining=false;
        Check.Require((await Call("drive.list",new Empty())).IsOk() && child.Mounted && child.Ready.Task.IsCompletedSuccessfully,"Lifetime did not announce readiness");
        Check.Require(!(await Call("drive.list",new Empty())).IsOk(),"Lifetime announced readiness twice");
        await Denied(()=>Call("drive.set",new DriveSet("other",null)),"Lifetime accepted a work command");
        var work=new HostApi.DrivePeer(api,child,other);
        Task<ApiResult> Work(string method,string instance) => work.Call(Frame(method,new Empty(),instance),default,_=>Task.CompletedTask);
        Check.Require((await Work("host.get",api.instance)).IsOk() && (await Work("drive.list",api.instance)).IsOk(),"Live work pipe not admitted");
        await Denied(()=>Work("drive.list","other-instance"),"Admitted work pipe accepted a foreign instance");
        Task<ApiResult> Scoped(string method,object input) => work.Call(Frame(method,input),default,_=>Task.CompletedTask);
        Check.Require((await Scoped("item.stat",new ItemStat(child.Account,Path:"doc"))).Status==ApiResult.NotReady,"Assigned stat did not reach the starting host");
        Check.Require((await Scoped("item.delete",new ItemDelete(child.Account,[new("folder","id:folder")]))).Status==ApiResult.NotReady,"Folder delete without a revision did not reach host");
        Check.Require((await Scoped("folder.changes",new FolderChanges(child.Account,"cursor"))).Status==ApiResult.NotReady,"Assigned change watch did not reach host");
        foreach(var (method,input) in new (string,object)[]{("item.stat",new ItemStat("other",Path:"doc")),("account.list",new AccountList()),("folder.children",new FolderChildren("pair","local","")),("folder.changes",new FolderChanges("other","cursor")),("notice.failedSaves",new Empty()),("item.restore",new ItemRestore(child.Account,[new("doc","rev")])),("host.stop",new Empty()),("unknown",new Empty()),("ITEM.STAT",new ItemStat(child.Account,Path:"doc"))})
            await Denied(()=>Scoped(method,input),"Foreign or user-only command reached dispatch");
        slot.Child=null;
        await Denied(()=>Work("drive.list",api.instance),"Removed child reached the work handler");
        Check.Require(host.Drives.Admit(child,other,api.instance)==null && !host.Drives.ChildList(child,other).IsOk(),"Removed child retained admission or readiness");
    }
}
