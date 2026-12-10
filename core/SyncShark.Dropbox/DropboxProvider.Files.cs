using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;
namespace SyncShark.Dropbox;

public sealed partial class DropboxProvider
{
    public DropboxProvider ForFiles() {
        var files=scope.ForFiles();
        return new(files,new Dispatcher(files));
    }
    public int DeleteMaximum=>Routes.MaxEntries(DeleteBatch);
    public int RelocateMaximum(bool copy)=>Routes.MaxEntries(copy?CopyBatch:MoveBatch);
    // The documented child address is ns:<namespace>/<leaf>, not id:<ordinary folder>/<leaf>.
    public string? DestinationNamespace(string path,string id) => path.Length==0 && scope.RootId.Length>3 && id==scope.RootId ? id : null;
    public Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves,bool copy,CancellationToken ct) => dispatcher.Moves(moves,ct,copy);
    public Task<RevisionList> Revisions(string path,CancellationToken ct) => DeletedHistory.List(scope,path,ct);
    public Task<WriteResult> Restore(string path,string? rev,CancellationToken ct) => DeletedHistory.RestoreFile(scope,path,rev,ct);
    public Task<(Stream Body,long? Size)> Content(string path,bool zip,CancellationToken ct) => scope.ContentAsync(zip ? DownloadZip : GetPreview,path,null,ct);
    public async Task<string> VideoLink(string path,CancellationToken ct) {
        var reply=await scope.CallJsonAsync(TemporaryLink,JsonSerializer.Serialize(new {path}),ct);
        return HttpsLink(reply,"link");
    }

    // Copy link is addressed by path; an item that takes this name can receive the link instead.
    public async Task<(string? Link,WriteResult? Failure)> Link(string path,CancellationToken ct) {
        string? cursor=null;
        do {
            var argument=cursor==null ? JsonSerializer.Serialize(new {path,direct_only=true}) : JsonSerializer.Serialize(new {cursor});
            var page=await scope.CallJsonAsync(ListLinks,argument,ct);
            foreach(var link in page.GetProperty("links").EnumerateArray()) return (HttpsLink(link,"url"),null);
            cursor=page.GetProperty(HasMore).GetBoolean()?DropboxEntries.Required(page,Cursor):null;
        } while(cursor!=null);
        var (reply,failure)=await scope.WriteAsync(CreateLink,JsonSerializer.Serialize(new {path}),null,ct);
        if(failure!=null)return (null,failure);
        try{return (HttpsLink(reply,"url"),null);}catch(InvalidDataException){return (null,DropboxErrors.Unknown);}
    }
    private static string HttpsLink(JsonElement body,string field)=>Uri.TryCreate(DropboxEntries.Required(body,field),UriKind.Absolute,out var link) && link.Scheme==Uri.UriSchemeHttps ? link.AbsoluteUri : throw new InvalidDataException();
}
