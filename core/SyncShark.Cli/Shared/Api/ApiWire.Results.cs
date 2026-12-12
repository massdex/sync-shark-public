namespace SyncShark.Cli.Shared.Api;

public static partial class ApiWire
{
    /// <summary>The result frame of a call; omit optional activity before falling back to Unrepresentable.</summary>
    internal static byte[] ResultFrame(ApiResult result) {
        var reply = Frame(PipeFrame.Result, result);
        if (reply.Length - 1 <= PipeFrame.MaximumPayload) return reply;
        return Frame(PipeFrame.Result,result.Value is Wake {LivePairs:not null} wake
            ? result with {Value=wake with {LivePairs=null}} : new ApiResult(ApiResult.Unrepresentable));
    }
}
