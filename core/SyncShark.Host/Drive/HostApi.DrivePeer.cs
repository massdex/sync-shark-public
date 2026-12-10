#if WINDOWS
using System.Diagnostics;
using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
namespace SyncShark.Host;

public sealed partial class HostApi
{
    internal Task<Host.Child?> MatchDrive(Process peer)=>host.MatchDrive(peer);
    internal sealed class DrivePeer(HostApi api,Host.Child child,Stream pipe) {
        private bool admitted;
        internal async Task<ApiResult> Call(byte[] frame,CancellationToken ct,Func<object?,Task> send) {
            using var doc=JsonDocument.Parse(frame.AsMemory(1));var call=ApiWire.Input<ApiCall>(doc.RootElement);
            if(call.Version!=ApiWire.Version || call.Instance!=api.instance || !api.host.Live(child)) throw new UnauthorizedAccessException();
            T Input<T>() where T:class =>ApiWire.Input<T>(call.Params);
            if(!admitted) {
                if(call.Method!="host.get") throw new UnauthorizedAccessException(); _=Input<Empty>();
                var assignment=api.host.Admit(child,pipe,api.instance) ?? throw new UnauthorizedAccessException(); admitted=true; return new(ApiResult.Ok,assignment);
            }
            if(call.Method=="drive.list") { _=Input<Empty>(); return api.host.ChildList(child,pipe); }
            if(pipe==child.Lifetime) throw new UnauthorizedAccessException();
            if(call.Method=="drive.set") return await api.host.ChildTitle(child,Input<DriveSet>(),ct);
            var (path,file)=Scope(call,child.Account);
            if(path==null)return await api.Call(frame,ct,send);
            if(!InsideRun(child.Directory,path,file))throw new UnauthorizedAccessException();
            using var held=new SelectedFiles.DirectoryChain(file?Path.GetDirectoryName(path)!:path);
            using var bytes=file?SelectedFiles.OpenFile(path):null;
            return await api.Call(frame,ct,send);
        }
        internal static bool InsideRun(string run,string path,bool file) {
            if(!Path.IsPathFullyQualified(path) || Path.GetFullPath(path)!=path || PathNames.RelativeUnderLocalRoot(run,path) is not {} relative) return false;
            var parts=relative.Split('/');
            return (file ? parts is [_,DriveImages.Body,var leaf] && PathNames.IsWindowsName(leaf) : parts is [_,DriveImages.Body]) && Guid.TryParseExact(parts[0],ResourceNames.IdFormat,out _);
        }
        internal static (string? Path,bool File) Scope(ApiCall call,string assigned) {
            T Input<T>() where T:class =>ApiWire.Input<T>(call.Params);
            string? account=null,path=null; bool file=false;
            switch(call.Method) {
                case "account.list": account=Input<AccountList>().Id;break;
                case "item.stat" when Input<ItemStat>() is {} p && (p.Path==null)!=(p.Id==null): account=p.Account;break;
                case "folder.create": account=Input<CreateFolder>().Account;break;
                case "folder.children" when Input<FolderChildren>() is {Pair:null,Side:null,IncludeDeleted:not true,Paged:true,StrictMissing:true} p: account=p.Account;break;
                case "item.delete" when Input<ItemDelete>() is { Items:[{Rev.Length:>0}] } p: account=p.Account;break;
                case "item.move" when Input<ItemMove>() is { Moves:[{}],Copy:not true } p: account=p.Account;break;
                case "item.download" when Input<ItemDownload>() is { Items:[{Rev.Length:>0}] } p: account=p.Account;path=p.Target;break;
                case "item.upload" when Input<ItemUpload>() is { Items:[{} entry] } p: account=p.Account;path=entry.Source;file=true;break;
                default:throw new UnauthorizedAccessException();
            }
            if(account!=assigned)throw new UnauthorizedAccessException();
            return (path,file);
        }
    }
}
#endif
