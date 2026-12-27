using SyncShark.Cli.Shared;
using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Dropbox;

namespace SyncShark.Host;

/// <summary>Calls one Dropbox route of the published catalog for a connected account.</summary>
internal static class DropboxRouteCalls
{
    internal static ApiResult List(DropboxRoutes p) =>
#if WINDOWS
        new(ApiResult.Ok,Routes.List(p.Search));
#else
        new(ApiResult.Unsupported);
#endif
#if WINDOWS
    private static bool LocalFile(string path) => Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) &&
        WindowsNames.IsWindowsName(Path.GetFileName(path)) && !StageNames.IsStage(Path.GetFileName(path));

    internal static async Task<ApiResult> Call(AccountFileActions files,DropboxCall p,CancellationToken ct)
    {
        if (Connections.IsGoogle(p.Account)) return new(ApiResult.Refused,Refusal:TextKey.GoogleFoldersOnly);
        if (!Routes.Admits(p.Route)) return new(ApiResult.Invalid);
        if (Routes.PolicyOf(p.Route) == Routes.Policy.Write && p.Preview) return new(ApiResult.Refused,Refusal:TextKey.DropboxConfirm);
        var style = Routes.StyleOf(p.Route);
        if (string.IsNullOrWhiteSpace(p.Account) || (style == Routes.Style.Upload) != (p.In != null) ||
            style == Routes.Style.Download && p.Out == null || style == Routes.Style.Upload && p.Out != null ||
            p.In != null && !LocalFile(p.In) || p.Out != null && !LocalFile(p.Out) ||
            p.Body?.StartsWith('@') == true && !LocalFile(p.Body[1..])) return new(ApiResult.Invalid);
        try {
            var argument = p.Body ?? (Routes.VoidArg(p.Route) ? "null" : "{}");
            var supported = true;
            var (outcome,value) = await AccountActions.RouteFiles(argument,p.In,p.Out,style == Routes.Style.Download,
                async (body,input,size,download) => {
                    if (await files.Files(p.Account,ct) is not DropboxProvider provider) {
                        supported = false;
                        return (Outcome.Permanent,null);
                    }
                    return await provider.CallRouteAsync(p.Route,body,input,size,download,ct);
                },ct);
            if (!supported) return new(ApiResult.Unsupported);
            if (value is TextKey refusal) return new(ApiResult.Refused,Refusal:refusal);
            return outcome switch {
                Outcome.Done => new(ApiResult.Ok,value), Outcome.Lost => new(ApiResult.Unknown,value),
                // Without evidence Dropbox refused nothing: the sign-in or a local file failed.
                _ when value == null => new(ApiResult.Failed,Refusal:TextKey.RequestFailed),
                _ => new(outcome == Outcome.Transient ? ApiResult.Failed : ApiResult.Refused,value) };
        }
        catch (ItemFailedException ex) {
            // A cancelled read left nothing behind. After a write the user must read that Dropbox has done its part.
            if (Routes.PolicyOf(p.Route) == Routes.Policy.Read) ct.ThrowIfCancellationRequested();
            return new(ApiResult.Failed,Reason:LogFiles.Report(nameof(DropboxCall),ex));
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException) { return new(ApiResult.Invalid); }
        catch (Exception ex) when (ex is not (KeyNotFoundException or OutOfMemoryException or OperationCanceledException)) {
            LogFiles.Report(nameof(DropboxRouteCalls),ex); // The user reads no cause.
            return new(ApiResult.Failed,Refusal:TextKey.RequestFailed);
        }
    }
#else
    internal static Task<ApiResult> Call(AccountFileActions files,DropboxCall p,CancellationToken ct) => Task.FromResult(new ApiResult(ApiResult.Unsupported));
#endif
}
