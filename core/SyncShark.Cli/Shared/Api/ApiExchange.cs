using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One sequential call on an already authenticated connection, and the typed decode of its reply. Never retries an act.</summary>
public static class ApiExchange
{
    internal static readonly JsonSerializerOptions Reply = new(ApiWire.Json) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };

    /// <summary>The reply value as <typeparamref name="T"/>, or default when there is none or it is another type; malformed JSON throws.</summary>
    public static T? Optional<T>(ApiResult result) =>
        result.Value is JsonElement json ? json.Deserialize<T>(Reply) : result.Value is T value ? value : default;

    /// <summary>The reply value of a successful result as <typeparamref name="T"/>; throws when it cannot be decoded.</summary>
    public static T Required<T>(ApiResult result) where T : class =>
        result.IsOk() && result.Value is JsonElement json && json.Deserialize<T>(Reply) is {} value
            ? value
            : throw new InvalidDataException(result.ShownReason() ?? result.Status);

    /// <summary>Sends a typed host request and forwards progress pages until the final result arrives.</summary>
    public static async Task<ApiResult> Send<T>(Stream pipe,string method,T input,string? instance,CancellationToken ct,Func<JsonElement,Task>? progress = null) {
        if(input is IFileSelection selection && selection.Count>0) {
            bool ok=true;var values=progress==null?new List<ItemOutcome>():null;
            async Task Output(JsonElement json){if(progress!=null)await progress(json);else values!.Add(json.Deserialize<ItemOutcome>(Reply)??throw new JsonException());}
            int at=0,window=1;
            for(;at<selection.Count && !ct.IsCancellationRequested;) {
                int count=Math.Min(window,selection.Count-at);byte[] Encode(int n)=>ApiWire.CallFrame(method,(object)selection.Slice(at,n),instance);
                var frame=Encode(count);
                while(frame.Length-1>PipeFrame.MaximumPayload){if(count==1)return new(ApiResult.Invalid);count=(count+1)/2;frame=Encode(count);}
                while(count<selection.Count-at){int n=count+Math.Min(count,selection.Count-at-count);var larger=Encode(n);
                    if(larger.Length-1>PipeFrame.MaximumPayload)break;frame=larger;count=n;}
                window=count;
                if(ct.IsCancellationRequested)break;
                var result=await Exchange(pipe,input,frame,ct,Output,true);
                at+=count;ok &= result.IsOk();
                if(result.Status==ApiResult.Unknown){
                    for(;at<selection.Count;at++)await Output(JsonSerializer.SerializeToElement(new ItemOutcome(selection.PathAt(at),ApiResult.Cancelled),ApiWire.Json));
                    return result with {Value=values};
                } // Unsent calls cannot have changed anything.
                if(!result.IsOk() && result.Status!=ApiResult.Partial)return result;
            }
            for(;at<selection.Count;at++){ok=false;await Output(JsonSerializer.SerializeToElement(new ItemOutcome(selection.PathAt(at),ApiResult.Cancelled),ApiWire.Json));}
            return new(ok?ApiResult.Ok:ApiResult.Partial,values);
        }
        return await Exchange(pipe,input,ApiWire.CallFrame(method,input,instance),ct,progress,false);
    }
    private static async Task<ApiResult> Exchange<T>(Stream pipe,T input,byte[] frame,CancellationToken ct,Func<JsonElement,Task>? progress,bool cancellable) {
        PipeFrame.Validate(frame); ct.ThrowIfCancellationRequested();
        try {
            await PipeFrame.WriteAsync(pipe,frame,ct);
            // One cancel byte after the complete request. The client still drains settled outputs and the terminal result.
            using var signal=cancellable ? ct.Register(()=>{try{pipe.WriteByte(PipeFrame.Cancel);pipe.Flush();}catch(IOException){}catch(ObjectDisposedException){}}) : default;
            var pages=ListingPages.For(input,progress != null);
            while (true) {
                var reply = await PipeFrame.ReadAsync(pipe,cancellable?CancellationToken.None:ct);
                if (reply[0] == PipeFrame.Result && JsonSerializer.Deserialize<ApiResult>(reply.AsSpan(1),Reply) is {Status.Length: >0} result) {
                    if((pages == null ? result : pages.Join(result)) is {} joined) return joined;
                    break;
                }
                if(reply[0]==PipeFrame.Output && pages != null) {
                    if(!pages.Add(reply.AsSpan(1))) break;
                    continue;
                }
                if (reply[0] != PipeFrame.Output || progress == null) break;
                await progress(JsonSerializer.Deserialize<JsonElement>(reply.AsSpan(1),Reply));
            }
        } catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or JsonException) { }
        // A late terminal must never be mistaken for the result of another call.
        pipe.Dispose(); return new(ApiResult.Unknown);
    }
}
