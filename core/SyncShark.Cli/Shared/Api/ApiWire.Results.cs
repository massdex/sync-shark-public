namespace SyncShark.Cli.Shared.Api;

// The part only the host and the clients that act need; the drive helper does not compile it.
public static partial class ApiWire
{
    /// <summary>Only a changing catalog call outside preview counts as a client action.</summary>
    public static bool IsAction(bool changesState, object? input) => changesState && input is not (
        EmptyBin { Preview: true } or AddPair { Preview: true } or AcceptRoots { Preview: true } or
        ItemRename { Preview: true } or SetExclusion { Preview: true } or DropboxCall { Preview: true } or BackupRestore { Preview: true });

    /// <summary>The result frame of a call; omit optional activity before falling back to Unrepresentable.</summary>
    internal static byte[] ResultFrame(ApiResult result) {
        var reply = Frame(PipeFrame.Result, result);
        if (reply.Length - 1 <= PipeFrame.MaximumPayload) return reply;
        return Frame(PipeFrame.Result,result.Value is Wake {LivePairs:not null} wake
            ? result with {Value=wake with {LivePairs=null}} : new ApiResult(ApiResult.Unrepresentable));
    }
}
