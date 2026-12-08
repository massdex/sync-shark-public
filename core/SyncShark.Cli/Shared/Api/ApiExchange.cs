using System.Text.Json;

namespace SyncShark.Cli.Shared.Api;

/// <summary>One sequential call on an already authenticated connection. Never retries an act.</summary>
public static class ApiExchange
{
    internal static readonly JsonSerializerOptions Reply = new(ApiWire.Json) { UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Skip };

    public static async Task<ApiResult> Send<T>(Stream pipe,string method,T input,string? instance,CancellationToken ct,Func<JsonElement,Task>? progress = null) {
        var frame = ApiWire.Frame(PipeFrame.Call,new ApiCall(ApiWire.Version,method,JsonSerializer.SerializeToElement(input,ApiWire.Json),instance));
        PipeFrame.Validate(frame); ct.ThrowIfCancellationRequested();
        try {
            await PipeFrame.WriteAsync(pipe,frame,ct);
            List<FolderChild>? children=null;
            while (true) {
                var reply = await PipeFrame.ReadAsync(pipe,ct);
                if (reply[0] == PipeFrame.Result && JsonSerializer.Deserialize<ApiResult>(reply.AsSpan(1),Reply) is {Status.Length: >0} result) {
                    if(children==null) return result;
                    if(!result.IsOk() && result.Value is not JsonElement {ValueKind: JsonValueKind.Array}) return result with {Value=children.ToArray()};
                    if(result.Value is not JsonElement last || last.Deserialize<FolderChild[]>(Reply) is not {} tail) break;
                    children.AddRange(tail); return result with {Value=children.ToArray()};
                }
                if(reply[0]==PipeFrame.Output && progress == null && input is FolderChildren {Paged:true}) {
                    if(JsonSerializer.Deserialize<FolderChild[]>(reply.AsSpan(1),Reply) is not {Length:>0} page) break;
                    (children??=[]).AddRange(page); continue;
                }
                if (reply[0] != PipeFrame.Output || progress == null) break;
                await progress(JsonSerializer.Deserialize<JsonElement>(reply.AsSpan(1),Reply));
            }
        } catch (Exception e) when (e is IOException or InvalidDataException or OperationCanceledException or JsonException) { }
        // A late terminal must never be mistaken for the result of another call.
        pipe.Dispose(); return new(ApiResult.Unknown);
    }
}
