using SyncShark.Cli.Shared.Api;
using SyncShark.Core.Act;
using SyncShark.Dropbox;

namespace SyncShark.Host;

public sealed partial class HostApi
{
    private void BindDropbox()
    {
#if WINDOWS
        dispatch.Bind<DropboxRoutes>(nameof(DropboxRoutes),(p,_) => Task.FromResult(new ApiResult(ApiResult.Ok,Routes.List(p.Search))));
        dispatch.Bind<DropboxCall>(nameof(DropboxCall),CallDropbox);
#else
        dispatch.Bind<DropboxRoutes>(nameof(DropboxRoutes),(_,_) => Task.FromResult(new ApiResult(ApiResult.Unsupported)));
        dispatch.Bind<DropboxCall>(nameof(DropboxCall),(_,_) => Task.FromResult(new ApiResult(ApiResult.Unsupported)));
#endif
    }
#if WINDOWS
    private static bool LocalFile(string path) => Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) &&
        PathNames.IsWindowsName(Path.GetFileName(path)) && !StageNames.IsStage(Path.GetFileName(path));

    private async Task<ApiResult> CallDropbox(DropboxCall p,CancellationToken ct)
    {
        if (!Routes.Admits(p.Route)) return new(ApiResult.Invalid);
        if (Routes.PolicyOf(p.Route) == Routes.Policy.Write && p.Preview) return new(ApiResult.Refused,Refusal:TextKey.DropboxConfirm);
        var style = Routes.StyleOf(p.Route);
        if (string.IsNullOrWhiteSpace(p.Account) || (style == Routes.Style.Upload) != (p.In != null) ||
            style == Routes.Style.Download && p.Out == null || style == Routes.Style.Upload && p.Out != null ||
            p.In != null && !LocalFile(p.In) || p.Out != null && !LocalFile(p.Out) ||
            p.Body?.StartsWith('@') == true && !LocalFile(p.Body[1..])) return new(ApiResult.Invalid);
        try {
            var argument = p.Body ?? (Routes.VoidArg(p.Route) ? "null" : "{}");
            var (outcome,value) = await AccountActions.RouteFiles(argument,p.In,p.Out,style == Routes.Style.Download,
                (body,input,size,download) => {
                    if (AccountFiles(p.Account,ct).Files is not DropboxProvider provider) throw new InvalidCastException();
                    return provider.CallRouteAsync(p.Route,body,input,size,download,ct);
                },ct);
            if (value is TextKey refusal) return new(ApiResult.Refused,Refusal:refusal);
            return new(outcome switch { Outcome.Done => ApiResult.Ok, Outcome.Lost => ApiResult.Unknown, _ => ApiResult.Failed },value);
        } catch (InvalidCastException) { return new(ApiResult.Unsupported); }
        catch (KeyNotFoundException) { return new(ApiResult.Absent); }
        catch (ItemFailedException ex) { return new(ApiResult.Failed,Refusal:ex.Cause); }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException) { return new(ApiResult.Invalid); }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException)) { return new(ApiResult.Failed,Refusal:TextKey.RequestFailed); }
    }
#endif
}
