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
        async Task<int> Run(string verb,CancellationToken ct) {
            verbs.Add(verb);
            if(verb==InstallerNames.DriveProbe) return installed ? 0 : 1;
            Check.Require(verb==InstallerNames.DriveInstall,"Unexpected setup verb");
            if(fail) return 1;
            await proceed.Task; installed=true; return 0;
        }
        try {await host.Drives.EnsureDriveSupport(Run,default); throw new InvalidDataException("Failed setup enabled a drive");}
        catch(IOException e) when(e.Message==Text.Get(TextKey.DriveRuntimeRequired)) { }
        fail=false; var first=host.Drives.EnsureDriveSupport(Run,default);
        var second=host.Drives.EnsureDriveSupport(Run,default); proceed.SetResult(); await HostWaits.Comes("both enables ended",Task.WhenAll(first,second));
        Check.Require(verbs.SequenceEqual(new[]{InstallerNames.DriveProbe,InstallerNames.DriveInstall,InstallerNames.DriveProbe,InstallerNames.DriveInstall,InstallerNames.DriveProbe}),"Concurrent enables did not share installation");
        // A stopping host abandons a stalled set-up and leaves the shared set-up gate free.
        using var stop=new CancellationTokenSource();
        var stalled=new TaskCompletionSource<int>();
        var waiting=host.Drives.EnsureDriveSupport((verb,ct)=>verb==InstallerNames.DriveProbe ? Task.FromResult(1) : stalled.Task.WaitAsync(ct),stop.Token);
        stop.Cancel();
        try {
            await HostWaits.Comes("the stalled set-up was given up",waiting);
            throw new InvalidDataException("A cancelled set-up enabled a drive");
        } catch(OperationCanceledException) { }
        await HostWaits.Comes("the next set-up got the shared gate",host.Drives.EnsureDriveSupport((_,_)=>Task.FromResult(0),default));
    }
    // A host that is not ready, with its drives and one connected account.
    private static (Server Host,Commands Commands,string Account) Connected(string root,HttpClient http) {
        var account=Connections.CreateConnectionId("fixture-account");
        var commands=new Commands(root,DropboxProviderChecks.BoundApi(http,TimeProvider.System),new CredentialStoreChecks.Vault().Store());
        commands.Connections.SetConnected(root,ref root,account,true);
        var host=new Server(_=>throw new InvalidOperationException()) { PublishTopology = _ => { } }; host.Drives.AttachDrives(new HostApi(host,commands));
        return (host,commands,account);
    }
    /// <summary>A Windows shell that lives until its command ends or its input is closed.</summary>
    internal static Process Shell(string command) => Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),command) {
        UseShellExecute=false, RedirectStandardInput=true, RedirectStandardError=true, RedirectStandardOutput=true, CreateNoWindow=true })!;
    private static char FreeLetter() {
        var used=DriveInfo.GetDrives().Select(d=>char.ToUpperInvariant(d.Name[0])).ToHashSet();
        return Enumerable.Range('D','Z'-'D'+1).Select(c=>(char)c).First(c=>!used.Contains(c));
    }
    // The occupied-letter check must run before drive setup, so an in-use letter never probes or installs; reaching setup would fail with the missing image instead of DriveLetterUsed.
    private static async Task CheckOccupiedLetterBeforeSetup() {
        var run=Directory.CreateTempSubdirectory();
        try {
            using var http=new HttpClient(new DropboxProviderChecks.ReplyWire((_,_)=>throw new InvalidOperationException("Occupied drive letter reached the provider")));
            var (host,_,account)=Connected(run.FullName,http);
            var letter=DriveInfo.GetDrives().Select(d=>char.ToUpperInvariant(d.Name[0])).First();
            var result=await host.Drives.ConfigureDrive(account,new DrivePreference(letter,"Test"),true,default);
            Check.Require(result.Status==ApiResult.Failed && result.Reason==Text.Get(TextKey.DriveLetterUsed),"Occupied letter did not fail before drive setup: "+result.Reason);
            Check.Require(host.Drives.DriveSlot(account).Child==null,"Occupied letter claimed a child");
            Check.Require((await host.Drives.ConfigureDrive(account,new DrivePreference(FreeLetter(),"Test"),true,default)).Status==ApiResult.NotReady,"A host that is not ready saved a drive choice");
        } finally {run.Delete(true);}
    }
    // A stop gives up a set-up that can still be given up, and the next set-up waits for one that cannot.
    internal static async Task SetupCancellation() {
        var host=new Server(_=>throw new InvalidOperationException()) { PublishTopology = _ => { } };
        using var stop=new CancellationTokenSource();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<int> Install(string verb,CancellationToken ct) {
            if(verb==InstallerNames.DriveProbe) return 1;
            entered.SetResult();
            await ended.Task;
            ct.ThrowIfCancellationRequested();
            return 0;
        }
        var setup=host.Drives.EnsureDriveSupport(Install,stop.Token);
        await HostWaits.Comes("the installer started",entered.Task,setup);
        stop.Cancel();
        var probed=false;
        var next=host.Drives.EnsureDriveSupport((_,_)=>{ probed=true; return Task.FromResult(0); },default);
        Check.Require(!setup.IsCompleted && !probed,"A second set-up began while the installer still ran");
        ended.SetResult();
        try { await HostWaits.Comes("the cancelled set-up ended",setup); throw new InvalidDataException("A cancelled set-up enabled a drive"); }
        catch(OperationCanceledException) { }
        await HostWaits.Comes("the next set-up ended",next);
        Check.Require(probed,"A cancelled set-up kept the shared gate");
        await StoppedHost();
    }
    // Stopping the host ends a drive command that waits for another set-up. Not proven: that the stop also reaches an installer this command
    // has started. Only the signed helper runs there, and no test has it; the checks around this one hand their own token to the parts.
    private static async Task StoppedHost() {
        await using var f=new HostContractChecks.Fixture(); await f.Start();
        var root=f.Folder.FullName; var commands=new Commands(root,f.Commands.Api,f.Commands.Credentials);
        var account=Connections.CreateConnectionId("fixture-stopped-setup"); commands.Connections.SetConnected(root,ref root,account,true);
        var api=new HostApi(f.Host,commands); f.Host.Drives.AttachDrives(api);
        var held=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var other=f.Host.Drives.EnsureDriveSupport((_,_)=>held.Task,default);
        try {
            var enable=api.Call("drive.set",new DriveSet(account,new(FreeLetter(),"Test")));
            await Check.Within("the drive choice is saved",async ct=>{
                while(f.Host.Drives.DriveState(account).Preference==null && !enable.IsCompleted) { ct.ThrowIfCancellationRequested(); await Task.Yield(); }
            });
            Check.Require(!enable.IsCompleted,"The drive command did not wait for the set-up");
            var stopped=f.Host.StopAsync(default);
            var reply=await enable.WaitAsync(Check.HangLimit);
            Check.Require(reply.Status==ApiResult.NotReady,"A stopped host went on waiting for the set-up of a drive: "+reply.Status+" "+reply.Reason);
            await stopped.WaitAsync(Check.HangLimit);
        } finally {
            held.TrySetResult(0);
            await HostWaits.Comes("the other drive set-up ended", other);
            RemoveExplorerKey(account);
        }
    }
    private const string MountPoints=@"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2";
    private static string MountPoint(string account) => "#"+DrivePreference.NetworkPrefix(account).Replace('\\','#');
    // Enabling a drive names it in Explorer; the accounts of these checks exist only here.
    private static void RemoveExplorerKey(string account) {
        using var names=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(MountPoints,true);
        names?.DeleteSubKey(MountPoint(account),false);
    }
    // The name in Explorer stays while the host only stops, and goes with the drive.
    internal static async Task ExplorerName() {
        await using var f=new HostContractChecks.Fixture(); await f.Start();
        var root=f.Folder.FullName; var commands=new Commands(root,f.Commands.Api,f.Commands.Credentials);
        var account=Connections.CreateConnectionId("fixture-explorer-name"); commands.Connections.SetConnected(root,ref root,account,true);
        f.Host.Drives.AttachDrives(new HostApi(f.Host,commands));
        string? Name() {
            using var key=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(MountPoints+"\\"+MountPoint(account));
            return key?.GetValue("_LabelFromReg") as string;
        }
        try {
            ExplorerIntegration.DriveTitle(account,new('X',"Test"));
            Check.Require((await f.Host.Drives.ConfigureDrive(account,null,false,default)).IsOk() && Name()=="Test","A stopping host took the name of a drive that stays on");
            Check.Require((await f.Host.Drives.ConfigureDrive(account,null,true,default)).IsOk() && Name()==null,"A drive that was switched off kept its name in Explorer");
            Check.Require((await f.Host.Drives.ConfigureDrive(account,null,true,default)).IsOk(),"A drive without a name could not be switched off");
        } finally { RemoveExplorerKey(account); }
    }
    // A cancel closes the helper's input: a helper that still can ends, and one that waits for Windows Installer is left to finish.
    internal static async Task SetupHelper() {
        static async Task Cancelled(Task<int> run) {
            try { await HostWaits.Comes("the cancelled set-up helper was let go",run); } catch(OperationCanceledException) { return; }
            throw new InvalidDataException("A cancelled set-up went on");
        }
        using(var stop=new CancellationTokenSource()) using(var early=Shell("/d /q")) {
            var run=DriveProgram.Finish(early,stop.Token);
            stop.Cancel();
            await Cancelled(run);
            Check.Require(early.HasExited,"A set-up was given up while its helper still ran");
        }
        var name=ResourceNames.NewId();
        using(var stop=new CancellationTokenSource()) using(var installer=new System.IO.Pipes.NamedPipeServerStream(name,System.IO.Pipes.PipeDirection.Out,1,System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous))
        using(var late=Shell(@"/d /c more < \\.\pipe\"+name)) {
            var run=DriveProgram.Finish(late,stop.Token);
            await HostWaits.Comes("the helper opened the installer's pipe",installer.WaitForConnectionAsync(),run);
            stop.Cancel();
            await installer.WriteAsync(new[]{(byte)'x'}).AsTask().WaitAsync(Check.HangLimit);
            Check.Require(!run.IsCompleted,"A cancel let go of a helper that still holds the installer");
            installer.Dispose();
            await Cancelled(run);
            Check.Require(late.ExitCode==0 && (await late.StandardOutput.ReadToEndAsync()).Trim()=="x","A cancel ended the helper before the installer had ended");
        }
        using var failing=Shell("/d /c echo reason 1>&2 & exit 3");
        try { await DriveProgram.Finish(failing,default); throw new InvalidDataException("A failed set-up was accepted"); }
        catch(IOException error) when(error.Message=="reason") { }
    }
    // Windows words its failures for programmers; the user reads our sentence and the log keeps the cause.
    internal static async Task FailureWording() {
        var run=Directory.CreateTempSubdirectory();
        try {
            var root=run.FullName;
            using var http=new HttpClient(new DropboxProviderChecks.ReplyWire((_,_)=>throw new InvalidOperationException()));
            var (host,commands,account)=Connected(root,http);
            var list=Directory.GetFiles(root,"*",SearchOption.AllDirectories).Single();
            ApiResult result; string cause;
            using(var app=LogFiles.OpenApp(root)) {
                using(File.Open(list,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {
                    try { commands.Connections.Read(root); throw new InvalidDataException("The connection list was readable"); }
                    catch(IOException error) { cause=error.GetBaseException().Message; }
                    result=await host.Drives.ConfigureDrive(account,new DrivePreference('X',"Test"),true,default);
                }
            }
            Check.Require(result.Status==ApiResult.Failed && result.Reason==Text.Get(TextKey.RequestFailed) && host.Drives.DriveState(account).Error==result.Reason,"The drive showed technical text: "+result.Reason);
            var records=File.ReadAllLines(Directory.GetFiles(ResourceNames.LogDirectory(root)).Single());
            Check.Require(records.Count(x=>x.Replace(@"\\",@"\").Contains(cause))==1,"The log does not name the cause of a drive failure once");
        } finally {run.Delete(true);}
    }
    private static async Task GoogleDriveRefused() {
        await using var f = new HostContractChecks.Fixture();
        var (api, commands, dropbox) = f.Connected(f.Commands.Api);
        var root = f.Folder.FullName; var google = Connections.CreateGoogleId("fixture-one");
        commands.Connections.SetConnected(root, ref root, google, true);
        var preference = new DrivePreference(char.ToUpperInvariant(root[0]), "Saved");
        await using (var store = await Db.OpenAsync(f.PathToStore, default)) await store.SetDriveAsync(google, preference, default);
        f.Host.Drives.AttachDrives(api);
        using var log = LogFiles.OpenApp(root);
        await f.Start();
        var absent = LogLine.Of("Issue", nameof(HostDrives.RestoreDrives), "", "", ApiResult.Absent);
        Check.Require(RunLogChecks.ProcessLines(root).Any(line => line.EndsWith(absent, StringComparison.Ordinal)),
            "Starting the host did not reject the saved Google drive");
        var list = await api.Call("drive.list", new Empty());
        Check.Require(list.IsOk() && ApiExchange.Optional<DriveStateRow[]>(list) is [{ Account: var account }] && account == dropbox,
            "The drive list did not contain only the Dropbox account");
        var generation = f.Host.Changes.Generation;
        foreach (var request in new[] { new DriveSet(google, preference with { Title = "Change" }), new DriveSet(google) }) {
            var reply = await api.Call(ApiWire.CallFrame("drive.set", request, api.instance), default);
            Check.Require(reply.Status == ApiResult.Absent && f.Host.Changes.Generation == generation &&
                f.Host.AppSettings!.Drives?[google] == preference && !f.Host.Drives.DriveState(google).Mounted,
                "A Google drive command changed the saved choice or started a drive");
        }
    }
    public static async Task Run()
    {
        var host = new Server(_ => throw new InvalidOperationException()) { PublishTopology = _ => { } };
        await CheckRuntimeSetup(host);
        await CheckOccupiedLetterBeforeSetup();
        await GoogleDriveRefused();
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
        Check.Require(await HostWaits.Comes("the registered process was matched",matching) == child,"Registered process did not match its slot");
        using var foreign = Shell("/d /q");
        try { Check.Require(await host.Drives.MatchDrive(foreign) == null,"Unrelated live process matched the occupied slot"); }
        finally { foreign.StandardInput.Close(); await HostWaits.Comes("the unrelated process ended",foreign.WaitForExitAsync()); }

        byte[] Frame(string method,object input,string? instance=null) => ApiWire.CallFrame(method,input,instance ?? api.instance);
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
        var children = new FolderChildren(null,null,"",true,child.Account,StrictMissing:true);
        Check.Require((await Scoped("folder.children",children)).Status==ApiResult.NotReady,"Path listing did not reach the starting host");
        await Denied(()=>Scoped("folder.children",children with { ParentId="" }),"Drive accepted an ID listing");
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
