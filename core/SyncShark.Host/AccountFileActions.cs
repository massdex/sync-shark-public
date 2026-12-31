using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

/// <summary>Acts on the items of a connected account: reads, moves, deletes, links, versions and file content.</summary>
internal sealed partial class AccountFileActions(Host host, AccountBrowser browser)
{
    private static readonly ApiResult Incomplete=new(ApiResult.Invalid,Refusal:TextKey.FilesMoveIncomplete);
    internal async Task<SyncShark.Core.Act.AccountActions> Account(string id,CancellationToken ct) {
        var (reader,writer,files)=await browser.Provider(id,ct);
        return new(reader,writer,files);
    }
    /// <summary>The account's file operations, or null when its provider has none.</summary>
    internal async Task<IAccountFiles?> Files(string id,CancellationToken ct) => (await browser.Provider(id,ct)).Files;
    internal async Task<ApiResult> Revisions(ItemRevisions p,CancellationToken ct) =>
        new(ApiResult.Ok,await (await Account(p.Account,ct)).Files.Revisions(AccountBrowser.FilePath(p.Path),ct));
    private static bool ItemId(string? id) => id is { Length: >3 } && id.StartsWith("id:",StringComparison.Ordinal)
        && !id.AsSpan(3).ContainsAny('/', '\\') && !id.Any(char.IsControl);

    internal async Task<ApiResult> Stat(ItemStat request,CancellationToken ct)
    {
        if ((request.Id == null) == (request.Path == null) || request.Id != null && !ItemId(request.Id)) return new(ApiResult.Invalid);
        var reader=await Account(request.Account,ct);
        if (request.Path == "") {
            var root=await reader.Root(ct);
            return new(ApiResult.Ok,new ItemMetadata("",root.FolderId,null,true,null,null,null));
        }
        var seen=await reader.Stat(request.Id ?? AccountBrowser.BrowsePath(request.Path!),ct);
        if (seen.Facts is not {} f) return new(ApiResult.Absent);
        if (string.IsNullOrEmpty(f.Id)) return new(ApiResult.Unreadable);
        return new(ApiResult.Ok,Details(AccountBrowser.AccountPath(seen.Path),f));
    }
    private static ItemMetadata Details(string path,RemoteFacts f)
    {
        var (size,modified)=AccountBrowser.Known(f);
        return new(path,f.Id,f.Rev,f.IsFolder,size,modified,f.Hash);
    }
    private static bool ValidRev(string? rev)=>rev==null || PathNames.IsSingleSegment(rev) && !rev.Any(char.IsControl);
    private static ItemOutcome Settled(string path,WriteResult w,object? value=null,string? to=null)=>w.Outcome switch {
        Outcome.Transient when w==WriteResult.Cancelled=>new(path,ApiResult.Cancelled),
        Outcome.Done=>new(path,ApiResult.Ok,Value:value), Outcome.Lost=>new(path,ApiResult.Unknown,Said(path,w)),
        _=>new(path,ApiResult.Failed,Said(path,w,to)) };
    // The provider names its reason by a key, with its own detail after a tab; the user reads the key's sentence and the log keeps both.
    // A sentence of ours passes as it is. A taken or refused name is the one at the destination.
    private static string? Said(string path,WriteResult w,string? to=null) {
        if(!EnumNames.TryExact<TextKey>(SavedNotice.Read(w.Error).Reason,out var key)) return w.Error;
        LogFiles.Result(nameof(AccountFileActions),w.Outcome.ToString(),detail:w.Error!);
        key=w.Outcome==Outcome.Lost ? TextKey.RequestFailed : key==TextKey.FailChanged ? TextKey.FilesItemChanged : key;
        return Text.Get(key,(TextArg.Path,to!=null && key is TextKey.ClashNameTaken or TextKey.FailDropboxNameRejected ? to : Presentation.FileJob.Shown(path,to)),(TextArg.Message,""),(TextArg.Seconds,Math.Ceiling(w.Wait?.TotalSeconds ?? 0).ToString(System.Globalization.CultureInfo.CurrentCulture))).TrimEnd();
    }

    private static ItemOutcome Ended(string path,Exception e,CancellationToken ct) {
        if(e is OperationCanceledException && ct.IsCancellationRequested)return new(path,ApiResult.Cancelled);
        var reason=LogFiles.Report(nameof(AccountFileActions),e);
        // The text of a refused request names its route and HTTP status; only the log keeps it.
        return new(path,ApiResult.Failed,e is RefusedReadException ? Text.Get(TextKey.RequestFailed) : reason);
    }
    private static async Task<ApiResult> Each<T>(T[] items,Func<T,string> path,Func<T,CancellationToken,Task<ItemOutcome>> action,Func<object?,Task> send,CancellationToken ct) {
        if(items.Length==0)return Incomplete;
        bool ok=true;
        foreach(var item in items){
            ItemOutcome outcome;
            try {
                ct.ThrowIfCancellationRequested();
                outcome=await action(item,ct);
            }
            catch(Exception e) when(e is not OutOfMemoryException){outcome=Ended(path(item),e,ct);}
            await send(outcome);
            ok &= outcome.IsOk();
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    internal async Task<ApiResult> Link(ItemLink p,Func<object?,Task> send,CancellationToken ct){
        var files=(await Account(p.Account,ct)).Files;
        var paths=p.Paths.Select(AccountBrowser.FilePath).ToArray();
        return await Each(paths,AccountBrowser.AccountPath,async(path,token)=>{
            var (url,err)=await files.Link(path,token);
            return err!=null?Settled(AccountBrowser.AccountPath(path),err):new(AccountBrowser.AccountPath(path),ApiResult.Ok,Value:url);
        },send,ct);
    }
    internal async Task<ApiResult> Restore(ItemRestore p,Func<object?,Task> send,CancellationToken ct){
        var files=(await Account(p.Account,ct)).Files;
        if(!ValidVersions(p.Items))return Incomplete;
        return await Each(p.Items,x=>x.Path,async(x,token)=>Settled(x.Path,await files.Restore(AccountBrowser.FilePath(x.Path),x.Rev,token)),send,ct);
    }
    private static bool ValidVersions(VersionItem[] items)=>items.Length!=0 && items.All(x=>x!=null && ValidRev(x.Rev) && AccountBrowser.FilePath(x.Path).Length>1);
    internal async Task<ApiResult> Delete(ItemDelete p,Func<object?,Task> send,CancellationToken ct){
        var writer=await Account(p.Account,ct);
        if(p.Items.Length==0 || p.Items.Any(x=>x==null || !ItemId(x.Id) || !ValidRev(x.Rev)) || p.OnlyEmpty && p.Items.Length!=1)return Incomplete;
        bool kept=false;
        // Dropbox deletes a folder by its ID and with its contents, so this is asked after the last wait, of that folder where it is then.
        async Task<bool> StillEmpty(CancellationToken token){
            if((await writer.Stat(p.Items[0].Id,token)) is not { Facts.IsFolder:true } folder)return false;
            await foreach(var page in (await browser.Browser(p.Account,token)).Children(folder.Path,false,token)){
                kept=page.Entries.Count!=0;
                if(kept)break;
            }
            return !kept;
        }
        async Task<IReadOnlyList<WriteResult>> Submit(IReadOnlyList<DeleteItem> group,CancellationToken token){
            var results=await writer.Delete(group,token);
            if(!kept)return results;
            return [new(Outcome.Permanent,null,nameof(TextKey.InfoFolderKept),null)];
        }
        var ops=p.Items.Select(x=>new DeleteItem(AccountBrowser.FilePath(x.Path),x.Rev,x.Id,p.OnlyEmpty ? StillEmpty : null)).ToArray();
        // While the deletion waits, another device can move the folder, and its ID would lead there. A no stops the whole call, so each item has its own.
        async Task<ItemOutcome> Folder(DeleteItem x,CancellationToken token){
            bool file=false;
            async Task<bool> StillThere(CancellationToken last){
                var seen=await writer.Stat(x.Id!,last);
                file=seen.Facts is { IsFolder:false };
                return seen.Facts is { IsFolder:true } && PathNames.Same(seen.Path,x.RemotePath);
            }
            var results=await writer.Delete([x with { Confirm=StillThere }],token);
            var path=AccountBrowser.AccountPath(x.RemotePath);
            return file ? new(path,ApiResult.Failed,Text.Get(TextKey.FilesDeleteNeedsVersion,(TextArg.Path,path))) : Settled(path,results.Single());
        }
        var folders=ops.Where(x=>x.ParentRev==null && !p.OnlyEmpty).ToArray();
        bool ok=true;
        foreach(var group in ops.Where(x=>x.ParentRev!=null || p.OnlyEmpty).Chunk(writer.Files.DeleteMaximum))ok &= (await Batch(group,x=>AccountBrowser.AccountPath(x.RemotePath),Submit,send,ct)).IsOk();
        if(folders.Length!=0)ok &= (await Each(folders,x=>AccountBrowser.AccountPath(x.RemotePath),Folder,send,ct)).IsOk();
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    // One function: the items keep their order, and each group with one destination is resolved, sent and answered item by item before the next one starts.
    internal async Task<ApiResult> Move(ItemMove p,Func<object?,Task> send,CancellationToken ct){
        var account=await Account(p.Account,ct);
        var files=account.Files;
        if(p.Moves.Length==0)return Incomplete;
        var ops=new MoveItem[p.Moves.Length];
        for(int i=0;i<ops.Length;i++){
            var move=p.Moves[i];
            if(move?.From==null || move.ToParent==null || string.IsNullOrEmpty(move.ToParent.Id) || !ValidRev(move.From.Rev) || !ItemId(move.From.Id) || !PathNames.IsSingleSegment(move.Name))return Incomplete;
            if(move.From.Id==move.ToParent.Id)return new(ApiResult.Invalid,Refusal:TextKey.FilesIntoItself);
            ops[i]=new(AccountBrowser.FilePath(move.From.Path),AccountBrowser.FilePath(PathNames.Child(move.ToParent.Path,move.Name)),move.From.Id);
        }
        bool ok=true,copy=p.Copy==true;
        int maximum=files.RelocateMaximum(copy);
        for(int start=0,end;start<ops.Length;start=end) {
            var parent=p.Moves[start].ToParent;
            for(end=start+1;end<ops.Length && end-start<maximum && p.Moves[end].ToParent==parent;end++) { }
            var group=ops[start..end];
            var ns=files.DestinationNamespace(parent.Path,parent.Id);
            string? path=ns!=null ? "" : null;
            try {
                ct.ThrowIfCancellationRequested();
                if(parent.Path.Length!=0 && ItemId(parent.Id)) {
                    var seen=await account.Stat(parent.Id,ct);
                    if(seen.Facts is { IsFolder:true } && !RelativePaths.IsRespelled(seen.Path))path=seen.Path;
                }
            }
            catch(Exception e) when(e is not OutOfMemoryException) {
                ok=false;
                var ended=Ended("",e,ct);
                foreach(var x in group)await send(ended with { Path=AccountBrowser.AccountPath(x.FromPath) });
                continue;
            }
            if(path==null){
                ok=false;
                foreach(var x in group)await send(new ItemOutcome(AccountBrowser.AccountPath(x.FromPath),ApiResult.Failed,Text.Get(TextKey.FilesDestinationUnbound)));
                continue;
            }
            // A same-named folder can replace the resolved parent between this lookup and the move.
            var moves=new List<MoveItem>(group.Length);
            foreach(var item in group){
                var to=PathNames.RootedDropboxPath(path,PathNames.Name(item.ToPath));
                if(item.FromPath==to || PathNames.RelativeUnderDropboxRoot(item.FromPath,to)!=null){
                    ok=false;
                    await send(new ItemOutcome(AccountBrowser.AccountPath(item.FromPath),ApiResult.Failed,Text.Get(TextKey.FilesIntoItself)));
                } else moves.Add(item with { ToPath=to,DestinationNamespace=ns });
            }
            if(moves.Count!=0) ok &= (await Batch(moves.ToArray(),x=>AccountBrowser.AccountPath(x.FromPath),(batch,token)=>files.Relocate(batch,copy,token),send,ct,x=>AccountBrowser.AccountPath(x.ToPath))).IsOk();
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
    private static async Task<ApiResult> Batch<T>(T[] ops,Func<T,string> path,Func<IReadOnlyList<T>,CancellationToken,Task<IReadOnlyList<WriteResult>>> submit,Func<object?,Task> send,CancellationToken ct,Func<T,string>? to=null){
        if(ct.IsCancellationRequested){
            foreach(var x in ops)await send(new ItemOutcome(path(x),ApiResult.Cancelled));
            return new(ApiResult.Partial);
        }
        IReadOnlyList<WriteResult> results;
        try {results=await submit(ops,ct);}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){results=[];}
        bool ok=true;
        Exception? delivery = null;
        for(int i=0;i<ops.Length;i++){
            var result=results.Count==ops.Length?Settled(path(ops[i]),results[i],to:to?.Invoke(ops[i])):new ItemOutcome(path(ops[i]),ApiResult.Unknown);
            try { await send(result); }
            catch(Exception error) { delivery ??= error; }
            ok &= result.IsOk();
        }
        if (delivery != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(delivery);
        return new(ok?ApiResult.Ok:ApiResult.Partial);
    }
}
