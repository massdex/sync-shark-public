using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;

namespace SyncShark.Host;

/// <summary>Reads a connected account: its folders, searches, changes and thumbnails, and the form of its paths and facts.</summary>
internal sealed class AccountBrowser(Host host, Commands commands)
{
    internal async Task<(IRemoteReader Reader, IRemoteWriter Writer, IAccountFiles? Files)> Provider(string id,CancellationToken ct) {
        if(!commands.Connections.Read(commands.ProductRoot).Contains(id,StringComparer.Ordinal)) throw new KeyNotFoundException(Text.Get(TextKey.AccountMissing));
        return await host.Providers.ProviderAsync(id,ct);
    }
    internal async Task<IRemoteBrowser> Browser(string id,CancellationToken ct) => (IRemoteBrowser)(await Provider(id,ct)).Reader;
    // The account root is the empty path; Dropbox writes every other path from a leading separator.
    internal static string BrowsePath(string path) => path.Length == 0 ? "" : FilePath(path);
    internal static string FilePath(string path) => RelativePaths.IsRespelled(path) ? throw new ArgumentException(Text.Get(TextKey.FailNameForbidden)) : PathNames.RootedDropboxPath("",PathNames.NormalizeInventoryPath(path));
    internal static string AccountPath(string dropboxPath) => dropboxPath.TrimStart('/');
    // Dropbox leaves both out for a folder and may leave them out for a file.
    internal static (long? Size,long? Modified) Known(RemoteFacts f) => (f.IsFolder || f.Size < 0 ? null : f.Size,f.Modified == 0 ? null : f.Modified);
    internal async Task<ApiResult> Search(ItemSearch p,Func<object?,Task> send,CancellationToken ct) => string.IsNullOrWhiteSpace(p.Query)
        ? new(ApiResult.Invalid) : await Pages((await Browser(p.Account,ct)).Search(BrowsePath(p.Path),p.Query.Trim(),ct),send,true,ct);
    internal async Task<ApiResult> Changes(FolderChanges p,Func<object?,Task> send,CancellationToken ct) {
        if(string.IsNullOrWhiteSpace(p.Cursor)) return new(ApiResult.Invalid);
        var browser=await Browser(p.Account,ct);
        bool changed;
        TimeSpan? backoff;
        try { (changed,backoff)=await browser.Poll(p.Cursor,ct); }
        catch(ListingCursorResetException) { return new(ApiResult.Stale); } // Dropbox reset the cursor: only a fresh listing can continue
        return changed ? await Pages(browser.Changes(p.Cursor,ct),send,false,ct,backoff:backoff) : new(ApiResult.Ok,new FolderCursor(p.Cursor,backoff?.TotalSeconds));
    }
    internal static async Task<ApiResult> Pages(IAsyncEnumerable<RemotePage> pages,Func<object?,Task> send,bool search,CancellationToken ct,string? missingStatus=null,TimeSpan? backoff=null) {
        var buffer=new FolderChildPage(true,send);
        string? cursor=null;
        try {
            await foreach(var page in pages.WithCancellation(ct)) {
                foreach(var child in page.Entries) {
                    var f=child.Facts;
                    var (size,modified)=f==null ? default : Known(f);
                    var name=PathNames.Name(child.Path);
                    var file=f is {IsFolder:false};
                    await buffer.Add(new(name,f?.IsFolder==true,size,modified,
                        search?AccountPath(PathNames.Parent(child.Path)):null,f==null?true:null,Id:f?.Id,Rev:f?.Rev,
                        Preview:file && FilePreview.Kind(name)!=null,Thumbnail:file && FileThumbnail.CanRead(name)));
                }
                await buffer.Flush();
                cursor=page.Cursor;
            }
            return new(ApiResult.Ok,new FolderCursor(search?null:cursor,backoff?.TotalSeconds));
        } catch(FileNotFoundException) when(missingStatus!=null && cursor==null && !buffer.Emitted) { return new(missingStatus,missingStatus==ApiResult.Ok ? new FolderCursor(null) : null); }
        catch(ListingCursorResetException) { return new(missingStatus==ApiResult.Absent && (cursor!=null || buffer.Emitted) ? ApiResult.Partial : ApiResult.Stale); } // Dropbox reset the cursor mid-read: only a fresh listing can continue
        catch(Exception e) when(e is not (OperationCanceledException or OutOfMemoryException)) { return new(buffer.Emitted || cursor!=null ? ApiResult.Partial : ApiResult.Failed,Reason:RunLog.FailureTag(e),Refusal:HostDispatch.Sentence(e) ?? TextKey.RequestFailed); }
    }
    internal async Task<ApiResult> Thumbnails(ItemThumbnails p,Func<object?,Task> send,CancellationToken ct) {
        if(p.Paths.Length==0 || p.Paths.Any(string.IsNullOrWhiteSpace)) return new(ApiResult.Invalid);
        var images=await (await Browser(p.Account,ct)).Thumbnails(p.Paths.Select(BrowsePath).ToArray(),DropboxSize(p.Size),ct);
        for (int i = 0; i < images.Length; i++) {
            ct.ThrowIfCancellationRequested();
            await send(new Thumbnail(p.Paths[i], images[i]));
        }
        return new(ApiResult.Ok);
    }
    private static string DropboxSize(ThumbnailSize size) => size switch {
        ThumbnailSize.List => FileThumbnail.List,
        ThumbnailSize.Grid => FileThumbnail.Grid,
        _ => throw new ArgumentOutOfRangeException(nameof(size))
    };
}
