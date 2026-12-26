using System.Text.Json;
using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;

namespace SyncShark.Host;

/// <summary>Fills one reply with as many rows as a frame holds and names the row the next page starts after.</summary>
internal static class ReplyPage
{
    internal static async Task<ApiResult> Fill<T>(IAsyncEnumerable<(string Key,T Row)> source,CancellationToken ct) {
        var items = new List<T>();
        var bytes = ApiWire.Frame(PipeFrame.Result,new ApiResult(ApiResult.Ok,new Page<T>([],null))).Length - sizeof(byte);
        string? last = null;
        await foreach (var (key,row) in source.WithCancellation(ct)) {
            int size = JsonSerializer.SerializeToUtf8Bytes(row,ApiWire.Json).Length + (items.Any() ? ",".Length : string.Empty.Length);
            if (bytes+size+JsonSerializer.SerializeToUtf8Bytes(key).Length-"null".Length > PipeFrame.MaximumPayload)
                return last == null ? new(ApiResult.Unrepresentable) : new(ApiResult.Ok,new Page<T>(items,last));
            items.Add(row);
            bytes += size;
            last = key;
        }
        return new(ApiResult.Ok,new Page<T>(items,null));
    }
}
