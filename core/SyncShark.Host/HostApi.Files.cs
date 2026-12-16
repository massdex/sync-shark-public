using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

public sealed partial class HostApi
{
    private SyncShark.Core.Act.AccountActions AccountFiles(string id,CancellationToken ct) {
        var (reader,writer,files)=ConnectedProvider(id,ct);
        return SyncShark.Core.Loop.PairLoop.AccountFiles(reader,writer,files);
    }
    private void BindFiles()
    {
        dispatch.BindProgress<ItemMove>(nameof(ItemMove), MoveFiles,body=>RenameLocal(ApiWire.Input<RenameLocalFolder>(body)));
        dispatch.BindProgress<ItemDelete>(nameof(ItemDelete), DeleteFiles);
        dispatch.BindProgress<ItemLink>(nameof(ItemLink), LinkFiles);
        dispatch.BindProgress<ItemUpload>(nameof(ItemUpload), UploadFiles);
        dispatch.BindProgress<ItemDownload>(nameof(ItemDownload), DownloadFiles);
        dispatch.BindProgress<ItemRestore>(nameof(ItemRestore), RestoreFiles);
        dispatch.BindProgress<ItemPreview>(nameof(ItemPreview), PreviewFile);
        dispatch.Bind<ItemRevisions>(nameof(ItemRevisions), async (p,ct)=>new(ApiResult.Ok,await AccountFiles(p.Account,ct).Files.Revisions(FilePath(p.Path),ct)));
        dispatch.Bind<Empty>(nameof(DriveList),DriveList);
        dispatch.Bind<DriveSet>(nameof(DriveSet),(p,ct)=>SetDrive(p.Account,p.Preference,ct));
        dispatch.Bind<Empty>(nameof(FailedSaves),FailedSaves);
        dispatch.Bind<ItemStat>(nameof(ItemStat), Stat);
    }

    private const string RootPrefix="/"; // Provider absolute paths have one root separator.
    private static bool ItemId(string? id) => id is { Length: >3 } && id.StartsWith("id:",StringComparison.Ordinal)
        && !id.AsSpan(3).ContainsAny('/', '\\') && !id.Any(char.IsControl);

    private async Task<ApiResult> Stat(ItemStat request,CancellationToken ct)
    {
        if ((request.Id == null) == (request.Path == null) || request.Id != null && !ItemId(request.Id)) return new(ApiResult.Invalid);
        var reader=AccountFiles(request.Account,ct);
        if (request.Path == "") {
            var root=await reader.Root(ct);
            return new(ApiResult.Ok,new ItemMetadata("",root.FolderId,null,true,null,null,null));
        }
        var seen=await reader.Stat(request.Id ?? BrowsePath(request.Path!),ct);
        if (seen.Facts is not {} f) return new(ApiResult.Absent);
        if (string.IsNullOrEmpty(f.Id)) return new(ApiResult.Unreadable);
        return new(ApiResult.Ok,new ItemMetadata(seen.Path.TrimStart('/'),f.Id,f.Rev,f.IsFolder,
            f.IsFolder || f.Size < 0 ? null : f.Size,f.Modified == 0 ? null : f.Modified,f.Hash));
    }
    private static string FilePath(string path)=>"/"+PathNames.NormalizeInventoryPath(path);
    private static bool ValidRev(string? rev)=>rev==null || PathNames.IsSingleSegment(rev) && !rev.Any(char.IsControl);
    private static ItemOutcome Settled(string path,WriteResult w,object? value=null)=>w.Outcome switch {
        Outcome.Transient when w==WriteResult.Cancelled=>new(path,ApiResult.Cancelled),
        Outcome.Done=>new(path,ApiResult.Ok,Value:value), Outcome.Lost=>new(path,ApiResult.Unknown,w.Error),
        Outcome.Changed=>new(path,ApiResult.Failed,Text.Get(TextKey.ClashNameTaken,(TextArg.Path,path))),
        _=>new(path,ApiResult.Failed,w.Error) };

    private static async Task<ApiResult> Each<T>(T[] items,Func<T,string> path,Func<T,CancellationToken,Task<ItemOutcome>> action,Func<object?,Task> send,CancellationToken ct) {
        if(items.Length==0)return new(ApiResult.Invalid);
        bool ok=true;
        foreach(var item in items){
            ItemOutcome outcome;
            try {ct.ThrowIfCancellationRequested();outcome=await action(item,ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){outcome=new(path(item),ApiResult.Cancelled);}
            catch(Exception e) when(e is not OutOfMemoryException){outcome=new(path(item),ApiResult.Failed,e.Message);}
            await send(outcome);ok &= outcome.IsOk();
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private Task<ApiResult> LinkFiles(ItemLink p,Func<object?,Task> send,CancellationToken ct){
        var files=AccountFiles(p.Account,ct).Files;
        var paths=p.Paths.Select(FilePath).ToArray();
        return Each(paths,path=>path.TrimStart('/'),async(path,token)=>{
            var (url,err)=await files.Link(path,token);
            return err!=null?Settled(path[1..],err):new(path[1..],ApiResult.Ok,Value:url);
        },send,ct);
    }
    private Task<ApiResult> RestoreFiles(ItemRestore p,Func<object?,Task> send,CancellationToken ct){
        var files=AccountFiles(p.Account,ct).Files;
        if(!ValidVersions(p.Items))return Task.FromResult(new ApiResult(ApiResult.Invalid));
        return Each(p.Items,x=>x.Path,async(x,token)=>Settled(x.Path,await files.Restore(FilePath(x.Path),x.Rev,token)),send,ct);
    }
    private static bool ValidVersions(VersionItem[] items)=>items.Length!=0 && items.All(x=>x!=null && ValidRev(x.Rev) && FilePath(x.Path).Length>1);
    private async Task<ApiResult> DeleteFiles(ItemDelete p,Func<object?,Task> send,CancellationToken ct){
        var writer=AccountFiles(p.Account,ct);
        if(p.Items.Length==0 || p.Items.Any(x=>x==null || !ItemId(x.Id) || !ValidRev(x.Rev)))return new(ApiResult.Invalid);
        var ops=p.Items.Select(x=>new DeleteItem(FilePath(x.Path),x.Rev,x.Id)).ToArray();
        bool ok=true;foreach(var group in ops.Chunk(writer.Files.DeleteMaximum))ok &= (await Batch(group,x=>x.RemotePath[RootPrefix.Length..],writer.Delete,send,ct)).IsOk();
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private async Task<ApiResult> MoveFiles(ItemMove p,Func<object?,Task> send,CancellationToken ct){
        var account=AccountFiles(p.Account,ct);var files=account.Files;
        if(p.Moves.Length==0)return new(ApiResult.Invalid);
        var ops=new MoveItem[p.Moves.Length];
        for(int i=0;i<ops.Length;i++){
            var move=p.Moves[i];
            if(move?.From==null || move.ToParent==null || string.IsNullOrEmpty(move.ToParent.Id) || !ValidRev(move.From.Rev) || !ItemId(move.From.Id) || !PathNames.IsSingleSegment(move.Name) || move.From.Id==move.ToParent.Id)return new(ApiResult.Invalid);
            ops[i]=new(FilePath(move.From.Path),FilePath(PathNames.Child(move.ToParent.Path,move.Name)),move.From.Id);
        }
        bool ok=true,copy=p.Copy==true;int maximum=files.RelocateMaximum(copy);
        for(int start=0,end;start<ops.Length;start=end) {
            var parent=p.Moves[start].ToParent;
            for(end=start+1;end<ops.Length && end-start<maximum && p.Moves[end].ToParent==parent;end++) { }
            var group=ops[start..end];
            var ns=files.DestinationNamespace(parent.Path,parent.Id);
            string? path=ns!=null ? "" : null;
            if(parent.Path.Length!=0 && ItemId(parent.Id)) {
                var seen=await account.Stat(parent.Id,ct);
                if(seen.Facts is { IsFolder:true })path=seen.Path;
            }
            if(path==null){ok=false;foreach(var x in group)await send(new ItemOutcome(x.FromPath[1..],ApiResult.Failed,Text.Get(TextKey.FilesDestinationUnbound)));continue;}
            // A same-named folder can replace the resolved parent between this lookup and the move.
            for(int i=0;i<group.Length;i++){
                var from=group[i].FromPath;var to=PathNames.RootedDropboxPath(path,PathNames.Name(group[i].ToPath));
                if(from==to || PathNames.RelativeUnderDropboxRoot(from,to)!=null)return new(ApiResult.Invalid);
                group[i]=group[i] with { ToPath=to,DestinationNamespace=ns };
            }
            ok &= (await Batch(group,x=>x.FromPath[RootPrefix.Length..],(moves,token)=>files.Relocate(moves,copy,token),send,ct)).IsOk();
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private static async Task<ApiResult> Batch<T>(T[] ops,Func<T,string> path,Func<IReadOnlyList<T>,CancellationToken,Task<IReadOnlyList<WriteResult>>> submit,Func<object?,Task> send,CancellationToken ct){
        if(ct.IsCancellationRequested){foreach(var x in ops)await send(new ItemOutcome(path(x),ApiResult.Cancelled));return new(ApiResult.Partial);}
        IReadOnlyList<WriteResult> results;
        try {results=await submit(ops,ct);} catch(OperationCanceledException) when(ct.IsCancellationRequested){results=[];}
        bool ok=true; Exception? delivery = null;
        for(int i=0;i<ops.Length;i++){
            var result=results.Count==ops.Length?Settled(path(ops[i]),results[i]):new ItemOutcome(path(ops[i]),ApiResult.Unknown);
            try { await send(result); } catch(Exception error) { delivery ??= error; }
            ok &= result.IsOk();
        }
        if (delivery != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(delivery);
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
}
