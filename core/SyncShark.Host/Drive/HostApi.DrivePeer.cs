#if WINDOWS
using System.Diagnostics;
using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
namespace SyncShark.Host;

public sealed partial class HostApi
{
    internal Task<HostDrives.Child?> MatchDrive(Process peer)=>host.Drives.MatchDrive(peer);
    internal sealed class DrivePeer(HostApi api,HostDrives.Child child,Stream pipe) {
        private bool admitted;
        internal async Task<ApiResult> Call(byte[] frame,CancellationToken ct,Func<object?,Task> send) {
            try {
                using var doc=JsonDocument.Parse(frame.AsMemory(1));
                var call=ApiWire.Input<ApiCall>(doc.RootElement);
                if(call.Version!=ApiWire.Version || call.Instance!=api.instance || !api.host.Drives.Live(child)) throw new UnauthorizedAccessException();
                T Input<T>() where T:class =>ApiWire.Input<T>(call.Params);
                if(call.Method==null || api.dispatch.Key(call.Method) is not {} key) throw new UnauthorizedAccessException();
                if(!admitted) {
                    if(key!=HostDispatch.HostGet) throw new UnauthorizedAccessException();
                    _=Input<Empty>();
                    var assignment=api.host.Drives.Admit(child,pipe,api.instance) ?? throw new UnauthorizedAccessException();
                    admitted=true;
                    Cli.Shared.LogFiles.Result(nameof(DriveAdmission),ApiResult.Ok);
                    return new(ApiResult.Ok,assignment);
                }
                if(key==nameof(DriveList)) {
                    _=Input<Empty>();
                    return api.host.Drives.ChildList(child,pipe);
                }
                if(pipe==child.Lifetime) throw new UnauthorizedAccessException();
                if(key==nameof(DriveSet)) {
                    var reply = await api.host.Drives.ChildTitle(child,Input<DriveSet>(),ct);
                    Cli.Shared.LogFiles.Result(nameof(HostDrives.ChildTitle),reply.Status);
                    return reply;
                }
                var (path,file)=Scope(key,call.Params,child.Account);
                if(path==null)return await api.Call(frame,ct,send);
                if(!InsideRun(child.Directory,path,file))throw new UnauthorizedAccessException();
                using var held=new DirectoryChain(file?Path.GetDirectoryName(path)!:path);
                using var bytes=file?SelectedFiles.OpenFile(path):null;
                return await api.Call(frame,ct,send);
            } catch (Exception error) when (error is UnauthorizedAccessException or JsonException or ArgumentException or IOException) {
                Cli.Shared.LogFiles.Result(nameof(DrivePeer),error.GetType().Name);
                throw;
            }
        }
        internal static bool InsideRun(string run,string path,bool file) {
            if(!Path.IsPathFullyQualified(path) || Path.GetFullPath(path)!=path || PathNames.RelativeUnderLocalRoot(run,path) is not {} relative) return false;
            var parts=relative.Split('/');
            return (file ? parts is [_,DriveImages.Body,var leaf] && WindowsNames.IsWindowsName(leaf) : parts is [_,DriveImages.Body]) && Guid.TryParseExact(parts[0],ResourceNames.IdFormat,out _);
        }
        private static (string? Path,bool File) Scope(string key,JsonElement args,string assigned) {
            T Input<T>() where T:class =>ApiWire.Input<T>(args);
            string? account=null,path=null;
            bool file=false;
            switch(key) {
                case nameof(AccountList):
                    account=Input<AccountList>().Id;
                    break;
                case nameof(ItemStat) when Input<ItemStat>() is {} p && (p.Path==null)!=(p.Id==null):
                    account=p.Account;
                    break;
                case nameof(CreateFolder):
                    account=Input<CreateFolder>().Account;
                    break;
                case nameof(FolderChildren) when Input<FolderChildren>() is {Pair:null,Side:null,ParentId:null,IncludeDeleted:not true,Paged:true,StrictMissing:true} p:
                    account=p.Account;
                    break;
                case nameof(FolderChanges):
                    account=Input<FolderChanges>().Account;
                    break;
                case nameof(ItemDelete) when Input<ItemDelete>() is { Items:[{}] } p:
                    account=p.Account;
                    break;
                case nameof(ItemMove) when Input<ItemMove>() is { Moves:[{}],Copy:not true } p:
                    account=p.Account;
                    break;
                case nameof(ItemDownload) when Input<ItemDownload>() is { Items:[{Rev.Length:>0}] } p:
                    account=p.Account;
                    path=p.Target;
                    break;
                case nameof(ItemUpload) when Input<ItemUpload>() is { Items:[{} entry] } p:
                    account=p.Account;
                    path=entry.Source;
                    file=true;
                    break;
                default:throw new UnauthorizedAccessException();
            }
            if(account!=assigned)throw new UnauthorizedAccessException();
            return (path,file);
        }
    }
}
#endif
