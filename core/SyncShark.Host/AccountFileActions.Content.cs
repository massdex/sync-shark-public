using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;
namespace SyncShark.Host;

internal sealed partial class AccountFileActions
{
    internal async Task<ApiResult> Preview(ItemPreview p,Func<object?,Task> send,CancellationToken ct){
        var account=await Account(p.Account,ct);
        var path=AccountBrowser.FilePath(p.Path);
        var kind=FilePreview.Kind(path);
        if(kind==null)return new(ApiResult.Unsupported);
        if(kind==PreviewResult.Video)return new(ApiResult.Ok,new PreviewResult(kind,await account.Files.VideoLink(path,ct)));
        await using var stream=await account.Preview(path,kind==PreviewResult.Pdf,ct);
        int envelope=ApiWire.Frame(PipeFrame.Output,new PreviewChunk([])).Length;
        const int encodedBlock=4, rawBlock=3; // RFC 4648: four base64 characters encode three bytes.
        var payload=(PipeFrame.MaximumPayload-envelope)/encodedBlock*rawBlock;
        var bytes=new byte[payload];
        int read;
        while((read=await stream.ReadAsync(bytes,ct))>0)await send(new PreviewChunk(bytes[..read]));
        return new(ApiResult.Ok,new PreviewResult(PreviewResult.Pdf));
    }
    internal async Task<ApiResult> Download(ItemDownload p,Func<object?,Task> send,CancellationToken ct){
        var account=await Account(p.Account,ct);
        if(!ValidVersions(p.Items) || !Path.IsPathFullyQualified(p.Target))return Incomplete;
#if WINDOWS
        return await Each(p.Items,x=>x.Path,async(x,token)=>new(x.Path,ApiResult.Ok,Value:await account.Download(AccountBrowser.FilePath(x.Path),x.Rev,p.Target,token)),send,ct);
#else
        return new(ApiResult.Unsupported);
#endif
    }
    internal async Task<ApiResult> Upload(ItemUpload p,Func<object?,Task> send,CancellationToken ct){
        var account=await Account(p.Account,ct);
        if(p.Items.Length==0 || p.Items.Any(x=>x==null || !Path.IsPathFullyQualified(x.Source) || !ValidRev(x.IfRev) || AccountBrowser.FilePath(x.To).Length<2))return Incomplete;
#if WINDOWS
        bool ok=true;
        Exception? delivery=null;
        foreach(var x in p.Items){
            try {
                ct.ThrowIfCancellationRequested();
                await account.Upload(x.Source,AccountBrowser.FilePath(x.To),x.IfRev,async(source,to,write)=>{
                    var destination=AccountBrowser.AccountPath(to);
                    var value=write.Facts is {} f ? Details(destination,f) : null;
                    var outcome=Settled(source,write,value,destination) with {Destination=destination};
                    ok &= outcome.IsOk();
                    try { await send(outcome); }
                    catch(Exception error) {
                        delivery = error;
                        throw;
                    }
                },e=>LogFiles.Report(nameof(AccountFileActions),e),ct);
            }
            catch(OperationCanceledException) when(delivery == null && ct.IsCancellationRequested){
                ok=false;
                await send(new ItemOutcome(x.Source,ApiResult.Cancelled,Destination:x.To));
            }
            catch(Exception e) when(e != delivery && e is not OutOfMemoryException){
                ok=false;
                await send(new ItemOutcome(x.Source,ApiResult.Failed,LogFiles.Report(nameof(AccountFileActions),e),Destination:x.To));
            }
        }
        return new(ok?ApiResult.Ok:ApiResult.Partial);
#else
        await Task.CompletedTask;return new(ApiResult.Unsupported);
#endif
    }
}
