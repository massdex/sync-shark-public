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
        try {
            await pipe.ConnectAsync(ct);
            using var server=PeerIdentity.AuthenticatedPeer(pipe);
            if(server==null) throw new UnauthorizedAccessException();
            lock(hostLost) {
                if(pinnedHost==null) {
                    pinnedHost=Process.GetProcessById(server.Id);
                    _=pinnedHost.SafeHandle;
                    pinnedHost.Exited+=(_,_)=>hostLost.Cancel();
                    pinnedHost.EnableRaisingEvents=true;
                }
                if(pinnedHost.Id!=server.Id || pinnedHost.HasExited)throw new UnauthorizedAccessException();
            }
            var hello=await ApiExchange.Send(pipe,CliSyntax.Method(CommandKeys.Status),new Empty(),expected.Instance,ct);
            if(!Admitted(hello,expected)) throw new UnauthorizedAccessException();
            return pipe;
        } catch {
            pipe.Dispose();
            throw;
        }
    }
    internal static bool Admitted(ApiResult hello,DriveAdmission expected) => hello.IsOk() && ApiExchange.Optional<DriveAdmission>(hello)==expected;
    internal async Task<ApiResult> Call(string method,object input,Func<JsonElement,Task>? emit) {
        bool action = input is IFileSelection or CreateFolder or DriveSet;
        try {
            using var pipe=await Connect(hostLost.Token);
            var reply = await ApiExchange.Send(pipe,method,input,expected.Instance,hostLost.Token,emit);
            if (action && reply.Status == ApiResult.Unknown && !pipe.IsConnected) LogFiles.Result(input.GetType().Name,ApiResult.Unknown);
            return reply;
        } catch (Exception error) {
            if (action) LogFiles.App.Result(input.GetType().Name,error.GetType().Name,error:error);
            throw;
        }
    }
    internal async IAsyncEnumerable<(FolderChild Child,bool PageStart)> Children(string path,Action<string?> cursor,[EnumeratorCancellation] CancellationToken ct=default) {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct,hostLost.Token);
        using var pipe=await Connect(stop.Token);
        const int pendingRow=1; // The producer already holds the current page.
        var channel=Channel.CreateBounded<(FolderChild,bool)>(new BoundedChannelOptions(pendingRow){SingleReader=true,SingleWriter=true});
        var producer=Produce();
        try {await foreach(var row in channel.Reader.ReadAllAsync(stop.Token)) yield return row;}
        finally {
            stop.Cancel();
            pipe.Dispose();
            await producer;
        }
        async Task Produce() {
            try {
                var result=await ApiExchange.Send(pipe,CliSyntax.Method(nameof(FolderChildren)),new FolderChildren(null,null,path,true,expected.Account,StrictMissing:true),expected.Instance,stop.Token,async page=>{
                    bool first=true;
                    foreach(var row in page.Deserialize<FolderChild[]>(ApiWire.Json) ?? throw new InvalidDataException()) {
                        if(row.Deleted==true || !PathNames.IsSingleSegment(row.Name) || string.IsNullOrEmpty(row.Id)) throw new InvalidDataException();
                        await channel.Writer.WriteAsync((row,first),stop.Token);
                        first=false;
                    }
                });
                DriveOperations.Require(result.Status,result.Reason);
                cursor(ApiExchange.Optional<FolderCursor>(result)?.Cursor);
                channel.Writer.TryComplete();
            } catch(Exception e) when(e is not OutOfMemoryException) {channel.Writer.TryComplete(e);}
        }
    }
    private async Task WaitForChange(string cursor,CancellationToken request) {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(request,hostLost.Token);
        var ct=stop.Token;
        using var pipe=await Connect(ct);
        while(!ct.IsCancellationRequested) {
            bool rows=false;
            var reply=await ApiExchange.Send(pipe,CliSyntax.Method(nameof(FolderChanges)),new FolderChanges(expected.Account,cursor),expected.Instance,ct,_=>{
                rows=true;
                return Task.CompletedTask;
            });
            if(rows || !reply.IsOk() || ApiExchange.Optional<FolderCursor>(reply) is not {} next || next.Cursor!=cursor) return;
            if(next.Backoff is {} seconds) {
                var delay=TimeSpan.FromSeconds(seconds);
                if(delay > TimeSpan.Zero) await Task.Delay(delay,ct);
            }
        }
    }
    internal async Task Mount(DrivePreference preference) {
        using var lifetime=await Connect(hostLost.Token);
        if(!WinFspRuntime.Ready()) throw new IOException(Text.Get(TextKey.DriveRuntimeRequired));
        await RunMounted(lifetime,preference);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task RunMounted(NamedPipeClientStream lifetime,DrivePreference preference) {
        using var mount=OpenMount(preference);
        var ready=await ApiExchange.Send(lifetime,CliSyntax.Method(CommandKeys.DrivesList),new Empty(),expected.Instance,hostLost.Token);
        if(!ready.IsOk() || ApiExchange.Optional<DriveStateRow[]>(ready) is not [{Mounted:true} row] || row.Account!=expected.Account || row.Preference?.Letter!=expected.Letter) throw new UnauthorizedAccessException();
        var eof=lifetime.ReadAsync(new byte[1],hostLost.Token).AsTask();
        if(await Task.WhenAny(eof,mount.Stopped)==mount.Stopped) throw new IOException(Text.Get(TextKey.DriveRuntimeRequired));
        if(await eof!=0) throw new InvalidDataException();
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private MountedVolume OpenMount(DrivePreference pref) {
        var ops=new DriveOperations(expected.Account,Call,Children,WaitForChange,()=>DriveImages.NewBody(expected.RunDirectory),DriveImages.KeepFailedSave);
        bool launching=true;
        DrivePreference Current() {
            if(launching)return pref;
            var reply=Call(CliSyntax.Method(CommandKeys.DrivesList),new Empty(),null).GetAwaiter().GetResult();
            return ApiExchange.Optional<DriveStateRow[]>(reply) is [{Preference:{} actual}] && reply.IsOk() ? actual : throw new IOException(reply.ShownReason());
        }
        var mount=new MountedVolume(expected.Account,ops,Current,title=>{
            var reply=Call(CliSyntax.Method(nameof(DriveSet)),new DriveSet(expected.Account,pref with {Title=title}),null).GetAwaiter().GetResult();
            DriveOperations.Require(reply.Status,reply.Reason);
        });
        launching=false;
        return mount;
    }
}
