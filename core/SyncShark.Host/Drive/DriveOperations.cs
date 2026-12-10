#if WINDOWS
using System.Text.Json;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>One mounted account calls Files in the same host process. No credentials or provider API here.</summary>
internal sealed class DriveOperations(string account,Func<string,object,Func<JsonElement,Task>?,Task<ApiResult>> call,
    Func<string,IAsyncEnumerable<RemotePage>> children,Func<string> directory,IDriveImages images,Action<FailedSaveRow> keep)
{
    internal DriveOperations(HostApi api,string account,IDriveImages images,Func<IEnumerable<string>> roots,Action<FailedSaveRow> keep)
        : this(account,(method,input,emit)=>api.Call(method,input,default,emit),path=>api.AccountChildren(account,path,false,default),()=>images.NewDirectory(roots()),images,keep) { }
    internal IDriveImages Images=>images;
    internal string NewDirectory() => directory();
    internal void Keep(string path,string reason,string image) => keep(new(account,path,reason,image));
    internal IAsyncEnumerable<RemotePage> Children(string path) => children(path);
    private static void Require(string status,string? reason)
    {
        if (status == ApiResult.Ok) return;
        throw status switch {
            ApiResult.Absent or ApiResult.Missing => new FileNotFoundException(reason),
            ApiResult.Refused => new UnauthorizedAccessException(reason),
            ApiResult.Conflict => new IOException(reason ?? Text.Get(TextKey.DriveItemConflict)),
            _ => new IOException(reason ?? status)
        };
    }
    private JsonElement One(string method,object args, bool outcome)
    {
        JsonElement? row = null;
        var reply = call(method,args,outcome ? element => {
            if (row.HasValue) throw new InvalidDataException(Text.Get(TextKey.DriveSingleOutcome));
            row = element.Clone(); return Task.CompletedTask;
        } : null).GetAwaiter().GetResult();
        if (row is {} item) {
            Require(item.GetProperty("status").GetString()!, item.TryGetProperty("reason",out var r) ? r.GetString() : reply.Reason);
            Require(reply.Status,reply.Reason);
            return item.TryGetProperty("value",out var value) ? value : default;
        }
        Require(reply.Status,reply.Reason);
        if (outcome) throw new IOException(Text.Get(TextKey.DriveUnconfirmed));
        return reply.Value is JsonElement json ? json : default;
    }
    private static RemoteFacts Facts(JsonElement value) {
        var m=value.Deserialize<ItemMetadata>(ApiWire.Json) ?? throw new InvalidDataException(Text.Get(TextKey.DriveMetadataMissing));
        return new(m.IsFolder,m.Id,m.Rev,m.Hash,m.Size ?? -1,m.Modified ?? 0);
    }
    internal RemoteFacts Stat(string path) => Facts(One("item.stat",new ItemStat(account,Path:path),false));
    internal string Download(string path,string rev,string target) => One("item.download",new ItemDownload(account,[new(path,rev)],target),true).GetString() ?? throw new InvalidDataException();
    internal RemoteFacts Upload(string source,string to,string? ifRev)
    {
        var committed = Facts(One("item.upload",new ItemUpload(account,[new(source,to,ifRev)]),true));
        if (string.IsNullOrEmpty(committed.Id) || string.IsNullOrEmpty(committed.Rev)) throw new IOException(Text.Get(TextKey.DriveRevisionUnconfirmed));
        return committed;
    }
    internal void CreateFolder(string path) => One("folder.create",new CreateFolder(account,PathNames.Parent(path),PathNames.Name(path)),false);
    private static LiveItem Live(DriveNode n) => new(n.Path,n.Facts.Id,n.Facts.Rev);
    internal void Delete(string path,RemoteFacts selected) {
        if(selected.IsFolder || string.IsNullOrEmpty(selected.Id) || string.IsNullOrEmpty(selected.Rev)) throw new IOException(Text.Get(TextKey.DriveCheckedRevisionMissing));
        One("item.delete",new ItemDelete(account,[new(path,selected.Id,selected.Rev)]),true);
    }
    internal void Move(DriveNode n,string path, RemoteFacts parent) => One("item.move",new ItemMove(account,[new(Live(n),new(PathNames.Parent(path),parent.Id),PathNames.Name(path))]),true);
    internal (ulong Total,ulong Free) Quota()
    {
        var rows = One("account.list",new AccountList(account),false).Deserialize<AccountInfo[]>(ApiWire.Json);
        if (rows is not [{TotalBytes:{} total, UsedBytes:{} used}]) throw new IOException(Text.Get(TextKey.DriveQuotaUnavailable));
        return (total,total > used ? total - used : 0);
    }
}
#endif
