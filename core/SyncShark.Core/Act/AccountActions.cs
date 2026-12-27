using System.Text.Json;

namespace SyncShark.Core.Act;

/// <summary>Account operations use the existing provider without creating any pair or changing its local state.</summary>
public sealed class AccountActions(IRemoteReader reader,IRemoteWriter writer,IAccountFiles? files)
{
    private const long EmptyInputLength = 0;
    private const string FolderArchiveExtension=".zip"; // Dropbox files/download_zip returns a ZIP archive.
    /// <summary>Exposes file operations for this account without enrolling a pair.</summary>
    public IAccountFiles Files=>files ?? throw new InvalidCastException();
    /// <summary>Reads the current metadata for a remote operand.</summary>
    public Task<RemoteSeen> Stat(string operand,CancellationToken ct)=>reader.ReadOneAsync(operand,ct);
    /// <summary>Returns the account root folder and namespace identifiers.</summary>
    public Task<(string FolderId,string NamespaceId)> Root(CancellationToken ct)=>reader.RootIdAsync("",ct);
    /// <summary>Deletes selected remote items and returns each provider result.</summary>
    public Task<IReadOnlyList<WriteResult>> Delete(IReadOnlyList<DeleteItem> items,CancellationToken ct)=>writer.DeleteAsync(items,ct);
    /// <summary>Creates one remote folder.</summary>
    public static async Task<WriteResult> CreateFolderAsync(IRemoteWriter writer,string path,CancellationToken ct) =>
        (await writer.CreateFoldersAsync([path],ct)).Single();
    /// <summary>Opens the file or provider rendition used for a preview.</summary>
    public async Task<Stream> Preview(string path,bool pdf,CancellationToken ct) {
        if(!pdf)return (await Files.Content(path,false,ct)).Body;
        return await reader.DownloadAsync(path,(await Version(path,null,ct)).Rev!,ct);
    }
    private async Task<RemoteFacts> Version(string path,string? rev,CancellationToken ct){
        var seen=await reader.ReadOneAsync(rev==null?path:RemoteFacts.RevisionPrefix+rev,ct);
        if(seen.Facts==null)throw new FileNotFoundException(Text.Get(TextKey.RequestFailed),path);
        if(!PathNames.Same(path,seen.Path) || rev!=null && rev!=seen.Facts.Rev) throw new ChangedUnderneathException(path);
        return seen.Facts;
    }
#if WINDOWS
    /// <summary>Pin selected inputs and publish an output only after the requested operation succeeds.</summary>
    public static async Task<(Outcome Outcome, object? Value)> RouteFiles(string body, string? input, string? output,
        bool download, Func<string,Stream?,long,Stream?,Task<(Outcome Outcome,object? Value)>> call, CancellationToken ct)
    {
        var options = new JsonDocumentOptions { AllowDuplicateProperties = false };
        if (body.StartsWith('@')) {
            var path = PathNames.NormalizeLocalPath(body[1..]);
            using var directory = new DirectoryChain(Path.GetDirectoryName(path)!,SelectedFiles.CheckPickerDirectory);
            await using var file = SelectedFiles.Source(path,out _);
            using var document = await JsonDocument.ParseAsync(file,options,ct);
            body = document.RootElement.GetRawText();
        } else {
            using var document = JsonDocument.Parse(body,options);
            body = document.RootElement.GetRawText();
        }
        if (input != null) input = PathNames.NormalizeLocalPath(input);
        if (output != null) output = PathNames.NormalizeLocalPath(output);
        using var parent = input == null ? null : new DirectoryChain(Path.GetDirectoryName(input)!,SelectedFiles.CheckPickerDirectory);
        long size = EmptyInputLength;
        await using var source = input == null ? null : SelectedFiles.Source(input,out size);
        if (output == null) return await call(body,source,size,null);
        (Outcome Outcome, object? Value)? result = null;
        try {
            var path = await SelectedFiles.Export(Path.GetDirectoryName(output)!,Path.GetFileName(output),async stage => {
                result = await call(body,source,size,download ? stage : null);
                if (result.Value.Outcome != Outcome.Done) throw new InvalidDataException();
                if (!download) await JsonSerializer.SerializeAsync(stage,result.Value.Value,cancellationToken:ct);
                stage.Flush(true);
            },ct);
            return (Outcome.Done, download ? new { path, result = result!.Value.Value } : new { path });
        } catch (Exception ex) when (result.HasValue && ex is not OutOfMemoryException) {
            if (result.Value.Outcome != Outcome.Done) return result.Value;
            // The text of the inner failure is the cause the user reads: our words where we know it, else its own.
            var cause = LocalErrors.Cause(ex,TextKey.DropboxExportFailed);
            throw new ItemFailedException(output,TextKey.DropboxExportFailed,cause == TextKey.DropboxExportFailed ? ex : new ItemFailedException(output,cause,ex));
        }
    }
#endif

    /// <summary>Uploads a local selection and reports the outcome of each write; <paramref name="wording"/> gives the reason of a failed local read.</summary>
    public Task Upload(ISelectedFiles local,string source,string to,string? rev,Func<string,string,WriteResult,Task> outcome,Func<Exception,string> wording,CancellationToken ct)=>SelectedUpload.Run(local,source,to,rev,writer,outcome,wording,ct);
    /// <summary>Exports a file revision or folder archive and returns its local path.</summary>
    public async Task<string> Download(ISelectedFiles local,string path,string? rev,string directory,CancellationToken ct){
        var f=await Version(path,rev,ct);
        var name=PathNames.Name(path);
        if(f.IsFolder){
            if(rev!=null)throw new ArgumentException(Text.Get(TextKey.RequestFailed));
            Stream body;
            long? size;
            try
            {
                (body,size)=await Files.Content(path,true,ct);
            }
            catch(HttpRequestException e)
            {
                throw new ItemFailedException(path,TextKey.FilesZipRefused,e);
            }
            await using var zip=body;
            return await local.Export(directory,name+FolderArchiveExtension,async stage=>{
                await zip.CopyToAsync(stage,ct);
                stage.Flush(true);
                if(size!=null && stage.Length!=size)throw new EndOfStreamException();
            },ct);
        }
        if(string.IsNullOrEmpty(f.Rev) || string.IsNullOrEmpty(f.Hash) || f.Size<0)throw new ItemFailedException(path,TextKey.FailRemoteUnreadable,null);
        await using var stream=await reader.DownloadAsync(path,f.Rev,ct);
        using var hash=reader.NewHash();
        return await local.Export(directory,name,stage=>ContentDigest.VerifyBody(path,f.Size,f.Hash,stream,hash,stage,ct),ct);
    }
}
