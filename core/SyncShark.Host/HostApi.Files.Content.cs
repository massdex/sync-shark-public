using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
namespace SyncShark.Host;

public sealed partial class HostApi
{
    private async Task<ApiResult> PreviewFile(ItemPreview p,Func<object?,Task> send,CancellationToken ct){
        var account=AccountFiles(p.Account,ct);var path=FilePath(p.Path);var kind=FilePreview.Kind(path);
        if(kind==null)return new(ApiResult.Unsupported);
        if(kind=="video")return new(ApiResult.Ok,new PreviewResult(kind,await account.Files.VideoLink(path,ct)));
        await using var stream=await account.Preview(path,kind=="pdf",ct);
        int envelope=ApiWire.Frame(PipeFrame.Output,new PreviewChunk([])).Length;
        const int encodedBlock=4, rawBlock=3; // RFC 4648: four base64 characters encode three bytes.
        var payload=(PipeFrame.MaximumPayload-envelope)/encodedBlock*rawBlock;
        var bytes=new byte[payload];
        int read;while((read=await stream.ReadAsync(bytes,ct))>0)await send(new PreviewChunk(bytes[..read]));
        return new(ApiResult.Ok,new PreviewResult("pdf"));
    }
    private Task<ApiResult> DownloadFiles(ItemDownload p,Func<object?,Task> send,CancellationToken ct){
        var account=AccountFiles(p.Account,ct);
        if(!ValidVersions(p.Items) || !Path.IsPathFullyQualified(p.Target))return Task.FromResult(new ApiResult(ApiResult.Invalid));
#if WINDOWS
        return Each(p.Items,x=>x.Path,async(x,token)=>new(x.Path,ApiResult.Ok,Value:await account.Download(FilePath(x.Path),x.Rev,p.Target,token)),send,ct);
#else
        return Task.FromResult(new ApiResult(ApiResult.Unsupported));
#endif
    }
    private async Task<ApiResult> UploadFiles(ItemUpload p,Func<object?,Task> send,CancellationToken ct){
        var account=AccountFiles(p.Account,ct);
        if(p.Items.Length==0 || p.Items.Any(x=>x==null || !Path.IsPathFullyQualified(x.Source) || !ValidRev(x.IfRev) || FilePath(x.To).Length<2))return new(ApiResult.Invalid);
#if WINDOWS
        bool ok=true; Exception? delivery=null;
        foreach(var x in p.Items){
            try {ct.ThrowIfCancellationRequested();await account.Upload(x.Source,FilePath(x.To),x.IfRev,async(source,to,write)=>{
                var f=write.Facts;var value=f==null?null:new ItemMetadata(to[1..],f.Id,f.Rev,f.IsFolder,f.Size,f.Modified,f.Hash);
                var outcome=Settled(source,write,value) with {Destination=to[1..]};ok &= outcome.IsOk();
                try { await send(outcome); } catch(Exception error) { delivery = error; throw; }
            },ct);}
            catch(OperationCanceledException) when(delivery == null && ct.IsCancellationRequested){ok=false;await send(new ItemOutcome(x.Source,ApiResult.Cancelled,Destination:x.To));}
            catch(Exception e) when(e != delivery && e is not OutOfMemoryException){ok=false;await send(new ItemOutcome(x.Source,ApiResult.Failed,e.Message,Destination:x.To));}
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
#else
        await Task.CompletedTask;return new(ApiResult.Unsupported);
#endif
    }
}
