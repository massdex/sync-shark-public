using Massdex.SyncShark.Desktop.Host.Contracts;

namespace Massdex.SyncShark.Desktop.Host.Fake;

/// <summary>Status, accounts, edit state and notices: the fake host's read-only projections.</summary>
internal sealed class FakeStatusReader
{
    private readonly ReleasedCommandHost _commands;
    private readonly FakeHostState _state;

    internal FakeStatusReader(FakeHostState state, ReleasedCommandHost commands)
    {
        _state = state; _commands=commands;
    }

    internal Task<StatusRead> GetStatusAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            var status=_state.Reachability switch {HostReachability.Ok=>ApiResult.Ok,HostReachability.NotRunning=>ApiResult.NotRunning,HostReachability.NotTrusted=>ApiResult.NotTrusted,HostReachability.VersionMismatch=>ApiResult.Unsupported,_=>ApiResult.Unknown};
            HostInfo? host=status==ApiResult.Ok?new("fake-host",_state.Compatibility==HostCompatibility.Compatible?ApiWire.Version:0,[..IStructuredHost.FilesMethods],_state.StartupRefused?ApiResult.Refused:HostInfo.Ready,_state.CompatibilityMessage??_state.StartupNotice,0):null;
            return Task.FromResult<StatusRead>((new(status,host),host,host?.State==HostInfo.Ready?_commands.Pairs.ToArray():[]));
        }
    }
}
