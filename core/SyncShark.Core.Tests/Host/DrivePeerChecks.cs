using System.Diagnostics;
using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Host;
using Server = SyncShark.Host.Host;

namespace SyncShark.Core.Tests.Host;

internal static class DrivePeerChecks
{
    public static async Task Run()
    {
        var host = new Server(_ => throw new InvalidOperationException());
        var api = new HostApi(host,new Commands());
        using var current = Process.GetCurrentProcess();
        using var lifetime = new MemoryStream();
        using var other = new MemoryStream();
        var child = new Server.Child("account",new('X',"Test"),AppContext.BaseDirectory);
        var slot = host.DriveSlot(child.Account);
        var expected = new DriveAdmission(api.instance,ApiWire.Version,current.Id,child.Account,child.Letter,child.Directory);
        await HostServer.DispatchPeer(other,api,current,false,default); // No matching child: refuse before reading even one byte.
        slot.Child = child;
        var matching = host.MatchDrive(current);
        Check.Require(!matching.IsCompleted,"Peer match did not await registration");
        child.Process = current; child.Registered.SetResult();
        Check.Require(await matching == child,"Registered process did not match its slot");
        using var foreign = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"cmd.exe"),"/d /q") {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true, CreateNoWindow=true })!;
        try { Check.Require(await host.MatchDrive(foreign) == null,"Unrelated live process matched the occupied slot"); }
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
        Check.Require(host.ChildList(child,other).IsOk() && !child.Mounted && !child.Ready.Task.IsCompleted,"A work pipe declared the mount ready");
        child.Draining=true;
        Check.Require(host.Admit(child,other,api.instance)==expected && child.Lifetime==lifetime,"Drain rejected an existing lifetime's work pipe or replaced the lifetime");
        Check.Require(!host.ChildList(child,lifetime).IsOk() && !child.Ready.Task.IsCompleted,"A draining lifetime announced readiness");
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
        foreach(var (method,input) in new (string,object)[]{("item.stat",new ItemStat("other",Path:"doc")),("account.list",new AccountList()),("folder.children",new FolderChildren("pair","local","")),("notice.failedSaves",new Empty()),("item.restore",new ItemRestore(child.Account,[new("doc","rev")])),("host.stop",new Empty()),("unknown",new Empty()),("ITEM.STAT",new ItemStat(child.Account,Path:"doc"))})
            await Denied(()=>Scoped(method,input),"Foreign or user-only command reached dispatch");
        slot.Child=null;
        await Denied(()=>Work("drive.list",api.instance),"Removed child reached the work handler");
        Check.Require(host.Admit(child,other,api.instance)==null && !host.ChildList(child,other).IsOk(),"Removed child retained admission or readiness");
    }
}
