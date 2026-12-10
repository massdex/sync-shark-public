using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

public sealed partial class HostApi
{
    private SyncShark.Core.Act.AccountActions AccountFiles(string id) {
        var (reader,writer)=BrowseProvider(id);
        return SyncShark.Core.Loop.PairLoop.AccountFiles(reader,writer);
    }
    private void BindFiles()
    {
        BindProgress<ItemMove>(nameof(ItemMove), MoveFiles);
        BindProgress<ItemDelete>(nameof(ItemDelete), DeleteFiles);
        BindProgress<ItemLink>(nameof(ItemLink), LinkFiles);
        BindProgress<ItemUpload>(nameof(ItemUpload), UploadFiles);
        BindProgress<ItemDownload>(nameof(ItemDownload), DownloadFiles);
        BindProgress<ItemRestore>(nameof(ItemRestore), RestoreFiles);
        BindProgress<ItemPreview>(nameof(ItemPreview), PreviewFile);
        Bind<ItemRevisions>(nameof(ItemRevisions), async (p,ct)=>new(ApiResult.Ok,await AccountFiles(p.Account).Files.Revisions(FilePath(p.Path),ct)));
        Bind<Empty>(nameof(DriveList),DriveList);
        Bind<DriveSet>(nameof(DriveSet),(p,ct)=>SetDrive(p.Account,p.Preference,ct));
        Bind<Empty>(nameof(FailedSaves),FailedSaves);
        Bind<ItemStat>(nameof(ItemStat), Stat);
    }

    private static bool ItemId(string? id) => id is { Length: >3 } && id.StartsWith("id:",StringComparison.Ordinal)
        && !id.AsSpan(3).ContainsAny('/', '\\') && !id.Any(char.IsControl);

    private async Task<ApiResult> Stat(ItemStat request,CancellationToken ct)
    {
        if ((request.Id == null) == (request.Path == null) || request.Id != null && !ItemId(request.Id)) return new(ApiResult.Invalid);
        var reader=AccountFiles(request.Account);
        if (request.Path == "") {
            var root=await reader.Root(ct);
            return new(ApiResult.Ok,new ItemMetadata("",root.FolderId,null,true,null,null,null));
        }
        var seen=await reader.Stat(request.Id ?? BrowsePath(request.Path!),ct);
        if (seen.Facts is not {} f) return new(ApiResult.Absent);
        if (string.IsNullOrEmpty(f.Id) || f.Size == -1) return new(ApiResult.Unreadable);
        return new(ApiResult.Ok,new ItemMetadata(seen.Path.TrimStart('/'),f.Id,f.Rev,f.IsFolder,
            f.IsFolder || f.Size < 0 ? null : f.Size,f.Modified == 0 ? null : f.Modified,f.Hash));
    }
    private static string FilePath(string path)=>"/"+PathNames.NormalizeInventoryPath(path);
    private static bool ValidRev(string? rev)=>rev==null || PathNames.IsSingleSegment(rev) && !rev.Any(char.IsControl);
    private static ItemOutcome Settled(string path,WriteResult w,object? value=null)=>w.Outcome switch {
        Outcome.Transient when w.Error=="cancelled"=>new(path,"cancelled"),
        Outcome.Done=>new(path,ApiResult.Ok,Value:value), Outcome.Lost=>new(path,ApiResult.Unknown,w.Error),
        Outcome.Changed=>new(path,ApiResult.Failed,Text.Get(TextKey.ClashNameTaken,(TextArg.Path,path))),
        _=>new(path,ApiResult.Failed,w.Error) };

    private static async Task<ApiResult> Each<T>(T[] items,Func<T,string> path,Func<T,CancellationToken,Task<ItemOutcome>> action,Func<object?,Task> send,CancellationToken ct) {
        if(items.Length==0)return new(ApiResult.Invalid);
        bool ok=true;
        foreach(var item in items){
            ItemOutcome outcome;
            try {ct.ThrowIfCancellationRequested();outcome=await action(item,ct);}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){outcome=new(path(item),"cancelled");}
            catch(Exception e) when(e is not OutOfMemoryException){outcome=new(path(item),ApiResult.Failed,e.Message);}
            await send(outcome);ok &= outcome.Status==ApiResult.Ok;
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private Task<ApiResult> LinkFiles(ItemLink p,Func<object?,Task> send,CancellationToken ct){
        var files=AccountFiles(p.Account).Files;
        var paths=p.Paths.Select(FilePath).ToArray();
        return Each(paths,path=>path.TrimStart('/'),async(path,token)=>{
            var (url,err)=await files.Link(path,token);
            return err!=null?Settled(path[1..],err):new(path[1..],ApiResult.Ok,Value:url);
        },send,ct);
    }
    private Task<ApiResult> RestoreFiles(ItemRestore p,Func<object?,Task> send,CancellationToken ct){
        var files=AccountFiles(p.Account).Files;
        if(!ValidVersions(p.Items))return Task.FromResult(new ApiResult(ApiResult.Invalid));
        return Each(p.Items,x=>x.Path,async(x,token)=>Settled(x.Path,await files.Restore(FilePath(x.Path),x.Rev,token)),send,ct);
    }
    private static bool ValidVersions(VersionItem[] items)=>items.Length!=0 && items.All(x=>x!=null && ValidRev(x.Rev) && FilePath(x.Path).Length>1);
    private async Task<ApiResult> DeleteFiles(ItemDelete p,Func<object?,Task> send,CancellationToken ct){
        var writer=AccountFiles(p.Account);
        if(p.Items.Length==0 || p.Items.Any(x=>x==null || !ItemId(x.Id) || !ValidRev(x.Rev)))return new(ApiResult.Invalid);
        var ops=p.Items.Select(x=>new DeleteItem(FilePath(x.Path),x.Rev,x.Id)).ToArray();
        bool ok=true;foreach(var group in ops.Chunk(writer.Files.DeleteMaximum))ok &= (await Batch(group,x=>x.RemotePath[1..],writer.Delete,send,ct)).IsOk();
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private async Task<ApiResult> MoveFiles(ItemMove p,Func<object?,Task> send,CancellationToken ct){
        var files=AccountFiles(p.Account).Files;
        if(p.Moves.Length==0)return new(ApiResult.Invalid);
        var ops=new MoveItem[p.Moves.Length];
        for(int i=0;i<ops.Length;i++){
            var move=p.Moves[i];
            if(move?.From==null || move.ToParent==null || string.IsNullOrEmpty(move.ToParent.Id) || !ValidRev(move.From.Rev) || !ItemId(move.From.Id) || !PathNames.IsSingleSegment(move.Name) || move.From.Id==move.ToParent.Id)return new(ApiResult.Invalid);
            var from=FilePath(move.From.Path);var parent=BrowsePath(move.ToParent.Path);var to=FilePath(PathNames.Child(move.ToParent.Path,move.Name));
            if(from==to || PathNames.RelativeUnderDropboxRoot(from,to)!=null)return new(ApiResult.Invalid);
            ops[i]=new(from,to,move.From.Id,files.DestinationNamespace(parent,move.ToParent.Id));
        }
        // Refuse before hop one if the route cannot bind the selected destination parent.
        bool ok=true;
        for(int start=0,end;start<ops.Length;start=end) {
            bool bound=ops[start].DestinationNamespace!=null;
            for(end=start+1; end<ops.Length && (ops[end].DestinationNamespace!=null)==bound; end++) { }
            var group=ops[start..end];
            if(group[0].DestinationNamespace!=null)foreach(var chunk in group.Chunk(files.RelocateMaximum(p.Copy==true)))ok &= (await Batch(chunk,x=>x.FromPath[1..],(moves,token)=>files.Relocate(moves,p.Copy==true,token),send,ct)).IsOk();
            else {ok=false;foreach(var x in group)await send(new ItemOutcome(x.FromPath[1..],ApiResult.Failed,Text.Get(TextKey.FilesDestinationUnbound)));}
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private static async Task<ApiResult> Batch<T>(T[] ops,Func<T,string> path,Func<IReadOnlyList<T>,CancellationToken,Task<IReadOnlyList<WriteResult>>> submit,Func<object?,Task> send,CancellationToken ct){
        if(ct.IsCancellationRequested){foreach(var x in ops)await send(new ItemOutcome(path(x),"cancelled"));return new(ApiResult.Partial);}
        IReadOnlyList<WriteResult> results;
        try {results=await submit(ops,ct);} catch(OperationCanceledException) when(ct.IsCancellationRequested){results=[];}
        bool ok=true;
        for(int i=0;i<ops.Length;i++){
            var result=results.Count==ops.Length?Settled(path(ops[i]),results[i]):new ItemOutcome(path(ops[i]),ApiResult.Unknown);
            await send(result);ok &= result.Status==ApiResult.Ok;
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
}
