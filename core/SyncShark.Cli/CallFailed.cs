using SyncShark.Cli.Shared.Api;

namespace SyncShark.Cli;

/// <summary>A host call that did not end as its command needs, with the host's result.</summary>
internal sealed class CallFailed(ApiResult result) : Exception
{
    public ApiResult Result => result;
}
