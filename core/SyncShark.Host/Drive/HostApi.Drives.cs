using SyncShark.Cli.Shared.Api;
using SyncShark.Dropbox;

namespace SyncShark.Host;

public sealed partial class HostApi
{
    internal bool Connected(string account)=>!Connections.IsGoogle(account) && commands.Connections.Read(commands.ProductRoot).Contains(account,StringComparer.Ordinal);
    internal Task<ApiResult> DriveList(Empty _,CancellationToken ct) =>
#if WINDOWS
        Task.FromResult(new ApiResult(ApiResult.Ok,commands.Connections.Read(commands.ProductRoot)
            .Where(account=>!Connections.IsGoogle(account)).Select(host.Drives.DriveState).ToArray()));
#else
        Task.FromResult(new ApiResult(ApiResult.Unsupported));
#endif
    internal Task<ApiResult> SetDrive(string account,DrivePreference? preference,CancellationToken ct) =>
#if WINDOWS
        host.Drives.ConfigureDrive(account,preference,true,ct);
#else
        Task.FromResult(new ApiResult(ApiResult.Unsupported));
#endif
    internal Task<ApiResult> FailedSaves(Empty _,CancellationToken ct) => Task.FromResult(new ApiResult(ApiResult.Ok,host.Drives.FailedDriveSaves()));
}
