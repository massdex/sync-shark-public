using SyncShark.Core.Act;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.DriveMount;

internal sealed class DriveClient(DriveAdmission expected)
{
    private readonly CancellationTokenSource hostLost=new();
    private Process? pinnedHost;
    internal async Task<NamedPipeClientStream> Connect(CancellationToken ct) {
        var pipe=new NamedPipeClientStream(".",PipeName.Name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,hostLost.Token);
        try {
            await pipe.ConnectAsync(linked.Token); using var server=PeerIdentity.AuthenticatedPeer(pipe);
            if(server==null) throw new UnauthorizedAccessException();
            lock(hostLost) {
                if(pinnedHost==null) { pinnedHost=Process.GetProcessById(server.Id); _=pinnedHost.SafeHandle; pinnedHost.Exited+=(_,_)=>hostLost.Cancel(); pinnedHost.EnableRaisingEvents=true; }
                if(pinnedHost.Id!=server.Id || pinnedHost.HasExited)throw new UnauthorizedAccessException();
            }
            var hello=await ApiExchange.Send(pipe,"host.get",new Empty(),expected.Instance,ct);
            if(!Admitted(hello,expected)) throw new UnauthorizedAccessException();
            return pipe;
        } catch {pipe.Dispose(); throw;}
    }
    internal static bool Admitted(ApiResult hello,DriveAdmission expected) => hello.IsOk() && ApiExchange.Optional<DriveAdmission>(hello)==expected;
    internal async Task<ApiResult> Call(string method,object input,Func<JsonElement,Task>? emit) {
        using var pipe=await Connect(default); return await ApiExchange.Send(pipe,method,input,expected.Instance,default,emit);
    }
    internal async IAsyncEnumerable<FolderChild> Children(string path,[EnumeratorCancellation] CancellationToken ct=default) {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var pipe=await Connect(stop.Token);
        const int pendingRow=1; // The producer already holds the current page.
        var channel=Channel.CreateBounded<FolderChild>(new BoundedChannelOptions(pendingRow){SingleReader=true,SingleWriter=true});
        var producer=Produce();
        try {await foreach(var row in channel.Reader.ReadAllAsync(stop.Token)) yield return row;}
        finally {stop.Cancel();pipe.Dispose();await producer;}
        async Task Produce() {
            try {
                var result=await ApiExchange.Send(pipe,"folder.children",new FolderChildren(null,null,path,true,expected.Account,StrictMissing:true),expected.Instance,stop.Token,async page=>{
                    foreach(var row in page.Deserialize<FolderChild[]>(ApiWire.Json) ?? throw new InvalidDataException()) {
                        if(row.Deleted==true || !PathNames.IsSingleSegment(row.Name) || string.IsNullOrEmpty(row.Id)) throw new InvalidDataException();
                        await channel.Writer.WriteAsync(row,stop.Token);
                    }
                });
                DriveOperations.Require(result.Status,result.Reason);channel.Writer.TryComplete();
            } catch(Exception e) when(e is not OutOfMemoryException) {channel.Writer.TryComplete(e);}
        }
    }
    internal async Task Mount(DrivePreference preference) {
        using var lifetime=await Connect(default);
        if(!WinFspRuntime.Ready()) throw new IOException(Text.Get(TextKey.DriveRuntimeRequired));
        await RunMounted(lifetime,preference);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task RunMounted(NamedPipeClientStream lifetime,DrivePreference preference) {
        using var mount=OpenMount(preference);
        var ready=await ApiExchange.Send(lifetime,"drive.list",new Empty(),expected.Instance,default);
        if(!ready.IsOk() || ApiExchange.Optional<DriveStateRow[]>(ready) is not [{Mounted:true} row] || row.Account!=expected.Account || row.Preference?.Letter!=expected.Letter) throw new UnauthorizedAccessException();
        var eof=lifetime.ReadAsync(new byte[1]).AsTask();
        if(await Task.WhenAny(eof,mount.Stopped)==mount.Stopped) throw new IOException(Text.Get(TextKey.DriveRuntimeRequired));
        if(await eof!=0) throw new InvalidDataException();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private MountedVolume OpenMount(DrivePreference pref) {
        var ops=new DriveOperations(expected.Account,Call,Children,()=>DriveImages.NewBody(expected.RunDirectory),DriveImages.KeepFailedSave);
        bool launching=true;
        DrivePreference Current() {
            if(launching)return pref;
            var reply=Call("drive.list",new Empty(),null).GetAwaiter().GetResult();
            return ApiExchange.Optional<DriveStateRow[]>(reply) is [{Preference:{} actual}] && reply.IsOk() ? actual : throw new IOException(reply.ShownReason());
        }
        var mount=new MountedVolume(expected.Account,ops,()=>Current(),title=>{
            var reply=Call("drive.set",new DriveSet(expected.Account,pref with {Title=title}),null).GetAwaiter().GetResult(); DriveOperations.Require(reply.Status,reply.Reason);
        });
        launching=false;return mount;
    }
}
