using System.Text.Json;
using SyncShark.Cli.Shared.Api;
using SyncShark.DriveMount;

namespace SyncShark.DriveMount.Tests;

/// <summary>Account-scoped Files command boundary, not a second fake Dropbox client.</summary>
internal sealed class DriveFixture : IDisposable
{
    internal readonly DirectoryInfo Root=Directory.CreateTempSubdirectory();
    internal readonly List<(string Method,JsonElement Input)> Calls=[];
    internal readonly List<FailedSaveRow> Notices=[];
    internal readonly Dictionary<string,(string Id,string? Rev,byte[]? Body)> Files=new(StringComparer.OrdinalIgnoreCase);
    internal readonly DriveOperations Ops;
    internal readonly AccountVolume Volume;
    internal string? UploadError,DeleteError;
    internal IOException? KeepError;
    internal Func<Task>? BeforeUpload;
    internal Action? WhileDeleteWaits;
    internal Action? Acknowledge;
    internal Func<ItemOutcome,ItemOutcome>? Report;
    internal string? AfterCommit;
    internal TaskCompletionSource Change=new();
    internal int ListCalls, WatchCalls;
    internal bool FailListing;
    internal bool SingleRowPages;
    private int serial;
    internal DriveFixture() {
        Ops=new("account",Call,Pages,(_,ct)=>{
            WatchCalls++;
            return Change.Task.WaitAsync(ct);
        },()=>SyncShark.Core.Act.DriveImages.NewBody(Root.FullName),save=>{
            if(KeepError!=null) throw KeepError;
            Notices.Add(save);
        });
        Volume=new(Ops,()=>new('X',"Example"),_=>{});
    }
    private static JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value,JsonSerializerOptions.Web);
    private object Facts(string path) {
        if(path.Length==0) return new {path,id="ns:1",isFolder=true};
        var f=Files[path];
        return new {path,id=f.Id,rev=f.Rev,isFolder=f.Body is null,size=f.Rev is null ? null : f.Body?.Length,hash=f.Body is null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f.Body))};
    }
    private async Task<ApiResult> Call(string method,object request,Func<JsonElement,Task>? emit) {
        var input=Json(request);
        Calls.Add((method,input));
        var path="";
        object? value=null;
        string? reason=null;
        var status=ApiResult.Ok;
        if(method=="account.list") return new(ApiResult.Ok,Json(new[]{new {id="account",totalBytes=12u,usedBytes=5u}}));
        if(method=="item.stat") {
            path=input.TryGetProperty("id",out var wanted) ? Files.FirstOrDefault(f=>f.Value.Id==wanted.GetString()).Key : input.GetProperty("path").GetString()!;
            if(path==null) return new(ApiResult.Absent);
            return path.Length==0 || Files.ContainsKey(path) ? new(ApiResult.Ok,Json(Facts(path))) : new(ApiResult.Absent);
        }
        if(method=="item.move") {
            var move=input.GetProperty("moves")[0];
            path=move.GetProperty("from").GetProperty("path").GetString()!;
            var to=PathNames.Child(move.GetProperty("toParent").GetProperty("path").GetString()!,move.GetProperty("name").GetString()!);
            foreach(var (old,row) in Files.Where(k=>PathNames.Same(k.Key,path) || k.Key.StartsWith(path+"/",StringComparison.OrdinalIgnoreCase)).ToArray()) {
                Files.Remove(old);
                Files.Add(to+old[path.Length..],row.Rev is null ? row : (row.Id,(++serial).ToString(),row.Body)); // A move gives a file a new revision.
            }
            await emit!(Json(new ItemOutcome(path,ApiResult.Ok)));
            return new(ApiResult.Ok);
        }
        var item=input.GetProperty("items")[0];
        switch(method) {
            case "item.download":
                path=item.GetProperty("path").GetString()!;
                var target=Path.Combine(input.GetProperty("target").GetString()!,"verified");
                if(item.GetProperty("rev").GetString()!=Files[path].Rev) status=ApiResult.Conflict;
                else {
                    File.WriteAllBytes(target,Files[path].Body!);
                    value=target;
                }
                break;
            case "item.upload":
                path=item.GetProperty("to").GetString()!;
                var rev=item.TryGetProperty("ifRev",out var expected) ? expected.GetString() : null;
                if(BeforeUpload!=null) await BeforeUpload();
                if(UploadError!=null || (Files.TryGetValue(path,out var old) ? old.Rev!=rev : rev!=null)) status=UploadError??ApiResult.Conflict;
                else {
                    Files[path]=(old.Id??Guid.NewGuid().ToString("N"),(++serial).ToString(),File.ReadAllBytes(item.GetProperty("source").GetString()!));
                    value=Facts(path);
                    Acknowledge?.Invoke();
                }
                break;
            case "item.delete":
                path=item.GetProperty("path").GetString()!;
                WhileDeleteWaits?.Invoke();
                if(DeleteError!=null)status=DeleteError;
                else if(Files.FirstOrDefault(f=>f.Value.Id==item.GetProperty("id").GetString()) is not {Key:{} current} chosen || chosen.Value.Rev!=(item.TryGetProperty("rev",out var revision) ? revision.GetString() : null))status=ApiResult.Conflict;
                else if(input.TryGetProperty("onlyEmpty",out var only) && only.GetBoolean() && Files.Keys.Any(k=>PathNames.Same(PathNames.Parent(k),current))) (status,reason)=(ApiResult.Failed,Text.Get(TextKey.InfoFolderKept)); // The host's last question.
                else foreach(var gone in Files.Keys.Where(k=>PathNames.Same(k,current) || k.StartsWith(current+"/",StringComparison.OrdinalIgnoreCase)).ToArray()) Files.Remove(gone); // Dropbox deletes by ID and with the contents.
                break;
            default: throw new InvalidOperationException(method);
        }
        var outcome=new ItemOutcome(method=="item.upload" ? item.GetProperty("source").GetString()! : path,status,reason,Value:value,Destination:method=="item.upload"?path:null);
        await emit!(Json(Report?.Invoke(outcome) ?? outcome));
        return new(method=="item.upload" && AfterCommit!=null ? AfterCommit : status==ApiResult.Ok ? status : ApiResult.Partial);
    }
    private async IAsyncEnumerable<(FolderChild Child,bool PageStart)> Pages(string path,Action<string?> cursor,[System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) {
        await Task.CompletedTask;
        ListCalls++;
        bool first=true;
        foreach(var f in Files.Where(f=>PathNames.Same(PathNames.Parent(f.Key),path)).ToArray()) {
            ct.ThrowIfCancellationRequested();
            yield return (new(PathNames.Name(f.Key),f.Value.Body is null,f.Value.Rev is null ? null : f.Value.Body?.Length,Id:f.Value.Id,Rev:f.Value.Rev),first || SingleRowPages);
            first=false;
        }
        if(FailListing) throw new IOException("incomplete listing");
        cursor("fixture-cursor");
    }
    internal (object Node,object Descriptor) Open(string path,bool writer=false,bool create=false) {
        object n,d;
        int rc=create ? Volume.Create("\\"+path,0,2,0,[],0,out n,out d,out _,out _) : Volume.Open("\\"+path,0,writer?2u:1u,out n,out d,out _,out _);
        Check.Require(rc==0,"Open returned "+rc);
        return (n,d);
    }
    internal void Close((object Node,object Descriptor) h) {
        Volume.Cleanup(h.Node,h.Descriptor,"",0);
        Volume.Close(h.Node,h.Descriptor);
    }
    public void Dispose(){Root.Delete(true);}
}
