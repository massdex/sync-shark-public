using System.Text.Json;
using static SyncShark.Dropbox.DropboxProtocol;
namespace SyncShark.Dropbox;

public sealed partial class DropboxProvider
{
    /// <summary>Creates an account-scoped provider for file browser operations.</summary>
    public DropboxProvider ForFiles() {
        var files=scope.ForFiles();
        return new(files,new Dispatcher(files));
    }
    /// <summary>Maximum number of entries accepted by the Dropbox batch delete route.</summary>
    public int DeleteMaximum=>Routes.MaxEntries(DeleteBatch);
    /// <summary>Maximum entries accepted by the selected Dropbox relocation route.</summary>
    public int RelocateMaximum(bool copy)=>Routes.MaxEntries(copy?CopyBatch:MoveBatch);
    // The documented child address is ns:<namespace>/<leaf>, not id:<ordinary folder>/<leaf>.
    /// <summary>Returns the namespace identifier for a namespace-root destination.</summary>
    public string? DestinationNamespace(string path,string id) => path.Length==0 && scope.RootId.Length>3 && id==scope.RootId ? id : null;
    /// <summary>Submits a Dropbox move or copy batch.</summary>
    public Task<IReadOnlyList<WriteResult>> Relocate(IReadOnlyList<MoveItem> moves,bool copy,CancellationToken ct) => dispatcher.Moves(moves,ct,copy);
    /// <summary>Reads available revisions and deletion state for a Dropbox path.</summary>
    public Task<RevisionList> Revisions(string path,CancellationToken ct) => DeletedHistory.List(scope,path,ct);
    /// <summary>Restores a file revision through Dropbox.</summary>
    public Task<WriteResult> Restore(string path,string? rev,CancellationToken ct) => DeletedHistory.RestoreFile(scope,path,rev,ct);
    /// <summary>Opens the Dropbox preview or folder archive stream.</summary>
    public Task<(Stream Body,long? Size)> Content(string path,bool zip,CancellationToken ct) => scope.ContentAsync(zip ? DownloadZip : GetPreview,path,null,ct);
    /// <summary>Returns a temporary Dropbox URL for playback.</summary>
    public async Task<string> VideoLink(string path,CancellationToken ct) {
        var reply=await scope.CallJsonAsync(TemporaryLink,JsonSerializer.Serialize(new {path}),ct);
        return HttpsLink(reply,"link");
    }

    // Copy link is addressed by path; an item that takes this name can receive the link instead.
    /// <summary>Obtains a Dropbox sharing link or its provider failure.</summary>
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
