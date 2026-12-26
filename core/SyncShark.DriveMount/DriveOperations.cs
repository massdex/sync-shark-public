using System.Text.Json;
using SyncShark.Core.Act;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.DriveMount;

/// <summary>One mounted account calls Files through the host pipe. No credentials or provider API here.</summary>
internal sealed class DriveOperations(string account,Func<string,object,Func<JsonElement,Task>?,Task<ApiResult>> call,
    Func<string,Action<string?>,CancellationToken,IAsyncEnumerable<(FolderChild Child,bool PageStart)>> children,Func<string,CancellationToken,Task> waitForChange,Func<string> directory,Action<FailedSaveRow> keep)
{
    /// <summary>Tells the path of each item that a command of this drive may have changed.</summary>
    internal event Action<string>? Changed;
    internal string NewDirectory() => directory();
    internal void Keep(string path,string reason,string image) => keep(new(account,path,reason,image));
    internal IAsyncEnumerable<(FolderChild Child,bool PageStart)> Children(string path,Action<string?> cursor,CancellationToken ct) => children(path,cursor,ct);
    internal Task WaitForChange(string cursor,CancellationToken ct) => waitForChange(cursor,ct);
    internal static void Require(string status,string? reason)
    {
        if (status == ApiResult.Ok) return;
        throw status switch {
            ApiResult.Absent or ApiResult.Missing => new FileNotFoundException(reason),
            ApiResult.Refused => new UnauthorizedAccessException(reason),
            ApiResult.Conflict => new IOException(reason ?? Text.Get(TextKey.DriveItemConflict)),
            _ => new IOException(reason ?? status)
        };
    }
    private JsonElement One(object args,string? expectedPath=null,string? destination=null)
    {
        JsonElement? row = null;
        var reply = call(CliSyntax.Method(args.GetType().Name),args,expectedPath!=null ? element => {
            if (row.HasValue) throw new InvalidDataException(Text.Get(TextKey.DriveSingleOutcome));
            row = element.Clone();
            return Task.CompletedTask;
        } : null).GetAwaiter().GetResult();
        string[] changed=args switch {
            ItemUpload {Items:[var item]} => [item.To],
            ItemDelete {Items:[var item]} => [item.Path],
            ItemMove {Moves:[var move]} => [move.From.Path,PathNames.Child(move.ToParent.Path,move.Name)],
            Cli.Shared.Api.CreateFolder made => [PathNames.Child(made.Parent,made.ChildName)],
            _ => []
        };
        foreach(var item in changed) Changed?.Invoke(item);
        if (row is {} answer) {
            var outcome=answer.Deserialize<ItemOutcome>(ApiWire.Json) ?? throw new InvalidDataException();
            if(outcome.Path!=expectedPath || outcome.Destination!=destination) throw new IOException(Text.Get(TextKey.DriveUnconfirmed));
            Require(outcome.Status,outcome.Reason ?? reply.Reason);
            Require(reply.Status,reply.Reason);
            return outcome.Value is JsonElement value ? value : default;
        }
        Require(reply.Status,reply.Reason);
        if (expectedPath!=null) throw new IOException(Text.Get(TextKey.DriveUnconfirmed));
        return reply.Value is JsonElement json ? json : default;
    }
    private static ItemMetadata Facts(JsonElement value) => value.Deserialize<ItemMetadata>(ApiWire.Json) ?? throw new InvalidDataException(Text.Get(TextKey.DriveMetadataMissing));
    internal ItemMetadata Stat(string path) => Facts(One(new ItemStat(account,Path:path)));
    internal ItemMetadata StatId(string id) => Facts(One(new ItemStat(account,Id:id))) is var found && found.Id==id ? found : throw new InvalidDataException();
    internal string Download(string path,string rev,string target) {
        var file=One(new ItemDownload(account,[new(path,rev)],target),path).GetString() ?? throw new InvalidDataException();
        if(!Path.IsPathFullyQualified(file) || !PathNames.Same(Path.GetDirectoryName(Path.GetFullPath(file)),target)) throw new InvalidDataException();
        using var parent=new DirectoryChain(target);
        using var held=SelectedFiles.OpenFile(file);
        return file;
    }
    internal ItemMetadata Upload(string source,string to,string? ifRev) {
        var committed=Facts(One(new ItemUpload(account,[new(source,to,ifRev)]),source,to));
        if(committed.Path!=to || committed.IsFolder || string.IsNullOrEmpty(committed.Id) || string.IsNullOrEmpty(committed.Rev)) throw new IOException(Text.Get(TextKey.DriveRevisionUnconfirmed));
        return committed;
    }
    internal void CreateFolder(string path) => One(new CreateFolder(account,PathNames.Parent(path),PathNames.Name(path)));
    internal void Delete(string path,ItemMetadata selected) {
        if(string.IsNullOrEmpty(selected.Id)) throw new IOException(Text.Get(TextKey.DriveMetadataMissing));
        One(new ItemDelete(account,[new(path,selected.Id,selected.Rev)],OnlyEmpty:selected.IsFolder),path);
    }
    internal void Move(DriveNode n,string path,ItemMetadata parent) {
        var source=n.CurrentPath(this);
        n.Identify(this);
        One(new ItemMove(account,[new(new(source,n.Facts.Id,n.Facts.Rev),new(PathNames.Parent(path),parent.Id),PathNames.Name(path))]),source);
    }
    internal (ulong Total,ulong Free) Quota()
    {
        var rows = One(new AccountList(account)).Deserialize<AccountInfo[]>(ApiWire.Json);
        if (rows is not [{Id:var id, TotalBytes:{} total, UsedBytes:{} used}] || id!=account) throw new IOException(Text.Get(TextKey.DriveQuotaUnavailable));
        return (total,total > used ? total - used : 0);
    }
}
