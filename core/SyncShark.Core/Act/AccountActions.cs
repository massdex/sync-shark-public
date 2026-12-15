namespace SyncShark.Core.Act;

/// <summary>Account operations use the existing provider without creating any pair or changing its local state.</summary>
public sealed class AccountActions(IRemoteReader reader,IRemoteWriter writer,IAccountFiles? files)
{
    private const string FolderArchiveExtension=".zip"; // Dropbox files/download_zip returns a ZIP archive.
    /// <summary>Exposes file operations for this account without enrolling a pair.</summary>
    public IAccountFiles Files=>files ?? throw new InvalidCastException();
    /// <summary>Reads the current metadata for a remote operand.</summary>
    public Task<RemoteSeen> Stat(string operand,CancellationToken ct)=>reader.ReadOneAsync(operand,ct);
    /// <summary>Returns the account root folder and namespace identifiers.</summary>
    public Task<(string FolderId,string NamespaceId)> Root(CancellationToken ct)=>reader.RootIdAsync("",ct);
    /// <summary>Deletes selected remote items and returns each provider result.</summary>
    public Task<IReadOnlyList<WriteResult>> Delete(IReadOnlyList<DeleteItem> items,CancellationToken ct)=>writer.DeleteAsync(items,ct);
    /// <summary>Opens the file or provider rendition used for a preview.</summary>
    public async Task<Stream> Preview(string path,bool pdf,CancellationToken ct) {
        if(!pdf)return (await Files.Content(path,false,ct)).Body;
        return await reader.DownloadAsync(path,(await Version(path,null,ct)).Rev!,ct);
    }
    private async Task<RemoteFacts> Version(string path,string? rev,CancellationToken ct){
        var seen=await reader.ReadOneAsync(rev==null?path:"rev:"+rev,ct);
        if(seen.Facts==null)throw new FileNotFoundException(null,path);
        if(!PathNames.Same(path,seen.Path) || rev!=null && rev!=seen.Facts.Rev) throw new ChangedUnderneathException(path);
        return seen.Facts;
    }
#if WINDOWS
    /// <summary>Uploads a local selection and reports the outcome of each write.</summary>
    public Task Upload(string source,string to,string? rev,Func<string,string,WriteResult,Task> outcome,CancellationToken ct)=>SelectedFiles.Upload(source,to,rev,writer,outcome,ct);
    /// <summary>Exports a file revision or folder archive and returns its local path.</summary>
    public async Task<string> Download(string path,string? rev,string directory,CancellationToken ct){
        var f=await Version(path,rev,ct);var name=PathNames.Name(path);
        if(f.IsFolder){
            if(rev!=null)throw new ArgumentException(nameof(rev));
            Stream body;long? size;
            try {(body,size)=await Files.Content(path,true,ct);}catch(HttpRequestException e){throw new ItemFailedException(path,TextKey.FilesZipRefused,e);}
            await using var zip=body;
            return await SelectedFiles.Export(directory,name+FolderArchiveExtension,async stage=>{
                await zip.CopyToAsync(stage,ct);stage.Flush(true);
                if(size!=null && stage.Length!=size)throw new EndOfStreamException();
            },ct);
        }
        if(string.IsNullOrEmpty(f.Rev) || string.IsNullOrEmpty(f.Hash) || f.Size<0)throw new ItemFailedException(path,TextKey.FailRemoteUnreadable,null);
        await using var stream=await reader.DownloadAsync(path,f.Rev,ct); using var hash=reader.NewHash();
        return await SelectedFiles.Export(directory,name,stage=>ContentDigest.VerifyBody(path,f.Size,f.Hash,stream,hash,stage,ct),ct);
    }
#endif
}
