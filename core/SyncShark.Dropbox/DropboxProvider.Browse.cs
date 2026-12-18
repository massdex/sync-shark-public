using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SyncShark.Dropbox;

public sealed partial class DropboxProvider
{
    public IAsyncEnumerable<RemotePage> Children(string path, bool deleted, CancellationToken ct) => DropboxListing.List(scope,path,deleted,ct,recursive:false,retryFeed:false);
    public Task<(bool Changes, TimeSpan? Backoff)> Poll(string cursor,CancellationToken ct) => scope.LongpollAsync(cursor,ct,retryFeed:false);
    public async IAsyncEnumerable<RemotePage> Changes(string cursor,[EnumeratorCancellation] CancellationToken ct) {
        RemotePage page;
        do { page=await DropboxListing.Continue(scope,cursor,ct,retryFeed:false); yield return page; cursor=page.Cursor; } while(page.HasMore);
    }
    public async IAsyncEnumerable<RemotePage> Search(string path,string query,[EnumeratorCancellation] CancellationToken ct) {
        var options=new Dictionary<string,object>{{"file_status","active"},{"filename_only",false},{"max_results",Routes.MaxEntries(DropboxProtocol.Search)}};
        if(path.Length>0) options.Add("path",path);
        var result=await scope.CallJsonAsync(DropboxProtocol.Search,JsonSerializer.Serialize(new {query,options}),ct);
        while(true) {
            var entries=result.GetProperty("matches").EnumerateArray().Select(m=>DropboxEntries.Parse(m.GetProperty(DropboxProtocol.Metadata).GetProperty(DropboxProtocol.Metadata))).ToArray();
            bool more=result.GetProperty(DropboxProtocol.HasMore).GetBoolean();
            string cursor=more?DropboxEntries.Required(result,DropboxProtocol.Cursor):string.Empty;
            yield return new(entries,cursor,more);
            if(!more) yield break;
            result=await scope.CallJsonAsync(DropboxProtocol.SearchContinue,JsonSerializer.Serialize(new {cursor}),ct);
        }
    }
    public async Task<string?[]> Thumbnails(string[] paths,string size,CancellationToken ct) {
        var images=new string?[paths.Length];
        foreach(var indexes in Enumerable.Range(0,paths.Length).Where(i=>FileThumbnail.CanRead(paths[i])).Chunk(Routes.MaxEntries(DropboxProtocol.Thumbnails))) {
            var entries=indexes.Select(i=>new {path=paths[i],format="jpeg",size,mode="bestfit"});
            var result=await scope.CallJsonAsync(DropboxProtocol.Thumbnails,JsonSerializer.Serialize(new {entries}),ct);
            var replies=result.GetProperty(DropboxProtocol.Entries);
            if(replies.GetArrayLength()!=indexes.Length) throw new InvalidDataException();
            for(int i=0;i<indexes.Length;i++) if(replies[i].GetProperty(DropboxProtocol.Tag).GetString()==DropboxProtocol.TagSuccess) images[indexes[i]]=replies[i].GetProperty("thumbnail").GetString();
        }
        return images;
    }
}
