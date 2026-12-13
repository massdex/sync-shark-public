using System.Globalization;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Loop;

namespace SyncShark.Host;

public sealed partial class HostApi
{
    private (IRemoteReader Reader, IRemoteWriter Writer) BrowseProvider(string id,CancellationToken ct) {
        var (reader,writer,_) = ConnectedProvider(id,ct);
        return (reader,writer);
    }
    private (IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files) ConnectedProvider(string id,CancellationToken ct) {
        if(!commands.Connections.Read(commands.ProductRoot).Contains(id,StringComparer.Ordinal)) throw new KeyNotFoundException();
        return host.Provider(id,ct);
    }
    private IRemoteBrowser Browser(string id,CancellationToken ct) => (IRemoteBrowser)BrowseProvider(id,ct).Reader;
    private ApiResult CreateLocal(CreateLocalFolder p) => host.LocalFiles is ISelectedFolders folders
        ? new(ApiResult.Ok,CreatedLocalFolder.From(folders.CreateChild(p.LocalParent,p.Name))) : new(ApiResult.Unsupported);
    private ApiResult RenameLocal(RenameLocalFolder p) {
        if(host.LocalFiles is not ISelectedFolders folders) return new(ApiResult.Unsupported);
        folders.RenameChild(p.LocalParent,p.OldName,p.Name,p.Expected.Facts()); return new(ApiResult.Ok);
    }
    private async Task<ApiResult> Create(CreateFolder p,CancellationToken ct) {
        var path=p.DropboxPath();
        var result=await PairLoop.CreateFolderAsync(BrowseProvider(p.Account,ct).Writer,path,ct);
        return result.Outcome switch {
            Outcome.Transient when result == WriteResult.Cancelled => new(ApiResult.Cancelled),
            Outcome.Done => new(ApiResult.Ok,path),
            Outcome.Changed => new(ApiResult.Conflict,Reason:Text.Get(TextKey.ClashNameTaken,(TextArg.Path,path))),
            Outcome.Lost => new(ApiResult.Unknown,Reason:result.Error,Refusal:TextKey.RequestFailed),
            _ => new(ApiResult.Failed,Reason:result.Error,Refusal:TextKey.RequestFailed)
        };
    }
    private static string BrowsePath(string path)=>path.Length==0?"":"/"+PathNames.NormalizeInventoryPath(path);
    private Task<ApiResult> Search(ItemSearch p,Func<object?,Task> send,CancellationToken ct) => string.IsNullOrWhiteSpace(p.Query)
        ? Task.FromResult(new ApiResult(ApiResult.Invalid)) : BrowserPages(Browser(p.Account,ct).Search(BrowsePath(p.Path),p.Query.Trim(),ct),send,true,ct);
    private async Task<ApiResult> Changes(FolderChanges p,Func<object?,Task> send,CancellationToken ct) {
        if(string.IsNullOrWhiteSpace(p.Cursor)) return new(ApiResult.Invalid);
        var browser=Browser(p.Account,ct); bool changed; TimeSpan? backoff;
        try { (changed,backoff)=await browser.Poll(p.Cursor,ct); }
        catch(ListingCursorResetException) { return new(ApiResult.Stale); } // Dropbox reset the cursor: only a fresh listing can continue
        return changed ? await BrowserPages(browser.Changes(p.Cursor,ct),send,false,ct,backoff:backoff) : new(ApiResult.Ok,new FolderCursor(p.Cursor,backoff?.TotalSeconds));
    }
    private static async Task<ApiResult> BrowserPages(IAsyncEnumerable<RemotePage> pages,Func<object?,Task> send,bool search,CancellationToken ct,string? missingStatus=null,TimeSpan? backoff=null) {
        var buffer=new FolderChildPage(true,send); string? cursor=null;
        try {
            await foreach(var page in pages.WithCancellation(ct)) {
                foreach(var child in page.Entries) {
                    var f=child.Facts; await buffer.Add(new(PathNames.Name(child.Path),f?.IsFolder==true,
                        f is {IsFolder:false,Size:>=0}?f.Size:null,f is {IsFolder:false,Modified:not 0}?f.Modified:null,
                        search?PathNames.Parent(child.Path).Trim('/'):null,f==null?true:null,Id:f?.Id,Rev:f?.Rev));
                }
                await buffer.Flush(); cursor=page.Cursor;
            }
            return new(ApiResult.Ok,new FolderCursor(search?null:cursor,backoff?.TotalSeconds));
        } catch(FileNotFoundException) when(missingStatus!=null && cursor==null && !buffer.Emitted) { return new(missingStatus,missingStatus==ApiResult.Ok ? new FolderCursor(null) : null); }
        catch(ListingCursorResetException) { return new(missingStatus==ApiResult.Absent && (cursor!=null || buffer.Emitted) ? ApiResult.Partial : ApiResult.Stale); } // Dropbox reset the cursor mid-read: only a fresh listing can continue
        catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)) { return new(buffer.Emitted || cursor!=null ? ApiResult.Partial : ApiResult.Failed,Reason:RunLog.FailureTag(e),Refusal:TextKey.RequestFailed); }
    }
    private async Task<ApiResult> Thumbnails(ItemThumbnails p,CancellationToken ct) {
        if(p.Paths.Length==0 || p.Size is not (FileThumbnail.List or FileThumbnail.Grid or FileThumbnail.Detail) || p.Paths.Any(string.IsNullOrWhiteSpace)) return new(ApiResult.Invalid);
        var images=await Browser(p.Account,ct).Thumbnails(p.Paths.Select(BrowsePath).ToArray(),p.Size,ct);
        async IAsyncEnumerable<(string,Thumbnail)> Rows() {
            await Task.CompletedTask;
            for(int i=0;i<images.Length;i++) yield return ((i+1).ToString(CultureInfo.InvariantCulture),new(p.Paths[i],images[i]));
        }
        return await Page(Rows(),ct);
    }
}
